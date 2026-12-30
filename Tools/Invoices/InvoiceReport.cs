using System.Globalization;
using Tooliko.Core;

namespace Tooliko.Tools.Invoices;

public enum Level { Note, Warning, Error }

/// <param name="Text">For the app.</param>
/// <param name="Vietnamese">For the Excel file.</param>
public sealed record Issue(Level Level, InvoiceFile? File, string Text, string Vietnamese);

public enum Direction { Unknown, Purchase, Sale }

public sealed class ReportRow(InvoiceFile file)
{
    public InvoiceFile File { get; } = file;
    public Invoice Invoice { get; } = file.Invoice!;
    public Direction Direction { get; set; }
    /// <summary>The Excel file this invoice was saved in before.</summary>
    public EarlierUse? Earlier { get; set; }
    /// <summary>False for an invoice that a later one replaces.</summary>
    public bool Counts { get; set; } = true;
    public List<Issue> Issues { get; } = [];
    public string DirectionName => Direction switch { Direction.Purchase => "Mua vào", Direction.Sale => "Bán ra", _ => "" };
    public string Status => !Counts ? "Bị thay thế" : Invoice.Relation switch { 1 => "Thay thế", 2 => "Điều chỉnh", _ => "Gốc" };
}

/// <summary>All different invoices of the open files, checked and put in order.</summary>
public sealed class InvoiceReport
{
    public List<ReportRow> Rows { get; } = [];
    public List<Issue> Issues { get; } = [];
    /// <summary>The companies in these invoices, the most frequent first.</summary>
    public IReadOnlyList<Party> Companies { get; private set; } = [];
    /// <summary>The company the invoices belong to, or null if that isn't clear.</summary>
    public Party? Own { get; private set; }
    /// <summary>Files of an invoice that is already in the report.</summary>
    public int Repeated { get; private set; }
    /// <summary>Invoices that are in an earlier Excel file, also when they are left out.</summary>
    public int Earlier { get; private set; }
    public int All { get; private set; }

    /// <param name="ownTaxCode">The user's company. Empty finds the one that is in nearly all invoices.</param>
    /// <param name="earlier">Says whether an invoice was saved to Excel before.</param>
    /// <param name="leaveOut">Leave those invoices out.</param>
    public static InvoiceReport Create(IReadOnlyList<InvoiceFile> files, string ownTaxCode, Func<Invoice, EarlierUse?>? earlier = null, bool leaveOut = false)
    {
        var report = new InvoiceReport();
        foreach (var file in files.Where(f => f.Problem.Length > 0 && f.CopyOf is null))
            report.Issues.Add(new(file.Kind == FileKind.Xml ? Level.Error : Level.Warning, file, $"Not in the report: {Lower(file.Problem)}", "Không đưa vào báo cáo: " + Vietnamese(file.Problem)));

        var all = files.Where(f => f.Problem.Length == 0 && f.Invoice is { IsFull: true }).ToList();
        foreach (var same in all.GroupBy(f => f.Invoice!.Key))
        {
            var kept = new List<InvoiceFile>();
            foreach (var file in same.OrderBy(f => f.Kind))
            {
                if (kept.Any(k => k.Invoice!.Total == file.Invoice!.Total && k.Invoice.Date == file.Invoice.Date && k.Invoice.Items.Count == file.Invoice.Items.Count)) report.Repeated++;
                else kept.Add(file);
            }
            foreach (var file in kept)
            {
                var row = new ReportRow(file);
                if (kept.Count > 1)
                    row.Issues.Add(new(Level.Error, file, "The same invoice number is there again with different content. Both are counted.", "Trùng số hóa đơn nhưng nội dung khác nhau. Cả hai đều được tính."));
                report.Rows.Add(row);
            }
        }
        // These have a number and a date, but no amounts.
        foreach (var file in files.Where(f => f.Problem.Length == 0 && f.Invoice is { IsFull: false } && f.CopyOf is null))
            report.Issues.Add(new(Level.Warning, file, $"Not in the report: no XML file for invoice {file.Invoice!.Number}", $"Không đưa vào báo cáo: thiếu file XML của hóa đơn {file.Invoice.Number}"));

        report.Rows.Sort((a, b) => (a.Invoice.Date, a.Invoice.Symbol, NumberOf(a)).CompareTo((b.Invoice.Date, b.Invoice.Symbol, NumberOf(b))));
        report.FindCompany(ownTaxCode);
        report.FindReplaced();
        foreach (var row in report.Rows) report.Check(row);
        report.FindGaps();
        if (earlier is not null) report.FindEarlier(earlier, leaveOut);
        report.Issues.InsertRange(0, report.Rows.SelectMany(r => r.Issues));
        report.Issues.Sort((a, b) => b.Level.CompareTo(a.Level));
        return report;
    }

    private static long NumberOf(ReportRow row) => long.TryParse(row.Invoice.Number, out var number) ? number : 0;
    private static string Lower(string text) => char.ToLowerInvariant(text[0]) + text[1..];

    private static string Vietnamese(string problem) => problem switch
    {
        "No invoice number or date found" => "không tìm thấy số và ngày hóa đơn",
        "No invoice number found" => "không tìm thấy số hóa đơn",
        "No invoice date found" => "không tìm thấy ngày hóa đơn",
        "Not an invoice" => "không phải hóa đơn",
        "Damaged XML file" => "file XML bị lỗi",
        "Damaged PDF file" => "file PDF bị lỗi",
        "Scanned picture without text" => "file PDF là ảnh quét, không có chữ",
        "Protected by a password" => "file có mật khẩu",
        _ => problem,
    };

    private void FindCompany(string ownTaxCode)
    {
        var parties = Rows.SelectMany(r => new[] { r.Invoice.Seller, r.Invoice.Buyer }.DistinctBy(p => p.TaxCode)).Where(p => p.TaxCode.Length > 0)
            .GroupBy(p => p.TaxCode).Select(g => (Party: g.First(), Count: g.Count())).OrderByDescending(p => p.Count).ToList();
        Companies = [.. parties.Select(p => p.Party)];
        Own = Companies.FirstOrDefault(c => c.TaxCode == ownTaxCode);
        // With few invoices, or two companies that are equally frequent, a guess could be wrong.
        if (Own is null && Rows.Count >= 2 && parties.Count > 0 && parties[0].Count >= Rows.Count * 0.7 && (parties.Count == 1 || parties[0].Count > parties[1].Count)) Own = parties[0].Party;
        if (Own is null) return;
        foreach (var row in Rows)
        {
            if (row.Invoice.Buyer.TaxCode == Own.TaxCode) row.Direction = Direction.Purchase;
            else if (row.Invoice.Seller.TaxCode == Own.TaxCode) row.Direction = Direction.Sale;
            else row.Issues.Add(new(Level.Error, row.File, $"Neither the seller nor the buyer has your tax code {Own.TaxCode}", $"Người bán và người mua đều không có MST {Own.TaxCode} của công ty"));
        }
    }

    private void FindReplaced()
    {
        var byKey = Rows.ToLookup(r => (r.Invoice.Seller.TaxCode, r.Invoice.Symbol, r.Invoice.Number));
        foreach (var row in Rows.Where(r => r.Invoice.Relation > 0 && r.Invoice.RelatedNumber.Length > 0))
        {
            var invoice = row.Invoice;
            var original = byKey[(invoice.Seller.TaxCode, invoice.RelatedSymbol, invoice.RelatedNumber)].FirstOrDefault(r => r != row);
            var name = $"{invoice.RelatedSymbol} {invoice.RelatedNumber}".Trim();
            if (invoice.Relation == 1 && original is not null)
            {
                original.Counts = false;
                original.Issues.Add(new(Level.Warning, original.File, $"Replaced by invoice {invoice.Symbol} {invoice.Number}, so it isn't added up", $"Đã bị thay thế bởi hóa đơn {invoice.Symbol} {invoice.Number}, không tính vào tổng"));
            }
            else if (invoice.Relation == 1) row.Issues.Add(new(Level.Warning, row.File, $"Replaces invoice {name}, which isn't among these files. Check that it isn't booked twice.", $"Thay thế hóa đơn {name} (không có trong các file này). Kiểm tra để không hạch toán hai lần."));
            else row.Issues.Add(new(Level.Note, row.File, $"Corrects invoice {name}", $"Điều chỉnh hóa đơn {name}"));
        }
    }

    /// <summary>Runs after all other checks, because they need the complete list.</summary>
    private void FindEarlier(Func<Invoice, EarlierUse?> earlier, bool leaveOut)
    {
        foreach (var row in Rows)
        {
            var invoice = row.Invoice;
            // The one it replaces was booked then, so it isn't enough to leave it out now.
            if (invoice is { Relation: 1, RelatedNumber.Length: > 0 } && earlier(new() { Seller = invoice.Seller, Symbol = invoice.RelatedSymbol, Number = invoice.RelatedNumber }) is { } booked)
                row.Issues.Add(new(Level.Warning, row.File, $"Replaces invoice {invoice.RelatedNumber}, which is already in {booked.Name}. Correct it there too.", $"Thay thế hóa đơn {invoice.RelatedNumber}, đã có trong {booked.Name}. Cần điều chỉnh cả ở đó."));
            if ((row.Earlier = earlier(invoice)) is not { } use) continue;
            var day = use.Time.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            row.Issues.Add(new(Level.Note, row.File, $"Already saved in {use.Name} on {day}", $"Đã lưu trong {use.Name} ngày {day}"));
        }
        (All, Earlier) = (Rows.Count, Rows.Count(r => r.Earlier is not null));
        if (leaveOut) Rows.RemoveAll(r => r.Earlier is not null);
    }

    private void Check(ReportRow row)
    {
        var (invoice, file) = (row.Invoice, row.File);
        void Add(Level level, string text, string vietnamese) => row.Issues.Add(new(level, file, text, vietnamese));
        var vnd = invoice.Currency == "VND";
        var unit = vnd ? 1m : 0.01m;
        string Show(decimal value) => $"{value.ToString("#,##0.##", CultureInfo.InvariantCulture)} {invoice.Currency}";

        // Every line may be rounded, so the allowed difference grows with the lines.
        var allowed = unit * (invoice.Items.Count + 1);
        var discount = Numbers.Parse(invoice.Fields.GetValueOrDefault("TToan > TTCKTMai")) ?? 0;
        bool Near(decimal a, decimal b) => Math.Abs(a - b) <= allowed;

        if (invoice.Total is null) Add(Level.Error, "Has no total amount", "Không có tổng tiền thanh toán");
        if (invoice is { Net: { } net, Total: { } total })
        {
            var sum = net + (invoice.Tax ?? 0) + invoice.Fees;
            if (!Near(sum, total) && !Near(sum - discount, total))
                Add(Level.Error, $"Net and tax are {Show(sum)}, but the total says {Show(total)}", $"Tiền hàng + thuế = {Show(sum)}, khác tổng thanh toán {Show(total)}");
        }
        var priced = invoice.Items.Where(i => i is { IsNote: false, Net: not null }).ToList();
        if (priced.Count > 0 && (invoice.Net ?? invoice.Total) is { } expected)
        {
            var sum = priced.Sum(i => i.IsDiscount ? -Math.Abs(i.Net!.Value) : i.Net!.Value);
            if (!Near(sum, expected) && !Near(sum - discount, expected) && !Near(priced.Sum(i => i.Net!.Value), expected))
                Add(Level.Warning, $"The items add up to {Show(sum)}, but the invoice says {Show(expected)}", $"Tổng các dòng hàng = {Show(sum)}, khác tiền hàng {Show(expected)}");
        }
        foreach (var line in invoice.TaxLines)
            if (Numbers.Percent(line.Rate) is { } percent && !Near(line.Net * percent / 100, line.Tax))
                Add(Level.Error, $"{line.Rate} of {Show(line.Net)} is {Show(line.Net * percent / 100)}, but the tax says {Show(line.Tax)}", $"Thuế {line.Rate} của {Show(line.Net)} là {Show(line.Net * percent / 100)}, nhưng hóa đơn ghi {Show(line.Tax)}");
        if (invoice.TaxLines.Count > 0 && invoice.Tax is { } tax && !Near(invoice.TaxLines.Sum(l => l.Tax), tax))
            Add(Level.Warning, $"The taxes add up to {Show(invoice.TaxLines.Sum(l => l.Tax))}, but the invoice says {Show(tax)}", $"Tổng thuế theo thuế suất = {Show(invoice.TaxLines.Sum(l => l.Tax))}, khác tổng tiền thuế {Show(tax)}");

        if (invoice.Seller.TaxCode.Length == 0) Add(Level.Error, "The seller's tax code is missing", "Thiếu MST người bán");
        else if (!Numbers.IsTaxCode(invoice.Seller.TaxCode)) Add(Level.Warning, $"The seller's tax code {invoice.Seller.TaxCode} isn't valid", $"MST người bán {invoice.Seller.TaxCode} không hợp lệ");
        if (invoice.Buyer.TaxCode.Length > 0 && !Numbers.IsTaxCode(invoice.Buyer.TaxCode)) Add(Level.Warning, $"The buyer's tax code {invoice.Buyer.TaxCode} isn't valid", $"MST người mua {invoice.Buyer.TaxCode} không hợp lệ");
        if (!vnd && invoice.Rate is not > 0) Add(Level.Warning, $"Is in {invoice.Currency} without an exchange rate, so it isn't in the VND totals", $"Hóa đơn {invoice.Currency} không có tỷ giá, không tính vào tổng quy đổi VND");
        if (invoice.Date > DateTime.Today) Add(Level.Warning, "The date is in the future", "Ngày hóa đơn ở tương lai");
        if (!invoice.IsSigned) Add(Level.Warning, "Has no signature of the seller", "Không có chữ ký số của người bán");
        // The letter after the form number says whether the tax office gives each invoice a code.
        if (invoice.Symbol.Length > 1 && invoice.Symbol[1] == 'C' && invoice.TaxOfficeCode.Length == 0) Add(Level.Warning, "The code of the tax office is missing", "Thiếu mã của cơ quan thuế");
    }

    /// <summary>The numbers of the company's own invoices follow each other, so a missing one is worth a look.</summary>
    private void FindGaps()
    {
        foreach (var series in Rows.Where(r => r.Direction == Direction.Sale && NumberOf(r) > 0).GroupBy(r => r.Invoice.Symbol))
        {
            var numbers = series.Select(NumberOf).Distinct().Order().ToList();
            var gaps = numbers.Zip(numbers.Skip(1)).Where(p => p.Second - p.First > 1).Select(p => p.Second - p.First == 2 ? $"{p.First + 1}" : $"{p.First + 1}–{p.Second - 1}").ToList();
            if (gaps.Count == 0) continue;
            var list = string.Join(", ", gaps.Take(12)) + (gaps.Count > 12 ? ", …" : "");
            Issues.Add(new(Level.Note, null, $"Your invoices {series.Key} have no files for number {list}", $"Hóa đơn bán ra {series.Key} thiếu số: {list}"));
        }
    }

    // ---- Columns of the item list

    /// <summary>Names for the fields. Others show the name from the file.</summary>
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["_File"] = "Tên file gốc", ["_NewName"] = "Tên file mới", ["_Direction"] = "Mua vào / Bán ra", ["_Status"] = "Trạng thái",
        ["_LineTax"] = "Hàng hóa - Tiền thuế (tính)", ["_LineTotal"] = "Hàng hóa - Tiền sau thuế (tính)",
        ["NMua > Ten"] = "Người mua - Tên công ty", ["NMua > HVTNMHang"] = "Người mua - Họ tên", ["NMua > MST"] = "Người mua - MST", ["NMua > DChi"] = "Người mua - Địa chỉ", ["NMua > MKHang"] = "Người mua - Mã KH",
        ["NMua > DCTDTu"] = "Người mua - Email", ["NMua > SDThoai"] = "Người mua - SĐT", ["NMua > CCCDan"] = "Người mua - CCCD",
        ["NBan > Ten"] = "Người bán - Tên công ty", ["NBan > MST"] = "Người bán - MST", ["NBan > DChi"] = "Người bán - Địa chỉ", ["NBan > DCTDTu"] = "Người bán - Email",
        ["NBan > SDThoai"] = "Người bán - SĐT", ["NBan > Fax"] = "Người bán - Fax", ["NBan > Website"] = "Người bán - Website", ["NBan > STKNHang"] = "Người bán - Số tài khoản", ["NBan > TNHang"] = "Người bán - Ngân hàng",
        ["TTChung > NLap"] = "Ngày lập", ["TTChung > KHMSHDon"] = "Ký hiệu mẫu số", ["TTChung > KHHDon"] = "Ký hiệu hóa đơn", ["TTChung > SHDon"] = "Số hóa đơn", ["TTChung > THDon"] = "Tên loại hóa đơn",
        ["TTChung > DVTTe"] = "Loại tiền tệ", ["TTChung > TGia"] = "Tỷ giá", ["TTChung > HTTToan"] = "Hình thức thanh toán", ["TTChung > MSTTCGP"] = "MST tổ chức giải pháp", ["TTChung > PBan"] = "Phiên bản XML",
        ["TToan > TgTCThue"] = "Tổng HĐ - Chưa thuế", ["TToan > TgTThue"] = "Tổng HĐ - Tiền thuế", ["TToan > TgTTTBSo"] = "Tổng HĐ - Thanh toán", ["TToan > TTCKTMai"] = "Tổng HĐ - Chiết khấu", ["TToan > TgTTTBChu"] = "Tổng HĐ - Bằng chữ",
        ["HHDVu > STT"] = "Hàng hóa - STT", ["HHDVu > TChat"] = "Hàng hóa - Tính chất", ["HHDVu > MHHDVu"] = "Hàng hóa - Mã", ["HHDVu > THHDVu"] = "Hàng hóa - Tên", ["HHDVu > DVTinh"] = "Hàng hóa - Đơn vị tính",
        ["HHDVu > SLuong"] = "Hàng hóa - Số lượng", ["HHDVu > DGia"] = "Hàng hóa - Đơn giá", ["HHDVu > TLCKhau"] = "Hàng hóa - % chiết khấu", ["HHDVu > STCKhau"] = "Hàng hóa - Tiền chiết khấu",
        ["HHDVu > ThTien"] = "Hàng hóa - Thành tiền", ["HHDVu > TSuat"] = "Hàng hóa - Thuế suất",
        ["LTSuat > TSuat"] = "Thuế - Thuế suất", ["LTSuat > ThTien"] = "Thuế - Tiền chưa thuế", ["LTSuat > TThue"] = "Thuế - Tiền thuế",
        ["HDon > MCCQT"] = "Mã của cơ quan thuế", ["HDon > DLQRCode"] = "Mã QR",
    };

    public static readonly IReadOnlyList<string> DefaultColumns =
    [
        "_File", "_NewName", "_Direction", "_Status", "NBan > Ten", "NBan > MST", "NMua > Ten", "NMua > MST", "NMua > DChi", "TTChung > NLap", "TTChung > KHHDon", "TTChung > SHDon",
        "HHDVu > THHDVu", "HHDVu > DVTinh", "HHDVu > SLuong", "HHDVu > DGia", "HHDVu > ThTien", "HHDVu > TSuat", "_LineTax", "_LineTotal", "TToan > TgTThue", "TToan > TgTTTBSo",
    ];

    private static readonly HashSet<string> Amounts =
    [
        "TTChung > TGia", "TToan > TgTCThue", "TToan > TgTThue", "TToan > TgTTTBSo", "TToan > TTCKTMai", "HHDVu > SLuong", "HHDVu > DGia", "HHDVu > ThTien", "HHDVu > STCKhau", "HHDVu > TLCKhau", "LTSuat > ThTien", "LTSuat > TThue",
    ];

    public static string LabelOf(string column) => Labels.TryGetValue(column, out var label) ? label : column.StartsWith("TTKhac > ") ? "Khác - " + column[9..] : column;

    private IReadOnlyList<string>? columns;

    /// <summary>Every column that has a value in at least one invoice, in the order of their names.</summary>
    public IReadOnlyList<string> Columns() => columns ??=
        [.. DefaultColumns.Concat(Rows.SelectMany(r => r.Invoice.Fields.Keys.Concat(r.Invoice.Items.SelectMany(i => i.Fields.Keys)))).Distinct().OrderBy(LabelOf, StringComparer.Create(new CultureInfo("vi-VN"), true))];

    /// <summary>The value for a cell: a number or date where it is one, otherwise text.</summary>
    public static object? ValueOf(ReportRow row, Item? item, string column)
    {
        var invoice = row.Invoice;
        switch (column)
        {
            case "_File": return row.File.Name;
            case "_NewName": return InvoiceNames.Create(InvoiceSettings.Current.InvoiceNamePattern, invoice, row.File.Kind);
            case "_Direction": return row.DirectionName;
            case "_Status": return row.Status;
            case "_LineTax": return item is null or { IsNote: true } ? null : item.Tax(invoice.Currency);
            case "_LineTotal": return item is null or { IsNote: true } ? null : item.Net + item.Tax(invoice.Currency);
            case "TTChung > NLap": return invoice.Date;
        }
        var text = item?.Fields.GetValueOrDefault(column) ?? invoice.Fields.GetValueOrDefault(column);
        return Amounts.Contains(column) && Numbers.Parse(text) is { } number ? number : text;
    }
}

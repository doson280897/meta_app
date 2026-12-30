using Tooliko.InvoiceFiles;
using Tooliko.Tables;

namespace Tooliko.Tools.InvoicesToExcel;

/// <summary>Turns a report into the sheets of an Excel file.</summary>
public static class InvoiceSheets
{
    private const string Items = "Chi tiết";

    public static List<Sheet> Create(InvoiceReport report, IReadOnlyList<string> columns, bool sheetPerInvoice)
    {
        List<Sheet> sheets = [Summary(report), .. List(report, columns), Partners(report), Checks(report)];
        if (!sheetPerInvoice) return sheets;
        var used = sheets.Select(s => s.Name.ToUpperInvariant()).ToHashSet();
        sheets.AddRange(report.Rows.Select(row => Single(row, ExcelFile.SheetName($"{row.Invoice.Date:yyMMdd}_{row.Invoice.Number}", used))));
        return sheets;
    }

    private static Sheet[] List(InvoiceReport report, IReadOnlyList<string> columns)
    {
        var items = new Sheet(Items);
        items.AddHeader([.. columns.Select(FieldNames.Of)]);
        var list = new Sheet("Hóa đơn");
        list.AddHeader("STT", "Loại", "Trạng thái", "Ký hiệu", "Số hóa đơn", "Ngày lập", "Người bán", "MST người bán", "Người mua", "MST người mua", "Thuế suất", "Tiền chưa thuế", "Tiền thuế", "Tổng thanh toán", "Tiền tệ", "Tỷ giá", "Quy đổi VND", "Tính vào tổng", "Mã cơ quan thuế", "Kiểm tra", "File");
        for (var i = 0; i < report.Rows.Count; i++)
        {
            var row = report.Rows[i];
            var invoice = row.Invoice;
            var worst = row.Issues.Where(x => x.Level > Level.Note).Select(x => (Level?)x.Level).Max();
            list.Add(i + 1, row.DirectionName, row.Status, invoice.Symbol, new Cell(invoice.Number, Link: $"'{Items}'!A{items.Rows.Count + 1}"), invoice.Date, invoice.Seller.Name, invoice.Seller.TaxCode, invoice.Buyer.Name, invoice.Buyer.TaxCode,
                string.Join(", ", invoice.TaxLines.Select(l => l.Rate).Distinct()), invoice.Net, invoice.Tax, invoice.Total, invoice.Currency, invoice.Rate, invoice.InVnd(invoice.Total), row.Counts ? "Có" : "Không", invoice.TaxOfficeCode,
                worst is null ? "Đạt" : new Cell(string.Join("; ", row.Issues.Where(x => x.Level > Level.Note).Select(x => x.Vietnamese)), worst == Level.Error ? CellStyle.Error : CellStyle.Warning), row.File.Name);
            foreach (var item in invoice.Items.Count > 0 ? invoice.Items : [null!]) items.Add([.. columns.Select(c => InvoiceReport.ValueOf(row, item, c))]);
        }
        list.LastFilterRow = list.Rows.Count;
        var last = list.Rows.Count;
        var sum = report.Rows.Where(r => r.Counts).Sum(r => r.Invoice.InVnd(r.Invoice.Total) ?? 0);
        if (last > 1) list.Add([new Cell("Cộng (quy đổi VND)", CellStyle.Bold), .. Enumerable.Repeat((object?)null, 15), new Cell(sum, CellStyle.Bold, Formula: $"SUMIFS(Q2:Q{last},R2:R{last},\"Có\")")]);
        return [list, items];
    }

    private static Sheet Summary(InvoiceReport report)
    {
        var sheet = new Sheet("Tổng hợp", hasHeader: false);
        var counted = report.Rows.Where(r => r.Counts).ToList();
        sheet.Add(new Cell("BẢNG TỔNG HỢP HÓA ĐƠN", CellStyle.Title));
        if (report.Own is { } own) sheet.Add("Công ty", $"{own.Name} (MST {own.TaxCode})");
        if (counted.Count > 0) sheet.Add("Thời gian", $"{counted.Min(r => r.Invoice.Date):dd/MM/yyyy} – {counted.Max(r => r.Invoice.Date):dd/MM/yyyy}");
        sheet.Add("Số hóa đơn", counted.Count);
        if (report.Rows.Count > counted.Count) sheet.Add("Bị thay thế, không tính", report.Rows.Count - counted.Count);
        sheet.Add();

        sheet.Add(new Cell("Theo thuế suất", CellStyle.Title));
        sheet.AddHeader("Loại", "Tiền tệ", "Thuế suất", "Số hóa đơn", "Tiền chưa thuế", "Tiền thuế");
        // Sales invoices of small businesses have no tax lines at all.
        var lines = counted.SelectMany(r => (r.Invoice.TaxLines.Count > 0 ? r.Invoice.TaxLines : [new TaxLine("Không có", r.Invoice.Net ?? r.Invoice.Total ?? 0, r.Invoice.Tax ?? 0)]).Select(l => (Row: r, Line: l)));
        foreach (var group in lines.GroupBy(l => (l.Row.DirectionName, l.Row.Invoice.Currency, l.Line.Rate)).OrderBy(g => g.Key.DirectionName).ThenBy(g => g.Key.Currency != "VND").ThenBy(g => g.Key.Currency).ThenBy(g => Numbers.Percent(g.Key.Rate) ?? -1))
            sheet.Add(group.Key.DirectionName, group.Key.Currency, group.Key.Rate, group.Select(g => g.Row).Distinct().Count(), group.Sum(g => g.Line.Net), group.Sum(g => g.Line.Tax));
        sheet.Add();

        sheet.Add(new Cell("Theo loại tiền", CellStyle.Title));
        sheet.AddHeader("Loại", "Tiền tệ", "Số hóa đơn", "Tiền chưa thuế", "Tiền thuế", "Tổng thanh toán", "Quy đổi VND");
        foreach (var group in counted.GroupBy(r => (r.DirectionName, r.Invoice.Currency)).OrderBy(g => g.Key.DirectionName).ThenBy(g => g.Key.Currency != "VND").ThenBy(g => g.Key.Currency))
            sheet.Add([group.Key.DirectionName, group.Key.Currency, .. Sums(group)]);
        sheet.Add();

        sheet.Add(new Cell("Theo tháng (quy đổi VND)", CellStyle.Title));
        sheet.AddHeader("Tháng", "Loại", "Số hóa đơn", "Tiền chưa thuế", "Tiền thuế", "Tổng thanh toán");
        foreach (var group in counted.GroupBy(r => (Month: r.Invoice.Date!.Value.ToString("yyyy-MM"), r.DirectionName)).OrderBy(g => g.Key.Month).ThenBy(g => g.Key.DirectionName))
            sheet.Add([$"{group.Key.Month[5..]}/{group.Key.Month[..4]}", group.Key.DirectionName, group.Count(), .. InVnd(group)]);
        return sheet;
    }

    private static object?[] Sums(IEnumerable<ReportRow> rows)
    {
        var invoices = rows.Select(r => r.Invoice).ToList();
        return [invoices.Count, invoices.Sum(NetOf), invoices.Sum(i => i.Tax ?? 0), invoices.Sum(i => i.Total ?? 0), invoices.Sum(i => i.InVnd(i.Total) ?? 0)];
    }

    /// <summary>Without tax, the net amount is the total.</summary>
    private static decimal NetOf(Invoice invoice) => invoice.Net ?? (invoice.Total ?? 0) - (invoice.Tax ?? 0);

    private static object?[] InVnd(IEnumerable<ReportRow> rows)
    {
        var invoices = rows.Select(r => r.Invoice).ToList();
        return [invoices.Sum(i => i.InVnd(NetOf(i)) ?? 0), invoices.Sum(i => i.InVnd(i.Tax ?? 0) ?? 0), invoices.Sum(i => i.InVnd(i.Total) ?? 0)];
    }

    private static Sheet Partners(InvoiceReport report)
    {
        var sheet = new Sheet("Đối tác");
        sheet.AddHeader("Loại", "MST", "Tên", "Số hóa đơn", "Tiền chưa thuế (VND)", "Tiền thuế (VND)", "Tổng thanh toán (VND)");
        var groups = report.Rows.Where(r => r.Counts).GroupBy(r =>
        {
            var partner = r.Direction == Direction.Sale ? r.Invoice.Buyer : r.Invoice.Seller;
            return (r.DirectionName, partner.TaxCode, Name: partner.TaxCode.Length > 0 ? "" : partner.Name);
        });
        foreach (var group in groups.OrderBy(g => g.Key.DirectionName).ThenByDescending(g => g.Sum(r => r.Invoice.InVnd(r.Invoice.Total) ?? 0)))
        {
            var first = group.First();
            sheet.Add([group.Key.DirectionName, group.Key.TaxCode, first.Direction == Direction.Sale ? first.Invoice.Buyer.Name : first.Invoice.Seller.Name, group.Count(), .. InVnd(group)]);
        }
        return sheet;
    }

    private static Sheet Checks(InvoiceReport report)
    {
        var sheet = new Sheet("Kiểm tra");
        sheet.AddHeader("Mức độ", "Số hóa đơn", "Ngày lập", "Người bán", "Nội dung", "File");
        foreach (var issue in report.Issues)
        {
            var invoice = issue.File is { Problem.Length: 0 } ? issue.File.Invoice : null;
            sheet.Add(issue.Level switch { Level.Error => new Cell("Lỗi", CellStyle.Error), Level.Warning => new Cell("Cảnh báo", CellStyle.Warning), _ => new Cell("Lưu ý") },
                invoice?.Number, invoice?.Date, invoice?.Seller.Name, issue.Vietnamese, issue.File?.Name);
        }
        if (report.Issues.Count == 0) sheet.Add("Đạt", null, null, null, "Không phát hiện vấn đề");
        return sheet;
    }

    private static Sheet Single(ReportRow row, string name)
    {
        var invoice = row.Invoice;
        var sheet = new Sheet(name, hasHeader: false);
        sheet.Add(new Cell($"Hóa đơn {invoice.Symbol} số {invoice.Number}", CellStyle.Title));
        sheet.Add("Ngày lập", invoice.Date);
        sheet.Add("Người bán", invoice.Seller.Name, invoice.Seller.TaxCode, invoice.Seller.Address);
        sheet.Add("Người mua", invoice.Buyer.Name, invoice.Buyer.TaxCode, invoice.Buyer.Address);
        sheet.Add();
        string[] columns = ["HHDVu > STT", "HHDVu > THHDVu", "HHDVu > DVTinh", "HHDVu > SLuong", "HHDVu > DGia", "HHDVu > ThTien", "HHDVu > TSuat", "_LineTax", "_LineTotal"];
        sheet.AddHeader("STT", "Tên hàng hóa, dịch vụ", "Đơn vị tính", "Số lượng", "Đơn giá", "Thành tiền", "Thuế suất", "Tiền thuế", "Tiền sau thuế");
        foreach (var item in invoice.Items) sheet.Add([.. columns.Select(c => InvoiceReport.ValueOf(row, item, c))]);
        sheet.Add();
        sheet.Add(new Cell("Tiền chưa thuế", CellStyle.Bold), invoice.Net);
        sheet.Add(new Cell("Tiền thuế", CellStyle.Bold), invoice.Tax);
        sheet.Add(new Cell("Tổng thanh toán", CellStyle.Bold), invoice.Total, invoice.Currency);
        sheet.Add(new Cell("Bằng chữ", CellStyle.Bold), invoice.Fields.GetValueOrDefault("TToan > TgTTTBChu"));
        return sheet;
    }
}

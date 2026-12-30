using System.IO;
using Tooliko.Tables;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.PitCalculator;

/// <summary>Only the first one is needed. The others are for checking.</summary>
internal enum PitKind { Requests, People, Invoices, Payments, Ledger }

/// <summary>A payment request.</summary>
internal sealed record PayRequest(int Row, string Number, string Code, string Name)
{
    public DateTime? Day { get; init; }
    public decimal? Amount { get; init; }
    public string Currency { get; init; } = "";
    public string Status { get; init; } = "";
    /// <summary>Why it was closed.</summary>
    public string Reason { get; init; } = "";
}

/// <summary>A purchase invoice, a bank payment, or a line of the tax account in the ledger, which has the tax as amount.</summary>
internal sealed record Entry(int Row, string Number, string Code, string Name)
{
    public DateTime? Day { get; init; }
    public decimal? Amount { get; init; }
    public string Remark { get; init; } = "";
    /// <summary>The number of the payment request, which only a purchase invoice has.</summary>
    public string Request { get; init; } = "";
}

/// <summary>One of the lists, recognized by its columns.</summary>
internal sealed class PitList
{
    public required PitKind Kind { get; init; }
    public required string Path { get; init; }
    /// <summary>The name of the sheet in Excel. A CSV file has none.</summary>
    public string Sheet { get; init; } = "";
    /// <summary>The file has other lists too, such as the workbook of a month before.</summary>
    public bool IsOneOfMany { get; private set; }
    public List<PayRequest> Requests { get; } = [];
    public List<Entry> Entries { get; } = [];
    /// <summary>Gross, Net or a remark, by the code of the person.</summary>
    public Dictionary<string, string> People { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Count => Requests.Count + Entries.Count + People.Count;
    private TableColumns columns = new([], []);

    public (DateTime From, DateTime To)? Period
    {
        get
        {
            var days = Requests.Select(r => r.Day).Concat(Entries.Select(e => e.Day)).OfType<DateTime>().ToList();
            return days.Count > 0 ? (days.Min(), days.Max()) : null;
        }
    }

    public static string NameOf(PitKind kind) => kind switch
    {
        PitKind.Requests => T("Payment requests"), PitKind.People => T("Gross or Net"), PitKind.Invoices => T("Purchase invoices"), PitKind.Payments => T("Bank payments"), _ => T("Tax ledger"),
    };

    // The names that the exports of Fast have. The ones that a file must have come first.
    private static readonly (PitKind Kind, int Needed, string[] Columns)[] Known =
    [
        (PitKind.Requests, 3, ["Số", "Mã ncc", "Thanh toán", "Ngày", "Tên nhà cung cấp", "Mã nt", "Tên trạng thái", "Lý do đóng"]),
        (PitKind.People, 2, ["Mã Code", "Type"]),
        (PitKind.Invoices, 4, ["Số", "Số hóa đơn", "Mã khách", "Tiền thanh toán", "Ngày", "Tên khách", "Diễn giải"]),
        (PitKind.Payments, 4, ["Số", "Mã khách", "Tài khoản có", "Tiền", "Ngày", "Tên khách", "Diễn giải"]),
        (PitKind.Ledger, 4, ["Số ct", "Mã khách", "Phát sinh nợ", "Phát sinh có", "Ngày ghi sổ", "Tên khách", "Diễn giải"]),
    ];

    /// <summary>All lists that a file has. When two sheets are the same kind, it is the one with the newest days.</summary>
    /// <exception cref="InvalidDataException">The file can't be read or doesn't have the wanted list.</exception>
    public static List<PitList> Read(string path, PitKind? wanted = null)
    {
        var sheets = TableFile.Read(path);
        var all = sheets.Select(s => Recognize(path, s)).OfType<PitList>().ToList();
        var lists = all.Where(l => l.Count > 0).GroupBy(l => l.Kind).Select(g => g.MaxBy(l => l.Period?.To ?? DateTime.MinValue)!).ToList();
        foreach (var list in lists) list.IsOneOfMany = lists.Count > 1;
        if (wanted is null) return lists.Count > 0 ? lists : throw new InvalidDataException(all.Count > 0 ? T("There are no rows in this file.") : T("This isn't one of the lists from Fast that this tool uses."));
        if (lists.Find(l => l.Kind == wanted) is { } right) return [right];
        if (all.Exists(l => l.Kind == wanted)) throw new InvalidDataException(T("There are no rows in this file."));
        if (lists is [var other]) throw new InvalidDataException(F($"This file belongs to \"{NameOf(other.Kind)}\", not to \"{NameOf(wanted.Value)}\"."));
        // Tells what is missing in the row that looks most like the titles.
        var needs = Known.First(k => k.Kind == wanted);
        var closest = sheets.SelectMany(s => s.Rows.Take(40)).Select(r => TableColumns.TitlesIn(r)).MaxBy(t => needs.Columns.Count(c => t.ContainsKey(Values.Title(c)))) ?? [];
        var missing = string.Join(", ", needs.Columns.Take(needs.Needed).Where(c => !closest.ContainsKey(Values.Title(c))));
        throw new InvalidDataException(F($"These columns are missing: {missing}"));
    }

    private static PitList? Recognize(string path, TableSheet sheet)
    {
        for (var at = 0; at < Math.Min(sheet.Rows.Count, 40); at++)
        {
            var titles = TableColumns.TitlesIn(sheet.Rows[at]);
            foreach (var (kind, needed, names) in Known)
                if (names.Take(needed).All(c => titles.ContainsKey(Values.Title(c)))) return new PitList { Kind = kind, Path = path, Sheet = sheet.Name }.Fill(sheet.Rows[(at + 1)..], titles);
        }
        return null;
    }

    private PitList Fill(List<TableRow> rows, Dictionary<string, int> titles)
    {
        columns = new(titles, rows);
        if (Kind == PitKind.People)
        {
            var (code, type) = (columns.Text("Mã Code"), columns.Text("Type"));
            foreach (var row in rows) if (code(row).Length > 0 && type(row).Length > 0) People[code(row)] = TypeOf(type(row));
        }
        else if (Kind == PitKind.Requests)
        {
            var (number, code, name, currency, status, reason) = (columns.Text("Số"), columns.Text("Mã ncc"), columns.Text("Tên nhà cung cấp"), columns.Text("Mã nt"), columns.Text("Tên trạng thái"), columns.Text("Lý do đóng"));
            var (amount, day) = (columns.Amount("Thanh toán"), columns.Date("Ngày"));
            Requests.AddRange(rows.Where(r => number(r).Length > 0 && code(r).Length > 0).Select(r => new PayRequest(r.Number, number(r), code(r), name(r))
            {
                Day = day(r), Amount = amount(r), Currency = currency(r), Status = status(r), Reason = reason(r),
            }));
        }
        else
        {
            var isLedger = Kind == PitKind.Ledger;
            var (number, code, name, remark, request) = (columns.Text(NumberTitle), columns.Text("Mã khách"), columns.Text("Tên khách"), columns.Text("Diễn giải"), columns.Text("Số hóa đơn"));
            var (amount, credit, day) = (columns.Amount(AmountTitle), columns.Amount("Phát sinh có"), columns.Date(isLedger ? "Ngày ghi sổ" : "Ngày"));
            // Fast writes the tax as a negative debit.
            Entries.AddRange(rows.Where(r => number(r).Length > 0 && code(r).Length > 0).Select(r => new Entry(r.Number, number(r), code(r), name(r))
            {
                Day = day(r), Amount = isLedger ? (credit(r) ?? 0) - (amount(r) ?? 0) : amount(r), Remark = remark(r), Request = Kind == PitKind.Invoices ? request(r) : "",
            }));
        }
        return this;
    }

    /// <summary>"Gross" and "Net" are always written the same. Anything else is a remark for somebody who gets both.</summary>
    internal static string TypeOf(string type) => type.Equals("gross", StringComparison.OrdinalIgnoreCase) ? "Gross" : type.Equals("net", StringComparison.OrdinalIgnoreCase) ? "Net" : type;

    private string NumberTitle => Kind == PitKind.Ledger ? "Số ct" : "Số";
    private string AmountTitle => Kind switch { PitKind.Requests => "Thanh toán", PitKind.Invoices => "Tiền thanh toán", PitKind.Payments => "Tiền", _ => "Phát sinh nợ" };

    /// <summary>Where Excel shows a row of this list, with its amount in a color.</summary>
    public ExcelPlace PlaceOf(int row, string number, CellColor? color) =>
        new(Path, Sheet, [row], color is { } known ? [new(columns.At(AmountTitle) + 1, known)] : [], columns.At(NumberTitle) + 1, number);

    /// <summary>A list that begins later can't say that something is missing.</summary>
    public bool Covers(DateTime? day) => day is { } known && Period is { } period && MonthOf(known) >= MonthOf(period.From) && MonthOf(known) <= MonthOf(period.To);

    public static DateTime MonthOf(DateTime day) => new(day.Year, day.Month, 1);
}

using System.IO;
using Tooliko.Tables;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.CoupaFast;

internal enum ListKind { Customers, Coupa, Fast }

/// <summary>An invoice in the list from Coupa.</summary>
internal sealed record CoupaInvoice(int Row, string Number, string Supplier, string Name)
{
    public string Order { get; init; } = "";
    public string Requester { get; init; } = "";
    public string Status { get; init; } = "";
    public string Currency { get; init; } = "";
    public string Term { get; init; } = "";
    public decimal? Total { get; init; }
    public decimal? Tax { get; init; }
    public DateTime? Date { get; init; }
    public DateTime? Created { get; init; }
    public DateTime? Updated { get; init; }

    /// <summary>A rejected or voided invoice isn't supposed to be in Fast.</summary>
    public bool IsApproved => Status.Length == 0 || Status.Equals("Approved", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A purchase invoice that is recorded in Fast. Amounts are in the currency of the invoice.</summary>
internal sealed record FastEntry(int Row, string Number, string Customer, string Name)
{
    /// <summary>The number of the entry in Fast.</summary>
    public string Document { get; init; } = "";
    /// <summary>Only entries that came from Coupa have one.</summary>
    public string CoupaNumber { get; init; } = "";
    public string Remark { get; init; } = "";
    public string Currency { get; init; } = "";
    public string Term { get; init; } = "";
    public decimal? Total { get; init; }
    public decimal? Tax { get; init; }
    public DateTime? Date { get; init; }
    public DateTime? Posted { get; init; }
}

/// <summary>Says which customer in Fast is which supplier in Coupa. A supplier can be several customers.</summary>
internal sealed class CustomerList
{
    private readonly Dictionary<string, List<string>> customers = new(StringComparer.OrdinalIgnoreCase);

    public int Count { get; private set; }

    public void Add(string customer, string supplier)
    {
        Count++;
        if (supplier.Length == 0) return;
        if (!customers.TryGetValue(supplier, out var known)) customers[supplier] = known = [];
        known.Add(customer);
    }

    public bool Knows(string supplier) => customers.ContainsKey(supplier);

    /// <summary>A supplier that isn't in the list may still have the same code in both programs.</summary>
    public IReadOnlyList<string> Of(string supplier) => customers.TryGetValue(supplier, out var known) ? known : [supplier];
}

/// <summary>One of the three files, recognized by its columns.</summary>
internal sealed class DataList
{
    public required ListKind Kind { get; init; }
    public required string Path { get; init; }
    /// <summary>The name of the sheet in Excel. A CSV file has none.</summary>
    public string Sheet { get; init; } = "";
    private TableColumns columns = new([], []);
    public CustomerList Customers { get; } = new();
    public List<CoupaInvoice> Invoices { get; } = [];
    public List<FastEntry> Entries { get; } = [];
    public int Count => Kind switch { ListKind.Customers => Customers.Count, ListKind.Coupa => Invoices.Count, _ => Entries.Count };

    /// <summary>The days that the list covers: when Coupa changed the invoices, and when Fast recorded them. Shows at once when a file is from another month.</summary>
    public (DateTime From, DateTime To)? Period
    {
        get
        {
            var days = (Kind == ListKind.Coupa ? Invoices.Select(i => i.Updated ?? i.Created ?? i.Date) : Entries.Select(e => e.Posted ?? e.Date)).OfType<DateTime>().ToList();
            return days.Count > 0 ? (days.Min(), days.Max()) : null;
        }
    }

    public static string NameOf(ListKind kind) => kind switch { ListKind.Customers => T("Customer list"), ListKind.Coupa => "Coupa", _ => "Fast" };

    // The names that the exports have. The ones that a file must have come first.
    private static readonly (ListKind Kind, int Needed, string[] Columns)[] Known =
    [
        (ListKind.Customers, 2, ["Mã khách", "Mã Coupa"]),
        (ListKind.Coupa, 3, ["Invoice #", "Supplier #", "Gross Total", "Supplier", "Status", "PO Number", "Invoice Date", "Payment Term", "Currency", "Total tax", "Requester", "Created Date", "Last Updated Date"]),
        (ListKind.Fast, 4, ["Số hóa đơn", "Mã khách", "Tiền thanh toán", "Số phiếu COUPA", "Số", "Ngày hóa đơn", "Ngày", "Tên khách", "Diễn giải", "Tiền thuế", "Mã nt", "Thuế nt", "Tiền thanh toán nt", "Mã thanh toán"]),
    ];

    /// <exception cref="InvalidDataException">The file can't be read, isn't one of the three or not the wanted one.</exception>
    /// <param name="wanted">What the user meant to open. Without it, any of the three is right.</param>
    public static DataList Read(string path, ListKind? wanted = null)
    {
        var sheets = TableFile.Read(path);
        foreach (var (sheet, rows) in sheets)
            for (var at = 0; at < Math.Min(rows.Count, 40); at++)
            {
                var titles = TableColumns.TitlesIn(rows[at]);
                foreach (var (kind, needed, columns) in Known)
                {
                    if (!columns.Take(needed).All(c => titles.ContainsKey(Values.Title(c)))) continue;
                    if (wanted is { } other && other != kind) throw new InvalidDataException(F($"This file belongs to \"{NameOf(kind)}\", not to \"{NameOf(other)}\"."));
                    var list = new DataList { Kind = kind, Path = path, Sheet = sheet }.Fill(rows.Skip(at + 1), titles);
                    return list.Count > 0 ? list : throw new InvalidDataException(T("There are no rows in this file."));
                }
            }
        if (wanted is null) throw new InvalidDataException(T("This isn't the customer list and not a list from Coupa or Fast."));
        // Tells what is missing in the row that looks most like the titles.
        var needs = Known.First(k => k.Kind == wanted);
        var closest = sheets.SelectMany(s => s.Rows.Take(40)).Select(r => r.Cells.OfType<string>().Select(Values.Title).ToHashSet()).MaxBy(t => needs.Columns.Count(c => t.Contains(Values.Title(c)))) ?? [];
        var missing = string.Join(", ", needs.Columns.Take(needs.Needed).Where(c => !closest.Contains(Values.Title(c))));
        throw new InvalidDataException(F($"These columns are missing: {missing}"));
    }

    private DataList Fill(IEnumerable<TableRow> source, Dictionary<string, int> titles)
    {
        var rows = source.ToList();
        columns = new(titles, rows);
        var Text = columns.Text;
        var Amount = columns.Amount;
        var Date = columns.Date;

        if (Kind == ListKind.Customers)
        {
            var (customer, supplier) = (Text("Mã khách"), Text("Mã Coupa"));
            foreach (var row in rows) if (customer(row).Length > 0) Customers.Add(customer(row), supplier(row));
        }
        else if (Kind == ListKind.Coupa)
        {
            var (number, supplier, name, order, requester, status, currency, term) = (Text("Invoice #"), Text("Supplier #"), Text("Supplier"), Text("PO Number"), Text("Requester"), Text("Status"), Text("Currency"), Text("Payment Term"));
            var (total, tax, date, created, updated) = (Amount("Gross Total"), Amount("Total tax"), Date("Invoice Date"), Date("Created Date"), Date("Last Updated Date"));
            Invoices.AddRange(rows.Where(r => number(r).Length > 0 && supplier(r).Length > 0).Select(r => new CoupaInvoice(r.Number, number(r), supplier(r), WithoutCode(name(r), supplier(r)))
            {
                Order = order(r), Requester = requester(r), Status = status(r), Currency = currency(r), Term = term(r), Total = total(r), Tax = tax(r), Date = date(r), Created = created(r), Updated = updated(r),
            }));
        }
        else
        {
            var (number, customer, name, document, coupa, remark, currency, term) = (Text("Số hóa đơn"), Text("Mã khách"), Text("Tên khách"), Text("Số"), Text("Số phiếu COUPA"), Text("Diễn giải"), Text("Mã nt"), Text("Mã thanh toán"));
            var (total, tax, foreignTotal, foreignTax, date, posted) = (Amount("Tiền thanh toán"), Amount("Tiền thuế"), Amount("Tiền thanh toán nt"), Amount("Thuế nt"), Date("Ngày hóa đơn"), Date("Ngày"));
            Entries.AddRange(rows.Where(r => customer(r).Length > 0).Select(r => new FastEntry(r.Number, number(r), customer(r), name(r))
            {
                Document = document(r), CoupaNumber = coupa(r), Remark = remark(r), Currency = currency(r), Term = term(r), Total = foreignTotal(r) ?? total(r), Tax = foreignTax(r) ?? tax(r), Date = date(r), Posted = posted(r),
            }));
        }
        return this;
    }

    /// <summary>Where Excel shows an invoice of this list, and what to color there.</summary>
    public ExcelPlace PlaceOf(IReadOnlyList<int> rows, string number, IReadOnlyList<Detail> differences, bool isMissing)
    {
        var isCoupa = Kind == ListKind.Coupa;
        var numbers = columns.At(isCoupa ? "Invoice #" : "Số hóa đơn");
        string[] TitlesOf(Detail detail) => detail switch
        {
            Detail.Total => isCoupa ? ["Gross Total"] : ["Tiền thanh toán nt", "Tiền thanh toán"],
            Detail.Tax => isCoupa ? ["Total tax"] : ["Thuế nt", "Tiền thuế"],
            Detail.Currency => [isCoupa ? "Currency" : "Mã nt"],
            Detail.Supplier => [isCoupa ? "Supplier #" : "Mã khách"],
            Detail.Date => [isCoupa ? "Invoice Date" : "Ngày hóa đơn"],
            Detail.Term => [isCoupa ? "Payment Term" : "Mã thanh toán"],
            Detail.Status => isCoupa ? ["Status"] : [],
            Detail.Number => [isCoupa ? "Invoice #" : "Số hóa đơn"],
            _ => [],
        };
        // Not every export has all columns.
        var colored = isMissing ? [new(numbers + 1, CellColor.Yellow)]
            : differences.Select(d => new ColoredCell(TitlesOf(d).Select(columns.At).FirstOrDefault(c => c >= 0, -1) + 1, d == Detail.Term ? CellColor.Blue : CellColor.Red)).Where(c => c.Column > 0).DistinctBy(c => c.Column).ToList();
        return new(Path, Sheet, rows, colored, numbers + 1, number);
    }

    /// <summary>Coupa writes the code behind the name: "ABC Ltd (S-0001)".</summary>
    private static string WithoutCode(string name, string code) => name.EndsWith($"({code})", StringComparison.OrdinalIgnoreCase) ? name[..^(code.Length + 2)].TrimEnd() : name;
}

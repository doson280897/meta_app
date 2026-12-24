using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Invoices;

/// <summary>One invoice above its products. The texts are made for the screen, so they change with the language.</summary>
public sealed class ProductGroup(InvoiceFile file, IReadOnlyList<Item> items)
{
    public InvoiceFile File => file;
    public Invoice? Invoice => file.Invoice;
    public bool HasProducts => items.Count > 0;
    public decimal Sum { get; } = items.Sum(ProductColumns.Amount);

    public string Number => Invoice is { Number.Length: > 0 } invoice ? invoice.Number : "–";
    public string Date => $"{Invoice?.Date:dd/MM/yyyy}";
    public string Seller => Invoice is { Seller.Name.Length: > 0 } invoice ? invoice.Seller.Name : file.Name;
    public string Count => items.Count == 0 ? "" : items.Count == 1 ? T("1 product") : F($"{items.Count:N0} products");
    public string Total => items.Count == 0 ? "" : $"{Sum.ToString("#,##0.##", CultureInfo.InvariantCulture)} {Invoice!.Currency}";
    public bool IsSure => Doubts.Count == 0;
    public string Doubt => string.Join("  ·  ", Doubts.Select(Show));
    public string Mark => IsSure ? "\uE73E" : "\uE7BA";

    private List<string> Doubts { get; } = [.. new[] { file.Problem, file.Problem.Length > 0 || file.IsFromXml ? "" : file.Note, file.ItemNote, items.Count == 0 && file.Problem.Length == 0 ? "No list of products found" : "" }.Where(t => t.Length > 0)];
}

/// <summary>One line of the list: a product. Without one it only says that the file has no products.</summary>
public sealed class ProductRow(ProductGroup group, Item? item, int order) : INotifyPropertyChanged
{
    private string? search;
    private bool isOpen = true;
    public event PropertyChangedEventHandler? PropertyChanged;
    public ProductGroup Group => group;
    public Item? Product => item;
    public int Order => order;
    /// <summary>The line of the invoice itself, above its products.</summary>
    public bool IsHeading { get; init; }
    /// <summary>For the line of an invoice: its products are shown below it.</summary>
    public bool IsOpen
    {
        get => isOpen;
        set
        {
            if (isOpen == value) return;
            isOpen = value;
            PropertyChanged?.Invoke(this, new(nameof(IsOpen)));
        }
    }
    public bool CanFold => IsHeading && group.HasProducts;
    public object? this[string column] => ProductColumns.Value(this, column);

    /// <summary>Everything about the product and its invoice, without accents.</summary>
    public string Search => search ??= Piece.Fold(string.Join('\n', new[] { group.Number, group.Date, group.Seller, group.File.Name, group.Invoice?.Seller.TaxCode, group.Invoice?.Order }
        .Concat(item is null ? [] : item.Fields.Values).Append(ProductColumns.Text(this[ProductTable.Net])).Append(ProductColumns.Text(this[ProductTable.Price]))));
}

public static partial class ProductColumns
{
    public const string Number = "Number", Date = "Date", Symbol = "Symbol", Seller = "Seller", SellerCode = "SellerCode", Buyer = "Buyer", Currency = "Currency", Order = "Order", File = "File";

    /// <summary>Label, usual width, and if it is a number.</summary>
    private static readonly Dictionary<string, (string Label, double Width, bool IsNumber)> Known = new()
    {
        [ProductTable.No] = ("No.", 52, true), [ProductTable.Code] = ("Product code", 110, false), [ProductTable.Name] = ("Product", 320, false), [ProductTable.Unit] = ("Unit", 74, false),
        [ProductTable.Quantity] = ("Quantity", 84, true), [ProductTable.Price] = ("Unit price", 112, true), [ProductTable.DiscountRate] = ("Discount %", 88, true), [ProductTable.Discount] = ("Discount", 100, true),
        [ProductTable.Net] = ("Amount", 122, true), [ProductTable.TaxRate] = ("Tax rate", 74, true), [ProductTable.Tax] = ("Tax", 104, true), [ProductTable.Gross] = ("Amount with tax", 126, true),
        [ProductTable.Remark] = ("Remark", 140, false), [ProductTable.Notes] = ("Notes", 200, false),
        [Order] = ("Order number", 130, false), [Number] = ("Invoice number", 116, false), [Date] = ("Invoice date", 96, false), [Symbol] = ("Symbol", 90, false), [Seller] = ("Seller", 240, false),
        [SellerCode] = ("Seller tax code", 124, false), [Buyer] = ("Buyer", 240, false), [Currency] = ("Currency", 76, false), [File] = ("File name", 260, false),
    };

    public static readonly string[] OfProduct = [ProductTable.No, ProductTable.Code, ProductTable.Name, ProductTable.Unit, ProductTable.Quantity, ProductTable.Price, ProductTable.DiscountRate, ProductTable.Discount, ProductTable.Net, ProductTable.TaxRate, ProductTable.Tax, ProductTable.Gross, ProductTable.Remark, ProductTable.Notes];
    public static readonly string[] OfInvoice = [Number, Date, Symbol, Seller, SellerCode, Buyer, Order, Currency, File];
    public static readonly string[] Default = [ProductTable.No, ProductTable.Name, ProductTable.Unit, ProductTable.Quantity, ProductTable.Price, ProductTable.Net, ProductTable.TaxRate];

    public static string LabelOf(string column) => Known.TryGetValue(column, out var known) ? T(known.Label) : InvoiceReport.LabelOf(column) is var label && column.StartsWith("TTKhac > ") ? column[9..] : label;
    public static double WidthOf(string column) => Known.TryGetValue(column, out var known) ? known.Width : 130;
    public static bool IsNumber(string column) => Known.TryGetValue(column, out var known) && known.IsNumber;

    /// <summary>What else these files say about their products, such as a delivery note.</summary>
    public static IReadOnlyList<string> Others(IEnumerable<ProductRow> rows) =>
        [.. rows.Where(r => r.Product is not null).SelectMany(r => r.Product!.Fields.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Where(k => !Known.ContainsKey(k) && k != "HHDVu > TChat").Order(StringComparer.CurrentCultureIgnoreCase)];

    /// <summary>The products of all files. Copies of an invoice are left out, files without products stay visible.</summary>
    public static (List<ProductRow> Rows, int Repeated) Rows(IEnumerable<InvoiceFile> files)
    {
        var (rows, repeated, keys) = (new List<ProductRow>(), 0, new HashSet<string>());
        foreach (var file in files)
        {
            var invoice = file.Invoice;
            if (file.CopyOf is not null) { repeated++; continue; }
            var items = file.Problem == "Not an invoice" || invoice is null ? [] : WithoutNotes(invoice.Items);
            // The same invoice as PDF and XML, or saved twice.
            if (invoice is { Number.Length: > 0, Seller.TaxCode.Length: > 0, Date: not null } && items.Count > 0 && !keys.Add($"{invoice.Key}|{invoice.Date:d}|{items.Sum(Amount)}")) { repeated++; continue; }
            var group = new ProductGroup(file, items);
            if (items.Count == 0) rows.Add(new(group, null, rows.Count));
            foreach (var item in items) rows.Add(new(group, item, rows.Count));
        }
        return (rows, repeated);
    }

    /// <summary>In XML, a remark is an item of its own. It belongs to the product above it.</summary>
    private static List<Item> WithoutNotes(IReadOnlyList<Item> items)
    {
        var products = new List<Item>();
        foreach (var item in items)
        {
            var isNote = item.IsNote || item.Net is null or 0 && Numbers.Parse(item.Fields.GetValueOrDefault(ProductTable.Quantity)) is null or 0 && Numbers.Parse(item.Fields.GetValueOrDefault(ProductTable.Price)) is null or 0;
            if (!isNote || products.Count == 0) products.Add(item);
            else if (item.Name.Length > 0)
                products[^1] = products[^1] with { Fields = new Dictionary<string, string>(products[^1].Fields) { [ProductTable.Notes] = $"{products[^1].Fields.GetValueOrDefault(ProductTable.Notes)} {item.Name}".Trim() } };
        }
        return products;
    }

    /// <summary>A discount is taken off, however it is printed.</summary>
    public static decimal Amount(Item item) => item.Net is not { } net ? 0 : item.IsDiscount && net > 0 ? -net : net;

    public static object? Value(ProductRow row, string column)
    {
        var (invoice, item) = (row.Group.Invoice, row.Product);
        switch (column)
        {
            case Number: return invoice?.Number;
            case Date: return invoice?.Date;
            case Symbol: return invoice?.Symbol;
            case Seller: return invoice?.Seller.Name;
            case SellerCode: return invoice?.Seller.TaxCode;
            case Buyer: return invoice?.Buyer.Name;
            case Currency: return item is null ? null : invoice?.Currency;
            case File: return row.Group.File.Name;
        }
        if (item is null) return column == ProductTable.Name ? T(row.Group.File.Problem.Length > 0 ? "No products read" : "No list of products found") : null;
        // Titles of other columns are written differently by every seller: "Total price", "Total Price".
        var text = item.Fields.GetValueOrDefault(column) ?? (Known.ContainsKey(column) ? "" : item.Fields.FirstOrDefault(f => f.Key.Equals(column, StringComparison.OrdinalIgnoreCase)).Value ?? "");
        switch (column)
        {
            case Order: return OrderIn($"{item.Name} {item.Fields.GetValueOrDefault(ProductTable.Notes)}") is { Length: > 0 } own ? own : invoice?.Order;
            case ProductTable.Name: return item.Name;
            case ProductTable.No: return decimal.TryParse(text.TrimEnd('.'), NumberStyles.None, CultureInfo.InvariantCulture, out var no) ? no : text;
            case ProductTable.Net: return item.Net is null ? null : Amount(item);
            case ProductTable.TaxRate: return Rate(item, invoice!) is { Length: > 0 } rate ? Numbers.RateName(rate) : null;
            case ProductTable.Tax: return Tax();
            case ProductTable.Gross: return Numbers.Parse(text) ?? (item.Net is null || Tax() is not { } tax ? null : Amount(item) + tax);
        }
        return IsNumber(column) ? Numbers.Parse(text) : text;

        // Many invoices print the tax only once for everything.
        decimal? Tax() => Numbers.Parse(item.Fields.GetValueOrDefault(ProductTable.Tax)) ?? ((item with { Rate = Rate(item, invoice!) }).Tax(invoice!.Currency) is { } tax ? item.IsDiscount && item.Net > 0 ? -tax : tax : null);
    }

    private static string Rate(Item item, Invoice invoice) => item.Rate.Length > 0 ? item.Rate : invoice.OnlyRate;

    public static string Text(object? value) => value switch
    {
        null => "",
        DateTime date => $"{date:dd/MM/yyyy}",
        decimal number => number.ToString("#,##0.####", CultureInfo.InvariantCulture),
        _ => value.ToString()!,
    };

    /// <summary>The number of the buyer's order, such as "PO: VN0012345678".</summary>
    public static string OrderIn(string text) => OrderNumber().Match(text) is { Success: true } match ? match.Groups[1].Value : "";

    /// <summary>The tax rate, when the invoice has only one for all products.</summary>
    public static string RateIn(string text)
    {
        var rates = PrintedRate().Matches(Piece.Fold(text)).Select(m => m.Groups[1].Value).Distinct().ToList();
        return rates.Count == 1 ? rates[0] + "%" : "";
    }

    [GeneratedRegex(@"(?<![\p{L}\d])(?:P\.?O\.?|purchase order|đơn (?:đặt )?hàng|order)(?!\p{L})[\s\p{P}\p{S}]*(?:(?:P\.?O\.?|số|no|number)(?!\p{L})[\s\p{P}\p{S}]*){0,3}([A-Z]{0,4}\d{6,}(?:-\d{1,3})?)", RegexOptions.IgnoreCase)] private static partial Regex OrderNumber();
    [GeneratedRegex(@"(?:thue suat|vat rate|tax rate)[^\d%]{0,40}%?\s*(\d{1,2})\s*%")] private static partial Regex PrintedRate();
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace Tooliko.Tools.Invoices;

public enum FileKind { Xml, Html, Pdf }

public sealed record Party(string Name, string TaxCode, string Address)
{
    public static readonly Party None = new("", "", "");
}

/// <summary>One line of the tax summary, such as everything at 8%.</summary>
public sealed record TaxLine(string Rate, decimal Net, decimal Tax);

public sealed record Item(string Name, decimal? Net, string Rate, bool IsDiscount, bool IsNote, IReadOnlyDictionary<string, string> Fields)
{
    public decimal? Tax(string currency) =>
        Net is not { } net || Numbers.Percent(Rate) is not { } percent ? null : Math.Round(net * percent / 100, currency is "VND" or "" ? 0 : 2, MidpointRounding.AwayFromZero);
}

/// <summary>What an invoice says. Only XML has all of it: from PDF and most HTML files come the number, the date, the tax codes and the products.</summary>
public sealed class Invoice
{
    public string Number { get; init; } = "";
    public DateTime? Date { get; init; }
    /// <summary>Form and symbol together, such as 1C25TAA.</summary>
    public string Symbol { get; init; } = "";
    public Party Seller { get; set; } = Party.None;
    public Party Buyer { get; set; } = Party.None;
    public string Currency { get; set; } = "VND";
    public decimal? Rate { get; init; }
    public decimal? Net { get; init; }
    public decimal? Tax { get; init; }
    public decimal? Total { get; init; }
    public decimal Fees { get; init; }
    public string TaxOfficeCode { get; init; } = "";
    public bool IsSigned { get; init; }
    /// <summary>1: replaces another invoice, 2: corrects another invoice, 0: neither.</summary>
    public int Relation { get; init; }
    public string RelatedSymbol { get; init; } = "";
    public string RelatedNumber { get; init; } = "";
    public IReadOnlyList<TaxLine> TaxLines { get; init; } = [];
    public IReadOnlyList<Item> Items { get; set; } = [];
    /// <summary>Every value outside the item list, by "Parent > Name".</summary>
    public IReadOnlyDictionary<string, string> Fields { get; init; } = new Dictionary<string, string>();
    public bool IsFull { get; init; }
    /// <summary>The number of the buyer's order, if the invoice names it outside its products.</summary>
    public string Order { get; set; } = "";
    /// <summary>The tax rate, when it is printed once for all products.</summary>
    public string OnlyRate { get; set; } = "";

    public string Key => $"{Seller.TaxCode}|{Symbol}|{Number}".ToUpperInvariant();
    /// <summary>For adding up different currencies. Null when a foreign currency has no exchange rate.</summary>
    public decimal? InVnd(decimal? amount) => Currency == "VND" ? amount : Rate is > 0 ? amount * Rate : null;
}

/// <summary>A file, or a file inside a ZIP file.</summary>
public sealed class InvoiceFile(string path, string? entry, FileKind kind)
{
    public string Path { get; } = path;
    /// <summary>Its place in the ZIP file. For a ZIP file inside a ZIP file: "inner.zip|invoice.xml".</summary>
    public string? Entry { get; } = entry;
    public FileKind Kind { get; } = kind;
    public string Name { get; } = System.IO.Path.GetFileName(entry?.Split('|')[^1] ?? path);
    public string Id => Entry is null ? Path : $"{Path}|{Entry}";
    /// <summary>Files of one invoice often have the same name and only another extension.</summary>
    public string Stem => System.IO.Path.ChangeExtension(Id, null);
    public Invoice? Invoice { get; set; }
    /// <summary>Why the file can't be used. Empty when it was read.</summary>
    public string Problem { get; set; } = "";
    /// <summary>Where the details came from, if not from the file itself, or what isn't certain about them.</summary>
    public string Note { get; set; } = "";
    /// <summary>The note is something a person should check before using the name.</summary>
    public bool IsDoubtful => Problem.Length == 0 && Note.Length > 0 && !IsFromXml;
    public bool IsFromXml { get; set; }
    /// <summary>A scan: its letters were recognized and can be wrong.</summary>
    public bool IsFromPicture { get; set; }
    /// <summary>What isn't certain about the list of products.</summary>
    public string ItemNote { get; set; } = "";
    public string Hash { get; set; } = "";
    public InvoiceFile? CopyOf { get; set; }
}

public static partial class Numbers
{
    /// <summary>
    /// Reads an amount without using the language of the PC. The standard form in invoices is 1234.5. Some
    /// programs write 1.234.567 or 1,234,567.50, which is recognized by its separators.
    /// </summary>
    public static decimal? Parse(string? text)
    {
        text = text is null ? "" : Blank().Replace(text, "");
        if (text.Length == 0) return null;
        if (!Standard().IsMatch(text))
        {
            int comma = text.LastIndexOf(','), dot = text.LastIndexOf('.');
            if (comma >= 0 && dot >= 0) text = comma > dot ? text.Replace(".", "").Replace(',', '.') : text.Replace(",", "");
            else if (Thousands().IsMatch(text)) text = text.Replace(",", "").Replace(".", "");
            else text = text.Replace(',', '.');
        }
        return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    /// <summary>Like 1.234.567.</summary>
    public static bool HasManyDots(string text) => ManyDots().IsMatch(text.Trim());
    /// <summary>Like 540.000.</summary>
    public static bool HasOneDotGroup(string text) => OneDot().IsMatch(text.Trim());

    /// <summary>Reads a tax rate: "8%", "8" and "0.08" are 8. Untaxed goods (KCT, KKKNT) count as 0. Null if it isn't known.</summary>
    public static decimal? Percent(string rate)
    {
        rate = rate.Trim();
        if (rate.ToUpperInvariant() is "KCT" or "KKKNT" or "KCT/KKKNT") return 0;
        var value = Parse(rate.TrimEnd('%'));
        return value is > 0 and < 1 && !rate.EndsWith('%') ? value * 100 : value;
    }

    /// <summary>One spelling for each rate, so 8, 8% and 8.0% are added up together.</summary>
    public static string RateName(string rate) =>
        rate.Trim().ToUpperInvariant() is "KCT" or "KKKNT" ? rate.Trim().ToUpperInvariant()
        : Percent(rate) is { } percent ? percent.ToString("0.##", CultureInfo.InvariantCulture) + "%" : rate.Trim();

    public static DateTime? Date(string? text)
    {
        text = text?.Trim() ?? "";
        // Day first, as in Vietnam. A month first is never guessed: 08/09 would silently become the wrong day.
        string[] formats = ["yyyy-MM-dd", "yyyy/MM/dd", "yyyyMMdd", "d/M/yyyy", "d-M-yyyy", "d.M.yyyy"];
        var day = text.Split('T', ' ')[0];
        return DateTime.TryParseExact(day, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year is > 1999 and < 2100 ? date : null;
    }

    /// <summary>XML says 123 where the printed invoice says 00000123.</summary>
    public static string InvoiceNumber(string text) => text.Trim().TrimStart('0') is { Length: > 0 } number ? number : text.Trim();

    /// <summary>Checks the last digit of a company's tax code. Personal numbers with 12 digits have none.</summary>
    public static bool IsTaxCode(string code)
    {
        if (!TaxCode().IsMatch(code)) return false;
        if (code.Length == 12) return true;
        int[] weights = [31, 29, 23, 19, 17, 13, 7, 5, 3];
        var sum = weights.Select((weight, i) => weight * (code[i] - '0')).Sum();
        return 10 - sum % 11 == code[9] - '0';
    }

    [GeneratedRegex(@"[\s\u00A0\u202F]")] private static partial Regex Blank();
    [GeneratedRegex(@"^[-+]?\d+(\.\d+)?([eE][-+]?\d+)?$")] private static partial Regex Standard();
    [GeneratedRegex(@"^[-+]?[1-9]\d{0,2}([.,]\d{3})+$")] private static partial Regex Thousands();
    [GeneratedRegex(@"^-?\d{1,3}(\.\d{3}){2,}(,\d+)?$")] private static partial Regex ManyDots();
    [GeneratedRegex(@"^-?[1-9]\d{0,2}\.\d{3}$")] private static partial Regex OneDot();
    [GeneratedRegex(@"^(\d{10}(-?\d{3})?|\d{12})$")] private static partial Regex TaxCode();
}

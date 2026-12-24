using System.Globalization;
using System.Text.RegularExpressions;

namespace MetaApp.Tools.Invoices;

/// <summary>Invoices from other countries: numbers with letters, months as words, and no Vietnamese symbol.</summary>
public static partial class ForeignInvoice
{
    /// <summary>Adds what is missing. Values that were already found stay.</summary>
    public static Invoice Complete(Invoice invoice, PageText page, ref string doubt)
    {
        if (invoice.Symbol.Length > 0 || invoice.Number.Length > 0 && invoice.Date is not null) return invoice;
        var number = invoice.Number.Length > 0 ? invoice.Number : Value(page, NumberLabel(), text => Number().Match(text) is { Success: true } m && m.Value.Any(char.IsDigit) ? m.Value : null) ?? "";
        var date = invoice.Date;
        if (date is null && Value(page, DateLabel(), text => ParseDate(text)?.ToString("O")) is { } found) (date, doubt) = (DateTime.Parse(found, CultureInfo.InvariantCulture), "");
        return new()
        {
            Number = number, Date = date, Symbol = invoice.Symbol, Total = invoice.Total, Buyer = invoice.Buyer, Currency = invoice.Currency,
            Seller = invoice.Seller.Name.Length > 0 ? invoice.Seller : invoice.Seller with { Name = SellerName(page) },
        };
    }

    /// <summary>The currency the page names. Without any, it is dong.</summary>
    public static string CurrencyOf(IEnumerable<PageText> pages, bool isVietnamese)
    {
        var texts = pages.SelectMany(p => p.Lines).Select(l => string.Join(' ', l.Select(p => p.Text))).ToList();
        foreach (var text in texts) if (CurrencyLabel().Match(Piece.Fold(text)) is { Success: true } match) return match.Groups[1].Value.ToUpperInvariant();
        if (isVietnamese) return "VND";
        return texts.SelectMany(t => CurrencyCode().Matches(t)).GroupBy(m => m.Value).MaxBy(g => g.Count())?.Key ?? "VND";
    }

    /// <summary>What stands behind a label: in the same piece, or in the next one to the right.</summary>
    private static string? Value(PageText page, Regex label, Func<string, string?> read)
    {
        foreach (var line in page.Lines)
            for (var i = 0; i < line.Count; i++)
                if (label.Match(line[i].Plain) is { Success: true } match)
                {
                    var rest = line[i].Text[(match.Index + match.Length)..].Trim(' ', ':', '.');
                    if (rest.Length == 0 && i + 1 < line.Count) rest = line[i + 1].Text.Trim(' ', ':', '.');
                    if (read(rest) is { } value) return value;
                }
        return null;
    }

    /// <summary>Day first, as in Vietnam and Europe. With a word for the month there is no doubt.</summary>
    public static DateTime? ParseDate(string text)
    {
        if (DateText().Match(text) is not { Success: true } match) return null;
        var value = Separators().Replace(match.Value, " ").Trim();
        string[] formats = ["d MMM yy", "d MMM yyyy", "d MMMM yyyy", "MMM d yyyy", "MMMM d yyyy", "yyyy M d", "yyyy MMM d", "d M yyyy", "M d yyyy"];
        foreach (var format in formats)
            if (DateTime.TryParseExact(value, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year is > 1999 and < 2100) return date;
        return null;
    }

    private static string SellerName(PageText page) =>
        page.Lines.Where(l => l[0].Middle < page.Height * 0.12).SelectMany(l => l).FirstOrDefault(p => Company().IsMatch(p.Plain))?.Text.Trim() ?? "";

    private const RegexOptions Any = RegexOptions.CultureInvariant;
    [GeneratedRegex(@"(invoice|\binv\.?|\bbill|credit note)\s*(no|number|num|nbr|#|id)\b\.?", Any)] private static partial Regex NumberLabel();
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9/_-]{1,29}")] private static partial Regex Number();
    [GeneratedRegex(@"^\s*(invoice\s*|issued?\s*|billing\s*)?date(d| of issue| issued)?\b(?!\(s)", Any)] private static partial Regex DateLabel();
    [GeneratedRegex(@"\b(\d{1,2}(st|nd|rd|th)?[\s./-]+[A-Za-z]{3,9}[\s.,/-]+\d{2,4}|[A-Za-z]{3,9}[\s.]+\d{1,2}(st|nd|rd|th)?[\s,]+\d{4}|20\d{2}[./-]([A-Za-z]{3}|\d{1,2})[./-]\d{1,2}|\d{1,2}[./-]\d{1,2}[./-]20\d{2})\b")] private static partial Regex DateText();
    [GeneratedRegex(@"(?<=\d)(st|nd|rd|th)\b|[\s.,/-]+")] private static partial Regex Separators();
    [GeneratedRegex(@"\b(limited|ltd|llc|inc|corp|corporation|gmbh|b\.?v|s\.?a|plc|company|pte|sdn)\b", Any)] private static partial Regex Company();
    [GeneratedRegex(@"(?:dong tien|loai tien|tien te|currency)[^:]{0,40}:?\s*\b(vnd|usd|eur|jpy|gbp|sgd|hkd|cny|krw|thb|aud|chf|twd|myr)\b", Any)] private static partial Regex CurrencyLabel();
    [GeneratedRegex(@"\b(VND|USD|EUR|JPY|GBP|SGD|HKD|CNY|KRW|THB|AUD|CHF|TWD|MYR)\b")] public static partial Regex CurrencyCode();
}

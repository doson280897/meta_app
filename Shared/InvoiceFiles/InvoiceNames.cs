using System.Buffers;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Tooliko.Core;

namespace Tooliko.InvoiceFiles;

/// <summary>Makes file names from a pattern such as {date}_{number}.</summary>
public static partial class InvoiceNames
{
    public const string Default = "{date}_{number}";
    public static readonly string[] Examples = [Default, "{date}_{symbol}_{number}", "{date}_{number}_{seller}", "{date}_{number}_{sellertax}", "{symbol}_{number}_{total}"];
    public const string Parts = "{date} {year} {month} {day} {number} {symbol} {seller} {sellertax} {buyer} {buyertax} {total}";

    public static string Create(string pattern, Invoice invoice, FileKind kind)
    {
        var name = Part().Replace(pattern, match => match.Groups[1].Value.ToLowerInvariant() switch
        {
            "date" => invoice.Date?.ToString("yyMMdd") ?? "",
            "year" => invoice.Date?.ToString("yyyy") ?? "",
            "month" => invoice.Date?.ToString("MM") ?? "",
            "day" => invoice.Date?.ToString("dd") ?? "",
            "number" => invoice.Number,
            "symbol" => invoice.Symbol,
            "seller" => Short(invoice.Seller.Name),
            "sellertax" => invoice.Seller.TaxCode,
            "buyer" => Short(invoice.Buyer.Name),
            "buyertax" => invoice.Buyer.TaxCode,
            "total" => invoice.Total?.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) ?? "",
            _ => match.Value,
        });
        // A part without a value leaves its separators behind.
        name = Clean(Repeated().Replace(name, "$1").Trim('_', '-', ' '));
        return name.Length == 0 ? "" : name + "." + kind.ToString().ToLowerInvariant();
    }

    /// <summary>Leaves out the words that nearly every company name starts with.</summary>
    private static string Short(string name)
    {
        var text = CompanyKind().Replace(name.Trim(), "").Trim(' ', '-', ',');
        if (text.Length == 0) text = name.Trim();
        return text.Length <= 40 ? text : text[..40].TrimEnd();
    }

    private static readonly SearchValues<char> NotAllowed = SearchValues.Create(Path.GetInvalidFileNameChars());

    /// <summary>Removes what Windows doesn't allow in a file name.</summary>
    public static string Clean(string name)
    {
        name = string.Concat(name.Select(c => NotAllowed.Contains(c) ? '-' : c)).Trim().TrimEnd('.');
        if (name.Length > 150) name = name[..150].TrimEnd(' ', '.');
        return Reserved().IsMatch(name) ? "_" + name : name;
    }

    [GeneratedRegex(@"\{(\w+)\}")] private static partial Regex Part();
    [GeneratedRegex(@"([_\- ])(?:[_\-]| (?=[_\- ]))+")] private static partial Regex Repeated();
    [GeneratedRegex(@"^(?:(?:chi\s*nhánh|tổng\s*công\s*ty|công\s*ty|cty|trách\s*nhiệm\s*hữu\s*hạn|tnhh|cổ\s*phần|cp|một\s*thành\s*viên|mtv|thương\s*mại|tm|dịch\s*vụ|dv|doanh\s*nghiệp\s*tư\s*nhân|dntn|hộ\s*kinh\s*doanh|và|&|-)(?:\s+|$))+", RegexOptions.IgnoreCase)] private static partial Regex CompanyKind();
    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)] private static partial Regex Reserved();
}

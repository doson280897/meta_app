using System.Text.RegularExpressions;

namespace Tooliko.InvoiceFiles;

/// <summary>Finds what an invoice only mentions somewhere in its text.</summary>
public static partial class PrintedText
{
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

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tooliko.Tables;

/// <summary>Reads cells that can be a text, a number or a date.</summary>
public static partial class Values
{
    public static string Text(object? cell) => cell switch
    {
        null => "",
        string text => text,
        decimal number => number.ToString("0.##########", CultureInfo.InvariantCulture),
        DateTime date => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
        _ => cell.ToString() ?? "",
    };

    /// <summary>The last separator is the decimal one, unless it only splits the thousands.</summary>
    public static decimal? Amount(object? cell)
    {
        if (cell is decimal number) return number;
        if (cell is not string text) return null;
        text = NoAmount().Replace(text, "");
        var isNegative = text.StartsWith('-') || text.StartsWith('(');
        text = text.Trim('-', '(', ')');
        var last = text.LastIndexOfAny(['.', ',']);
        if (last >= 0)
        {
            var both = text.Contains('.') && text.Contains(',');
            var isThousands = !both && Thousands().IsMatch(text);
            text = isThousands ? text.Replace(".", "").Replace(",", "") : text[..last].Replace(".", "").Replace(",", "") + "." + text[(last + 1)..];
        }
        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out number) ? isNegative ? -number : number : null;
    }

    [GeneratedRegex(@"[^\d.,()\-]")] private static partial Regex NoAmount();
    [GeneratedRegex(@"^\d{1,3}([.,]\d{3})+$")] private static partial Regex Thousands();
    [GeneratedRegex(@"^\s*(\d{1,4})[/.\-](\d{1,2})[/.\-](\d{1,4})\b")] private static partial Regex DayText();

    /// <summary>Some programs write dates as their user likes them. A whole column shows which way: no month is above 12.</summary>
    public static bool IsMonthFirst(IEnumerable<object?> column)
    {
        var parts = column.OfType<string>().Select(t => DayText().Match(t)).Where(m => m.Success && m.Groups[1].Length <= 2).Select(m => (First: int.Parse(m.Groups[1].Value), Second: int.Parse(m.Groups[2].Value))).ToList();
        return parts.Any(p => p.Second > 12) && !parts.Any(p => p.First > 12);
    }

    public static DateTime? Date(object? cell, bool monthFirst = false)
    {
        if (cell is DateTime date) return date.Date;
        if (cell is not string text || DayText().Match(text) is not { Success: true } match) return null;
        var (one, two, three) = (int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), int.Parse(match.Groups[3].Value));
        var (year, month, day) = match.Groups[1].Length == 4 ? (one, two, three) : monthFirst ? (three, one, two) : (three, two, one);
        if (year < 100) year += 2000;
        return year is >= 1900 and <= 2200 && month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month) ? new(year, month, day) : null;
    }

    /// <summary>The number of an invoice or entry without signs and zeros at the start, because not every program keeps them.</summary>
    public static string Key(string number)
    {
        var key = string.Concat(number.ToUpperInvariant().Where(char.IsLetterOrDigit)).TrimStart('0');
        return key.Length > 0 ? key : number.Trim();
    }

    /// <summary>Titles may be written with other accents, capitals and spaces.</summary>
    public static string Title(string title) => string.Concat(title.Normalize(NormalizationForm.FormD).ToLowerInvariant().Replace('đ', 'd').Where(c => char.IsAsciiLetterOrDigit(c) || c == '#'));

    /// <summary>For a search without accents and capitals.</summary>
    public static string Fold(string text) => string.Concat(text.ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)).Replace('đ', 'd');

    /// <summary>Do all words appear in a text made with <see cref="Fold"/>? An amount is also found with other separators, or without them.</summary>
    public static bool HasAll(string text, IEnumerable<string> words) => words.All(w => text.Contains(w) || w.All(c => char.IsAsciiDigit(c) || c is '.' or ',') && w.Trim('.', ',').Length > 3 && text.Contains(w.Replace(".", "").Replace(",", "")));

    /// <summary>An amount as Windows writes numbers.</summary>
    public static string Money(decimal? amount) => amount?.ToString("#,##0.##") ?? "–";

    public static string Day(DateTime? date) => date?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "–";

    /// <summary>"01/12 – 29/12/2026"</summary>
    public static string Days((DateTime From, DateTime To)? period) => period is not { } days ? "" : days.From == days.To ? Day(days.To)
        : $"{(days.From.Year == days.To.Year ? days.From.ToString("dd/MM", CultureInfo.InvariantCulture) : Day(days.From))} – {Day(days.To)}";

    /// <summary>Ready for the clipboard, from where Excel splits it into cells.</summary>
    public static string Table(IEnumerable<IReadOnlyList<string>> rows) =>
        string.Join("\r\n", rows.Select(cells => string.Join('\t', cells.Select(c => c.Replace('\t', ' ').Replace('\u00A0', ' ').Replace('\n', ' ').Replace("\r", "")))));
}

/// <summary>The rows below a line of titles. A column that a file doesn't have is empty.</summary>
public sealed class TableColumns(Dictionary<string, int> titles, IReadOnlyList<TableRow> rows)
{
    /// <summary>The place of a column, or -1.</summary>
    public int At(string title) => titles.GetValueOrDefault(Values.Title(title), -1);

    public Func<TableRow, string> Text(string title)
    {
        var at = At(title);
        return r => Values.Text(r[at]);
    }

    public Func<TableRow, decimal?> Amount(string title)
    {
        var at = At(title);
        return r => Values.Amount(r[at]);
    }

    public Func<TableRow, DateTime?> Date(string title)
    {
        var at = At(title);
        var monthFirst = Values.IsMonthFirst(rows.Select(r => r[at]));
        return r => Values.Date(r[at], monthFirst);
    }

    /// <summary>The titles in a row, each with its place.</summary>
    public static Dictionary<string, int> TitlesIn(TableRow row)
    {
        var titles = new Dictionary<string, int>();
        for (var i = 0; i < row.Cells.Length; i++) if (row[i] is string title) titles.TryAdd(Values.Title(title), i);
        return titles;
    }
}

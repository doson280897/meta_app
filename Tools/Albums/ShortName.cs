using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tooliko.Tools.Albums;

/// <summary>Makes long album titles short, without changing the saved title.</summary>
public static partial class ShortName
{
    private const int LongTitle = 45, MostLetters = 60;

    [GeneratedRegex(@"\s+[-|–—»·]\s+([^-|–—»·]+)$")]
    private static partial Regex Ending();
    [GeneratedRegex(@"\s*[,;:|–—(\[]\s*|\s+[-~]\s+|\s+(?:với|with|cùng|khi)\s+", RegexOptions.IgnoreCase)]
    private static partial Regex Break();

    /// <summary>The name to show, as the user chose in the menu.</summary>
    public static string Show(string title, Uri address) => Core.AppSettings.Current.ShortAlbumNames ? From(title, address) : title;

    public static string From(string title, Uri address)
    {
        var text = WithoutSite(title.Trim(), address);
        if (text.Length <= LongTitle) return text;
        return FromAddress(text, address) ?? Cut(text);
    }

    /// <summary>Removes the site's name from the end.</summary>
    private static string WithoutSite(string title, Uri address)
    {
        if (address.IsFile || Ending().Match(title) is not { Success: true, Index: > 0 } end) return title;
        var labels = address.Host.Split('.');
        var site = Plain(labels.Length > 1 ? labels[^2] : labels[0]);
        return site.Length > 2 && Plain(end.Groups[1].Value).Contains(site) ? title[..end.Index].Trim() : title;
    }

    /// <summary>Many sites have a short name in the address. Keeps the words of the title that are also there,
    /// so accents and capitals stay as the site wrote them.</summary>
    private static string? FromAddress(string title, Uri address)
    {
        var last = Uri.UnescapeDataString(address.Segments.LastOrDefault(s => s != "/")?.Trim('/') ?? "");
        var wanted = GalleryReader.Extension().Replace(last, "").Split(['-', '_', ' ', '+'], StringSplitOptions.RemoveEmptyEntries).Select(Plain).Where(w => w.Length > 0).ToArray();
        var words = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // An address that is only a number, or as long as the title, doesn't help.
        if (wanted.Count(w => w.Any(char.IsLetter)) < 2 || wanted.Length > words.Length * 0.7) return null;

        // The longest run of words that both have, in the same order.
        var plain = words.Select(Plain).ToArray();
        var best = new int[wanted.Length + 1, words.Length + 1];
        for (var i = wanted.Length - 1; i >= 0; i--)
            for (var j = words.Length - 1; j >= 0; j--)
                best[i, j] = wanted[i] == plain[j] ? best[i + 1, j + 1] + 1 : Math.Max(best[i + 1, j], best[i, j + 1]);
        if (best[0, 0] < 2 || best[0, 0] < wanted.Length * 0.7) return null;
        var kept = new List<string>();
        for (int i = 0, j = 0; i < wanted.Length && j < words.Length;)
        {
            if (wanted[i] == plain[j])
            {
                kept.Add(words[j].Trim(',', ';', ':', '"', '“', '”', '(', ')'));
                (i, j) = (i + 1, j + 1);
            }
            else if (best[i + 1, j] >= best[i, j + 1]) i++;
            else j++;
        }
        var result = string.Join(' ', kept);
        return result.Length <= MostLetters ? result : null;
    }

    /// <summary>Ends at a natural place, or else after a whole word.</summary>
    private static string Cut(string title)
    {
        foreach (Match stop in Break().Matches(title))
            if (stop.Index is >= 20 and <= MostLetters) return title[..stop.Index].Trim();
        if (title.Length <= MostLetters) return title;
        var end = title.LastIndexOf(' ', MostLetters);
        if (end < 20) end = char.IsHighSurrogate(title[MostLetters - 1]) ? MostLetters - 1 : MostLetters;
        return title[..end].TrimEnd(' ', ',', '-', '"') + "…";
    }

    /// <summary>Only plain small letters and digits, for comparing.</summary>
    private static string Plain(string text)
    {
        var result = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (char.IsLetterOrDigit(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                result.Append(c is 'đ' or 'Đ' ? 'd' : char.ToLowerInvariant(c));
        return result.ToString();
    }
}

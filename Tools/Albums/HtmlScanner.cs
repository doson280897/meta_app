using System.Net;
using System.Text.RegularExpressions;

namespace MetaApp.Tools.Albums;

/// <summary>A tag, or a piece of text when <see cref="Tag"/> is empty.</summary>
internal sealed record HtmlPart(string Tag, bool Closing, string Text, Dictionary<string, string> Attributes)
{
    public string this[string name] => Attributes.GetValueOrDefault(name, "");
}

/// <summary>Splits HTML into tags and text. Broken markup is tolerated, as in browsers.</summary>
internal static partial class HtmlScanner
{
    private static readonly Dictionary<string, string> None = [];

    [GeneratedRegex("""([^\s"'<>/=]+)(?:\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+)))?""")]
    private static partial Regex Attribute();

    public static IEnumerable<HtmlPart> Scan(string html)
    {
        var at = 0;
        while (at < html.Length)
        {
            var open = html.IndexOf('<', at);
            if (open < 0) open = html.Length;
            if (open > at) yield return new HtmlPart("", false, WebUtility.HtmlDecode(html[at..open]), None);
            if (open >= html.Length - 1) yield break;

            if (string.CompareOrdinal(html, open, "<!--", 0, 4) == 0)
            {
                var end = html.IndexOf("-->", open + 4, StringComparison.Ordinal);
                at = end < 0 ? html.Length : end + 3;
                continue;
            }
            var closing = html[open + 1] == '/';
            var nameStart = open + (closing ? 2 : 1);
            var nameEnd = nameStart;
            while (nameEnd < html.Length && (char.IsAsciiLetterOrDigit(html[nameEnd]) || html[nameEnd] is '-' or ':')) nameEnd++;
            var close = TagEnd(html, nameEnd);
            if (nameEnd == nameStart)
            {
                // "<!doctype>", or a bare "<" in text.
                at = html[open + 1] is '!' or '?' ? close + 1 : open + 1;
                continue;
            }
            var name = html[nameStart..nameEnd].ToLowerInvariant();
            var attributes = None;
            if (!closing)
            {
                attributes = new(StringComparer.OrdinalIgnoreCase);
                foreach (Match m in Attribute().Matches(html[nameEnd..Math.Min(close, html.Length)]))
                    attributes.TryAdd(m.Groups[1].Value,
                        WebUtility.HtmlDecode(m.Groups[2].Value + m.Groups[3].Value + m.Groups[4].Value).Trim());
            }
            at = Math.Min(close + 1, html.Length);
            if (!closing && name is "script" or "style")
            {
                var end = html.IndexOf("</" + name, at, StringComparison.OrdinalIgnoreCase);
                if (end < 0) end = html.Length;
                yield return new HtmlPart(name, false, html[at..end], attributes);
                at = end;
                continue;
            }
            yield return new HtmlPart(name, closing, "", attributes);
        }
    }

    private static int TagEnd(string html, int at)
    {
        var quote = '\0';
        for (var previous = '\0'; at < html.Length; at++)
        {
            var c = html[at];
            if (quote != '\0') { if (c == quote) quote = '\0'; }
            else if (c is '"' or '\'' && previous == '=') quote = c;
            else if (c == '>') return at;
            if (!char.IsWhiteSpace(c)) previous = c;
        }
        return html.Length;
    }
}

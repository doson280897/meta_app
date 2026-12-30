using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Tooliko.Tools.Invoices;

/// <summary>Gives the text of an HTML page places as in a browser, as far as tables and lines decide them.</summary>
public static partial class HtmlPage
{
    private const double Letter = 6, LineHeight = 14;

    /// <summary>Lines of text, or a cell of a table.</summary>
    private sealed class Flow
    {
        public List<List<(string Text, double Left)>> Lines { get; } = [];
        public StringBuilder Text { get; } = new();
        public int Columns { get; init; } = 1;
        public int Rows { get; init; } = 1;
        public double Width => Lines.SelectMany(l => l).Select(p => p.Left + p.Text.Length * Letter).DefaultIfEmpty(0).Max();

        public void EndLine()
        {
            var line = new List<(string, double)>();
            var left = 0.0;
            // Several fixed spaces are used to move text to the right.
            foreach (var part in Gap().Split(Text.ToString()))
            {
                var text = string.Join(' ', part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                if (text.Length > 0) line.Add((text, left));
                left += text.Length * Letter + 30;
            }
            Text.Clear();
            if (line.Count > 0) Lines.Add(line);
        }
    }

    private sealed class Table
    {
        public List<List<Flow>> Rows { get; } = [];
    }

    public static PageText Read(string html)
    {
        var open = new Stack<object>();
        var page = new Flow();
        open.Push(page);
        foreach (Match token in Token().Matches(html))
        {
            if (!token.Groups[2].Success)
            {
                if (open.Peek() is Flow flow) flow.Text.Append(WebUtility.HtmlDecode(Blanks().Replace(token.Value, " ")));
                continue;
            }
            var (isEnd, tag) = (token.Groups[1].Length > 0, token.Groups[2].Value.ToLowerInvariant());
            switch (tag)
            {
                case "table" when !isEnd:
                    if (open.Peek() is Flow around) around.EndLine();
                    // Deeper pages don't exist in practice, and must not cost time.
                    if (open.Count < 60) open.Push(new Table());
                    break;
                case "table":
                    if (open.Any(o => o is Table)) { CloseCell(open); Close(open); }
                    break;
                case "tr":
                    CloseCell(open);
                    if (!isEnd && open.Peek() is Table table) table.Rows.Add([]);
                    break;
                case "td" or "th":
                    CloseCell(open);
                    if (!isEnd && open.Peek() is Table own)
                    {
                        if (own.Rows.Count == 0) own.Rows.Add([]);
                        var cell = new Flow { Columns = Span(ColumnSpan().Match(token.Value)), Rows = Span(RowSpan().Match(token.Value)) };
                        own.Rows[^1].Add(cell);
                        open.Push(cell);
                    }
                    break;
                case "br" or "p" or "div" or "li" or "ul" or "ol" or "hr" or "center" or "section" or "header" or "footer" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                    if (open.Peek() is Flow text) text.EndLine();
                    break;
            }
        }
        while (open.Count > 1) { CloseCell(open); if (open.Peek() is Table) Close(open); }
        page.EndLine();
        var width = Math.Max(page.Width, 400);
        return new([.. page.Lines.Select((line, i) => line.OrderBy(p => p.Left).Select(p => new Piece(p.Text.Normalize(NormalizationForm.FormC), p.Left, p.Left + p.Text.Length * Letter, i * LineHeight, i * LineHeight + 10)).ToList())], width, Math.Max(page.Lines.Count, 1) * LineHeight);
    }

    /// <summary>Ends the cell on top. Many pages leave out the closing tags.</summary>
    private static void CloseCell(Stack<object> open)
    {
        if (open.Count > 1 && open.Peek() is Flow cell) { cell.EndLine(); open.Pop(); }
    }

    /// <summary>Places the cells of a finished table next to and below each other.</summary>
    private static void Close(Stack<object> open)
    {
        if (open.Peek() is not Table table) return;
        open.Pop();
        if (open.Peek() is not Flow parent) return;
        var places = new List<(Flow Cell, int Row, int Column)>();
        var taken = new HashSet<(int, int)>();
        for (var r = 0; r < table.Rows.Count; r++)
        {
            var c = 0;
            foreach (var cell in table.Rows[r])
            {
                while (taken.Contains((r, c))) c++;
                places.Add((cell, r, c));
                for (var i = 1; i < cell.Rows; i++) for (var k = 0; k < cell.Columns; k++) taken.Add((r + i, c + k));
                c += cell.Columns;
            }
        }
        if (places.Count == 0) return;
        var widths = new double[places.Max(p => p.Column + p.Cell.Columns)];
        foreach (var (cell, _, column) in places.Where(p => p.Cell.Columns == 1)) widths[column] = Math.Max(widths[column], cell.Width + 24);
        foreach (var (cell, _, column) in places.Where(p => p.Cell.Columns > 1))
        {
            var missing = cell.Width + 24 - widths.Skip(column).Take(cell.Columns).Sum();
            if (missing > 0) widths[column + cell.Columns - 1] += missing;
        }
        foreach (var row in places.GroupBy(p => p.Row))
        {
            var first = parent.Lines.Count;
            // A tall cell over several rows doesn't push the rows apart.
            var height = row.Where(p => p.Cell.Rows == 1).Select(p => p.Cell.Lines.Count).DefaultIfEmpty(1).Max();
            foreach (var (cell, _, column) in row)
                for (var i = 0; i < cell.Lines.Count; i++)
                {
                    while (parent.Lines.Count <= first + i) parent.Lines.Add([]);
                    var left = widths.Take(column).Sum();
                    parent.Lines[first + i].AddRange(cell.Lines[i].Select(p => (p.Text, p.Left + left)));
                }
        }
        parent.Lines.RemoveAll(l => l.Count == 0);
    }

    private static int Span(Match size) => size.Success ? Math.Clamp(int.Parse(size.Groups[1].Value), 1, 50) : 1;

    [GeneratedRegex(@"<(/?)([A-Za-z][A-Za-z0-9]*)[^>]*>|[^<]+")] private static partial Regex Token();
    [GeneratedRegex(@"colspan\s*=\s*[""']?(\d{1,2})", RegexOptions.IgnoreCase)] private static partial Regex ColumnSpan();
    [GeneratedRegex(@"rowspan\s*=\s*[""']?(\d{1,2})", RegexOptions.IgnoreCase)] private static partial Regex RowSpan();
    [GeneratedRegex(@"[ \t\r\n]+")] private static partial Regex Blanks();
    [GeneratedRegex(@"\t|\u00A0(?: ?\u00A0){2,}")] private static partial Regex Gap();
}

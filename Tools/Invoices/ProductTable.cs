using System.Globalization;
using System.Text.RegularExpressions;

namespace MetaApp.Tools.Invoices;

/// <summary>
/// Finds the list of goods and services on a printed invoice, in Vietnamese or English. The titles of the columns say
/// what is in them, the drawn lines where they are. Amounts are checked: quantity × price, and the sum against the page.
/// </summary>
public static partial class ProductTable
{
    // The names the XML of an invoice uses, so items from XML and PDF are the same.
    public const string No = "HHDVu > STT", Code = "HHDVu > MHHDVu", Name = "HHDVu > THHDVu", Unit = "HHDVu > DVTinh", Quantity = "HHDVu > SLuong", Price = "HHDVu > DGia",
        DiscountRate = "HHDVu > TLCKhau", Discount = "HHDVu > STCKhau", Net = "HHDVu > ThTien", TaxRate = "HHDVu > TSuat", Tax = "HHDVu > TThue", Gross = "HHDVu > TgTien", Remark = "HHDVu > GChu";
    /// <summary>Lines between the products, such as the number of the order.</summary>
    public const string Notes = "HHDVu > Notes";

    private static readonly HashSet<string> Numeric = [Quantity, Price, Discount, Net, Tax, Gross];

    private sealed record Column(string Kind, double Left, double Right);
    /// <param name="Bottom">Where the lines of the table end, if it has any.</param>
    private sealed record Table(List<Column> Columns, double Top, double Bottom, bool HasRules);
    private sealed class Row
    {
        public required double At;
        public Dictionary<string, List<Piece>> Cells { get; } = [];
        public bool IsNote;
        public bool IsFirst, IsLast;
        public void Add(string kind, Piece piece) => (Cells.TryGetValue(kind, out var cell) ? cell : Cells[kind] = []).Add(piece);
        public string Text(string kind) => Cells.TryGetValue(kind, out var cell) ? Join(cell) : "";
    }

    /// <summary>The products of the first invoice in the file. Doubt says what a person should check.</summary>
    public static (List<Item> Items, string Currency, string Doubt) Read(IEnumerable<PageText> pages, string currency)
    {
        var rows = new List<Row>();
        var below = new List<Piece>();
        Table? table = null;
        var own = "";
        foreach (var page in pages)
        {
            var found = FindTable(page);
            // Recognizing more pages takes time, and a scan with a table has it on its first page.
            if (found is null && table is null && page.IsRecognized) break;
            // A page without titles can continue the table, but then it needs the same lines.
            if (found is null && (table is not { HasRules: true } || !Continues(page, table))) { if (table is not null) below.AddRange(page.Words); continue; }
            table = found ?? table! with { Top = 0, Bottom = BottomOf(page, table!.Columns, 0) };
            var (more, end) = ReadRows(page, table);
            if (more.Count > 0)
            {
                // Some invoices are paid in one currency and list their products in another one.
                if (own.Length == 0 && table.Columns.FirstOrDefault(c => CurrencyTitle().IsMatch(Piece.Fold(c.Kind))) is { } column)
                    own = more.Select(r => ForeignInvoice.CurrencyCode().Match(r.Text(column.Kind)).Value).FirstOrDefault(v => v.Length > 0) ?? "";
                (more[0].IsFirst, more[^1].IsLast) = (true, true);
                rows.AddRange(more);
            }
            below.AddRange(page.Words.Where(w => w.Middle >= end));
            if (end < page.Height && rows.Count > 0 && HasTotal(page, end)) break;
        }
        if (table is null) return ([], "", "");
        ConnectPages(rows);
        var (items, doubt) = ToItems(rows, below, own.Length > 0 ? own : currency);
        return (items, own, doubt);
    }

    // ---- Titles

    private static string? KindOf(string title)
    {
        var text = Blanks().Replace(Piece.Fold(title), " ").Trim(' ', '.', ':');
        if (text.Length is 0 or > 90) return null;
        // Vietnamese first: some programs translate the titles wrongly.
        foreach (var (kind, pattern) in Titles) if (pattern.IsMatch(text)) return kind;
        return null;
    }

    private static readonly (string, Regex)[] Titles =
    [
        (No, NoTitle()), (DiscountRate, DiscountRateTitle()), (Discount, DiscountTitle()), (Code, CodeTitle()), (Name, NameTitle()), (Quantity, QuantityTitle()), (Price, PriceTitle()), (Unit, UnitTitle()),
        (TaxRate, TaxRateTitle()), (Gross, GrossTitle()), (Net, NetTitle()), (Tax, TaxTitle()), (Remark, RemarkTitle()),
        (Name, NameEnglish()), (Quantity, QuantityEnglish()), (Price, PriceEnglish()), (Unit, UnitEnglish()), (Gross, GrossEnglish()), (Net, NetEnglish()), (Tax, TaxEnglish()),
    ];

    private static Table? FindTable(PageText page)
    {
        // The line of the page with the most titles, together with the ones around it.
        var lines = page.Lines;
        (int Count, int At) best = default;
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Count < 3 && !lines[i].Any(p => NameTitle().IsMatch(p.Plain))) continue;
            var kinds = lines[i].SelectMany(p => KindsIn(p.Text)).Distinct().ToList();
            // The summary by tax rate below the products has titles too, but no names, units or quantities.
            if (kinds.Count < 3 || !kinds.Any(k => k is Name or Quantity or No or Code)) continue;
            if (kinds.Count > best.Count) best = (kinds.Count, i);
        }
        if (best.Count == 0) return null;
        var line = lines[best.At];
        double middle = line.Average(p => p.Middle), size = line.Average(p => p.Height);

        var upright = page.Rules.Where(r => !r.IsFlat && r.From < middle && r.To > middle && r.To - r.From > size * 1.3).OrderBy(r => r.At).ToList(); // Shorter ones are parts of letters.
        // The frame around the whole page begins far above, and can run through a table that is wider than it.
        if (upright.Where(r => r.From > middle - size * 8).ToList() is { Count: >= 3 } own) upright = own;
        var edges = new List<double>();
        foreach (var x in upright.Select(r => r.At)) if (edges.Count == 0 || x - edges[^1] > 4) edges.Add(x);
        // Some tables have lines between their columns, but none around them.
        if (edges.Count > 0 && line[0].Left < edges[0]) edges.Insert(0, line[0].Left - size);
        if (edges.Count > 0 && line[^1].Right > edges[^1]) edges.Add(Math.Max(line[^1].Right + size * 3, Math.Min(page.Width, line[^1].Right + size * 6)));
        List<(double Left, double Right)> spans = [.. edges.Zip(edges.Skip(1)).Where(s => line.Concat(page.Words.Where(w => Math.Abs(w.Middle - middle) < size * 2.5)).Any(w => Center(w) > s.First && Center(w) < s.Second)).Select(s => (s.First, s.Second))];
        var ruled = spans.Count >= 4;
        if (!ruled) spans = [.. line.Select(p => (p.Left, p.Right))];
        double left = spans[0].Left, right = spans[^1].Right;

        // The titles take one to six lines, up to the drawn line below them or the first line that isn't a title.
        var (top, bottom) = (middle - size, middle + size * 0.8);
        if (ruled)
        {
            var flat = Separators(page, left, right).ToList();
            top = flat.Where(y => y < middle).DefaultIfEmpty(middle - size * 3.5).Max();
            bottom = flat.Where(y => y > middle).DefaultIfEmpty(double.MaxValue).Min();
            if (middle - top > size * 5) top = middle - size * 3.5;
        }
        if (!ruled || bottom - middle > size * 6)
        {
            bottom = middle + size * 0.8;
            foreach (var next in lines.Skip(best.At + 1).Take(5))
            {
                if (next[0].Middle - bottom > size * 1.4 || next.Any(p => HasAmount().IsMatch(p.Text)) || !next.All(p => IsTitleText(p))) break;
                bottom = next.Max(p => p.Middle) + size * 0.4;
            }
        }

        var columns = new List<Column>();
        foreach (var (from, to) in spans)
        {
            var title = Join([.. page.Words.Where(w => w.Middle > top && w.Middle < bottom && Center(w) > from && Center(w) < to)]);
            var kind = KindOf(title);
            if (kind == Net && columns.Any(c => c.Kind == Net)) kind = Gross;
            if (kind is null || columns.Any(c => c.Kind == kind)) kind = title.Length == 0 ? "" : $"TTKhac > {(title.Length > 60 ? title[..60] : title)}";
            columns.Add(new(kind, from, to));
        }
        return columns.Count(c => c.Kind.StartsWith("HHDVu")) < 3 || !columns.Any(c => c.Kind is Net or Gross or Price) ? null
            : new(columns, bottom, ruled ? BottomOf(page, columns, bottom) : page.Height, ruled);

        // "Unit Quantity" can be one piece when the columns are close together.
        static IEnumerable<string> KindsIn(string text)
        {
            if (KindOf(text) is { } kind) yield return kind;
            var plain = Piece.Fold(text);
            if (UnitTitle().IsMatch(plain) && QuantityTitle().IsMatch(plain)) { yield return Unit; yield return Quantity; }
        }
        static bool IsTitleText(Piece p) => p.Text.StartsWith('(') || KindOf(p.Text) is not null || TitleWords().IsMatch(p.Plain);
    }

    /// <summary>Heights of lines that go across the table without crossing text.</summary>
    private static IEnumerable<double> Separators(PageText page, double left, double right)
    {
        var flat = page.Rules.Where(r => r.IsFlat && r.To > left && r.From < right).OrderBy(r => r.At).ToList();
        for (var i = 0; i < flat.Count;)
        {
            // Often every cell draws its own part.
            var same = flat.Skip(i).TakeWhile(r => r.At - flat[i].At < 1.6).ToList();
            i += same.Count;
            double covered = 0, end = left;
            foreach (var rule in same.OrderBy(r => r.From))
            {
                var (from, to) = (Math.Max(rule.From, end), Math.Min(rule.To, right));
                if (to <= from) continue;
                covered += to - from;
                end = to;
            }
            if (covered > 0.8 * (right - left)) yield return same.Average(r => r.At);
        }
    }

    private static double BottomOf(PageText page, List<Column> columns, double top)
    {
        // The lines between the columns can be drawn in many short parts.
        var bottom = top;
        var inner = columns.Skip(1).Select(c => c.Left).ToList();
        foreach (var rule in page.Rules.Where(r => !r.IsFlat && inner.Any(x => Math.Abs(x - r.At) < 3)).OrderBy(r => r.From))
            if (rule.From <= bottom + 6 && rule.To > bottom && inner.Count(x => page.Rules.Any(r => !r.IsFlat && Math.Abs(x - r.At) < 3 && r.From <= rule.From + 6 && r.To > rule.From + 2)) > inner.Count / 2) bottom = rule.To;
            else if (top == 0 && bottom == 0) bottom = rule.To;
        return bottom - top < 5 ? page.Height : bottom + 2;
    }

    private static bool Continues(PageText page, Table table) =>
        table.Columns.Skip(1).All(c => page.Rules.Any(r => !r.IsFlat && Math.Abs(r.At - c.Left) < 3));

    // ---- Rows

    private static bool HasTotal(PageText page, double from) => page.Lines.Any(l => l[0].Middle >= from - 1 && (l.Any(IsTotal) || page.IsRecognized && l.Any(p => ScannedTotal().IsMatch(p.Plain))));

    /// <summary>Without accents, rent (thuê) looks like tax (thuế).</summary>
    private static bool IsTotal(Piece piece) => TotalLine().Match(piece.Plain) is { Success: true } match && !piece.Text.AsSpan(match.Index, match.Length).Contains("thuê", StringComparison.OrdinalIgnoreCase);

    private static (List<Row> Rows, double End) ReadRows(PageText page, Table table)
    {
        var end = Math.Min(table.Bottom, page.Height);
        foreach (var line in page.Lines)
        {
            if (line[0].Middle <= table.Top || line[0].Middle >= end) continue;
            if ((line.Any(IsTotal) || page.IsRecognized && line.Any(p => ScannedTotal().IsMatch(p.Plain))) && !IsNumbered(line)) { end = line.Min(p => p.Top) - 0.5; break; }
        }
        var words = new List<(string Kind, Piece Piece)>();
        var body = (table.HasRules ? page.Words : page.Lines.SelectMany(l => l)).Where(w => w.Middle > table.Top && w.Middle < end && w.Text.Trim('.', '_').Length > 0).ToList();
        foreach (var word in body)
        {
            var column = table.HasRules ? table.Columns.FirstOrDefault(c => Center(word) >= c.Left && Center(word) < c.Right)
                : table.Columns.OrderByDescending(c => Math.Min(c.Right, word.Right) - Math.Max(c.Left, word.Left)).First();
            if (column is not null) words.Add((column.Kind, page.IsRecognized ? Repair(column.Kind, word) : word));
        }
        if (words.Count == 0) return ([], end);

        double left = table.Columns[0].Left, right = table.Columns[^1].Right;
        // A line through the middle of a text isn't between two rows.
        List<double> cuts = table.HasRules ? [.. Separators(page, left, right).Where(y => y > table.Top + 1 && y < end - 1 && !words.Any(w => w.Piece.Top + w.Piece.Height * 0.3 < y && w.Piece.Bottom - w.Piece.Height * 0.3 > y))] : [];
        var rows = new List<Row>();
        foreach (var band in words.GroupBy(w => cuts.Count(y => y < w.Piece.Middle)).OrderBy(g => g.Key)) rows.AddRange(ReadBand([.. band], band.Key < cuts.Count));
        return (rows, end);

        // A product can be called "Total station": it has a number in front and amounts behind.
        static bool IsNumbered(IReadOnlyList<Piece> line) => line.Count > 3 && RowNumber().IsMatch(line[0].Text);
    }

    /// <summary>The text between two drawn lines: one product, or all of them when nothing is drawn between products.</summary>
    private static List<Row> ReadBand(List<(string Kind, Piece Piece)> words, bool isClosed)
    {
        var size = words.Average(w => w.Piece.Height);
        var lines = Lines([.. words.Select(w => w.Piece)]);
        // "1 2 3 4 5 6=4x5" or "A B C 1 2 3" below the titles.
        foreach (var line in lines.Where(l => IsNumbering(Join(l))).ToList()) words.RemoveAll(w => line.Contains(w.Piece));

        // The amounts say how many products there are.
        List<double> anchors = [];
        foreach (var kind in new[] { Net, Gross, Price, Quantity })
        {
            var cells = Lines([.. words.Where(w => w.Kind == kind).Select(w => w.Piece)]).Where(l => Amounts.Of(Join(l)).Count > 0).Select(l => l.Average(p => p.Middle)).ToList();
            foreach (var y in cells) if (!anchors.Any(a => Math.Abs(a - y) < size * 0.8)) anchors.Add(y);
            if (anchors.Count > 0) break;
        }
        anchors.Sort();
        if (anchors.Count == 0)
        {
            if (words.Count == 0) return [];
            var note = new Row { At = words.Average(w => w.Piece.Middle), IsNote = true };
            foreach (var (kind, piece) in words) note.Add(kind, piece);
            return [note];
        }
        var rows = anchors.Select(y => new Row { At = y }).ToList();
        // Without a column of names, the other texts are the name.
        var named = words.Any(w => w.Kind == Name) ? [Name] : words.Select(w => w.Kind).Where(k => k.StartsWith("TTKhac")).ToHashSet();
        var names = Lines([.. words.Where(w => named.Contains(w.Kind)).Select(w => w.Piece)]);
        var heights = names.Select(l => l.Average(p => p.Middle)).ToArray();
        var owners = isClosed && anchors.Count == 1 && heights.Length > 0 && Math.Abs((heights[0] + heights[^1]) / 2 - anchors[0]) < size * 0.6 ? new int[heights.Length] : Share(heights, anchors);
        var kinds = words.GroupBy(w => w.Piece).ToDictionary(g => g.Key, g => g.First().Kind);
        for (var i = 0; i < names.Count; i++)
        {
            if (owners[i] < 0)
            {
                var y = names[i].Average(p => p.Middle);
                var note = rows.FirstOrDefault(r => r.IsNote && Math.Abs(r.At - y) < size * 2.2);
                if (note is null) rows.Add(note = new Row { At = y, IsNote = true });
                foreach (var piece in names[i]) note.Add(kinds[piece], piece);
            }
            else foreach (var piece in names[i]) rows[owners[i]].Add(kinds[piece], piece);
        }
        foreach (var (kind, piece) in words.Where(w => !named.Contains(w.Kind)))
            rows.Where(r => !r.IsNote).MinBy(r => Math.Abs(r.At - piece.Middle))!.Add(kind, piece);
        return [.. rows.OrderBy(r => r.At)];
    }

    /// <summary>
    /// Which product each line of a name belongs to; -1 for a line of its own. Programs put the amounts at the middle,
    /// the top or the bottom of a long name. The way that fits all products best is the one this program uses.
    /// </summary>
    private static int[] Share(double[] lines, List<double> anchors)
    {
        var best = Enumerable.Repeat(anchors.Count == 1 ? 0 : -1, lines.Length).ToArray();
        if (lines.Length == 0) return best;
        var pitch = lines.Zip(lines.Skip(1), (a, b) => b - a).Where(d => d > 2).DefaultIfEmpty(12).Min();
        var least = double.MaxValue;
        foreach (var way in new[] { 0, 1, 2 })
        {
            // costs[a, i]: the first a products own lines out of the first i.
            var costs = new double[anchors.Count + 1, lines.Length + 1];
            var from = new int[anchors.Count + 1, lines.Length + 1];
            for (var a = 0; a <= anchors.Count; a++)
                for (var i = 0; i <= lines.Length; i++)
                {
                    if (a == 0 && i == 0) continue;
                    var (cost, start) = (double.MaxValue, -1);
                    if (i > 0 && costs[a, i - 1] + pitch * 0.3 is var alone && alone < cost) (cost, start) = (alone, -1);
                    if (a > 0)
                        for (var s = Math.Max(0, i - 40); s <= i; s++)
                        {
                            var y = anchors[a - 1];
                            var own = s == i ? pitch * 3 : Math.Abs(way switch { 0 => (lines[s] + lines[i - 1]) / 2, 1 => lines[s], _ => lines[i - 1] } - y);
                            if (costs[a - 1, s] + own >= cost) continue; // A gap only makes it worse.
                            own += i > s + 1 && Gap(s, i) is var gap && gap > pitch * 1.6 ? gap : 0;
                            if (costs[a - 1, s] + own < cost) (cost, start) = (costs[a - 1, s] + own, s);
                        }
                    (costs[a, i], from[a, i]) = (cost, start);
                }
            if (costs[anchors.Count, lines.Length] >= least - 0.5) continue;
            least = costs[anchors.Count, lines.Length];
            for (int a = anchors.Count, i = lines.Length; a > 0 || i > 0;)
            {
                if (from[a, i] < 0) best[--i] = -1;
                else
                {
                    for (var s = from[a, i]; s < i; s++) best[s] = a - 1;
                    i = from[a, i];
                    a--;
                }
            }
        }
        return best;

        double Gap(int start, int end)
        {
            double most = 0;
            for (var k = start + 1; k < end; k++) most = Math.Max(most, lines[k] - lines[k - 1]);
            return most;
        }
    }

    /// <summary>A long name can go on at the top of the next page.</summary>
    private static void ConnectPages(List<Row> rows)
    {
        for (var i = 1; i < rows.Count; i++)
        {
            if (!rows[i].IsFirst || !rows[i - 1].IsLast || rows[i].IsNote == rows[i - 1].IsNote) continue;
            var (note, item) = rows[i].IsNote ? (rows[i], rows[i - 1]) : (rows[i - 1], rows[i]);
            // Only when the program numbers its products and this part has no number, and the text is clearly cut.
            var (first, second) = (rows[i - 1].Text(Name), rows[i].Text(Name));
            if (note.Text(No).Length > 0 && item.Text(No).Length > 0 || second.Length == 0 || first.Length > 0 && !char.IsLower(second[0]) && !first.EndsWith(',') && !first.EndsWith('-') && !first.EndsWith(';')) continue;
            foreach (var (kind, cell) in note.Cells)
            {
                var joined = item.Cells.TryGetValue(kind, out var own) ? own : item.Cells[kind] = [];
                // Join sorts by place, so the parts are joined as text.
                var text = rows[i].IsNote ? $"{Join(joined)} {Join(cell)}" : $"{Join(cell)} {Join(joined)}";
                item.Cells[kind] = [new(text.Trim(), 0, 0, 0, 0)];
            }
            item.IsLast = rows[i].IsLast;
            rows.Remove(note);
            i--;
        }
    }

    // ---- Items

    private static (List<Item>, string) ToItems(List<Row> rows, List<Piece> below, string currency)
    {
        var products = rows.Where(r => !r.IsNote).ToList();
        var unsure = 0;
        var items = new List<Item>();
        var waiting = new List<string>();
        foreach (var row in rows)
        {
            if (row.IsNote)
            {
                var text = Join([.. row.Cells.Where(c => c.Key != No).SelectMany(c => c.Value)]);
                if (text.Count(char.IsLetterOrDigit) < 6) continue;
                if (items.Count > 0) Append(items[^1], text);
                else waiting.Add(text);
                continue;
            }
            var fields = new Dictionary<string, string>();
            foreach (var kind in row.Cells.Keys)
                if (kind.Length > 0 && !Numeric.Contains(kind) && row.Text(kind) is { Length: > 0 } text) fields[kind] = text;
            var (quantity, price, amount, fits) = Amounts.Fit(row.Text(Quantity), row.Text(Price), row.Text(Net), row.Text(Gross), currency);
            var tax = Amounts.Of(row.Text(Tax), currency).Cast<decimal?>().FirstOrDefault();
            var gross = Amounts.Of(row.Text(Gross), currency).Cast<decimal?>().FirstOrDefault();
            // Three zeros can get lost in a scan. Amount, tax and total show where.
            if (amount is { } a && tax is { } t && gross is { } g && Math.Abs(a + t - g) > 2)
                foreach (var way in Enumerable.Range(1, 7))
                {
                    var (x, y, z) = (a * ((way & 1) > 0 ? 1000 : 1), t * ((way & 2) > 0 ? 1000 : 1), g * ((way & 4) > 0 ? 1000 : 1));
                    if (Math.Abs(x + y - z) > 2) continue;
                    (amount, tax, gross) = (x, y, z);
                    break;
                }
            if (!fits && row.Text(Discount).Length == 0 && row.Text(DiscountRate).Length == 0) unsure++;
            Set(fields, Quantity, quantity);
            Set(fields, Price, price);
            Set(fields, Discount, Amounts.Of(row.Text(Discount), currency).Cast<decimal?>().FirstOrDefault());
            Set(fields, Net, row.Text(Net).Length > 0 ? amount : null);
            Set(fields, Tax, tax);
            Set(fields, Gross, gross);
            // "4,5 KG": the unit is part of the quantity.
            if (QuantityUnit().Match(row.Text(Quantity)) is { Success: true } unit) fields["TTKhac > Đơn vị số lượng"] = unit.Groups[1].Value;
            if (!fields.TryGetValue(Name, out var name))
                name = string.Join(" · ", fields.Where(f => f.Key.StartsWith("TTKhac") && f.Value.Any(char.IsLetter)).Select(f => f.Value));
            fields[Name] = name;
            // English invoices call the code of a product "Item".
            if (fields.TryGetValue(No, out var number) && number.Count(char.IsLetterOrDigit) > 4 && fields.TryAdd(Code, number)) fields.Remove(No);
            var item = new Item(name, amount, fields.GetValueOrDefault(TaxRate, ""), Discounted().IsMatch(Piece.Fold(name)), false, fields);
            foreach (var text in waiting) Append(item, text);
            waiting.Clear();
            items.Add(item);
        }
        if (items.Count == 0) return ([], "");

        // The sum of all products is printed below them. If it is there, no product is missing and all amounts are right.
        var printed = Lines(below).SelectMany(l => l).Select(p => p.Text).SelectMany(t => Amounts.Of(t, currency)).ToHashSet();
        var sums = new[] { items.Sum(i => i.Net ?? 0), items.Sum(i => i.IsDiscount && i.Net > 0 ? -i.Net.Value : i.Net ?? 0) };
        var agrees = sums[0] != 0 && sums.Any(sum => printed.Any(p => Math.Abs(p - sum) <= Math.Max(1, items.Count * 0.5m) * (currency == "VND" ? 1 : 0.01m)));
        var doubt = !agrees ? "The products don't add up to the printed total" : unsure > 0 ? "Quantity × price isn't the amount" : "";
        return (items, doubt);

        static void Append(Item item, string text)
        {
            var fields = (Dictionary<string, string>)item.Fields;
            fields[Notes] = fields.TryGetValue(Notes, out var old) ? $"{old} {text}" : text;
        }
        static void Set(Dictionary<string, string> fields, string kind, decimal? value)
        {
            if (value is { } number) fields[kind] = number.ToString("0.############", CultureInfo.InvariantCulture);
        }
    }

    // ---- Text

    private static double Center(Piece piece) => (piece.Left + piece.Right) / 2;

    private static List<List<Piece>> Lines(List<Piece> words)
    {
        var lines = new List<List<Piece>>();
        foreach (var word in words.OrderBy(w => w.Middle))
            if (lines.LastOrDefault() is { } line && word.Middle - line[0].Middle < 0.4 * Math.Min(word.Height, line[0].Height)) line.Add(word);
            else lines.Add([word]);
        foreach (var line in lines) line.Sort((a, b) => a.Left.CompareTo(b.Left));
        return lines;
    }

    private static string Join(List<Piece> words)
    {
        var text = new System.Text.StringBuilder();
        foreach (var line in Lines(words))
        {
            Piece? last = null;
            foreach (var word in line)
            {
                if (text.Length > 0 && (last is null || word.Left - last.Right > 0.08 * word.Height)) text.Append(' ');
                text.Append(word.Text);
                last = word;
            }
        }
        return text.ToString().Trim();
    }

    /// <summary>Text recognition reads 1.000 as "1 ooo", and invents accents.</summary>
    private static Piece Repair(string kind, Piece word) => new(string.Concat(word.Text.Select(c => Numeric.Contains(kind) ? c switch { 'o' or 'O' => '0', 'l' or 'I' or '|' => '1', _ => c }
        : Piece.Fold(c.ToString()) is var plain && char.IsUpper(c) ? plain.ToUpperInvariant()[0] : plain[0])), word.Left, word.Right, word.Top, word.Bottom);

    private static bool IsNumbering(string line)
    {
        if (!NumberingLine().IsMatch(line)) return false;
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim('(', ')')).ToList();
        return parts.Count >= 4 && (parts[0], parts[1]) is ("1", "2") or ("A", "B") or ("a", "b");
    }

    private const RegexOptions Any = RegexOptions.CultureInvariant;
    [GeneratedRegex(@"\s+")] private static partial Regex Blanks();
    [GeneratedRegex(@"^\W*(s ?t ?t|so tt|so thu tu|tt|no|item no|line no|line|item|pos|#)\W*(\(?no\W*)?$", Any)] private static partial Regex NoTitle();
    [GeneratedRegex(@"(%|ty le|ti le|rate).*(chiet khau|\bck\b|discount)|(chiet khau|\bck\b|discount).*(%|rate)", Any)] private static partial Regex DiscountRateTitle();
    [GeneratedRegex(@"chiet khau|giam gia|\bck\b|discount", Any)] private static partial Regex DiscountTitle();
    [GeneratedRegex(@"\bma (hang|vat tu|vt|sp|san pham|so|hh|hhdv)|\b(item|product|prod\.?|goods|material|part) ?(code|no|number)\b|^code\b|\bsku\b", Any)] private static partial Regex CodeTitle();
    [GeneratedRegex(@"ten (hang|dich vu|san pham|hh|vat tu|sp)|chi tiet hang|dien giai|noi dung|hang hoa,? ?dich vu", Any)] private static partial Regex NameTitle();
    [GeneratedRegex(@"so luong|^sl\b|trong luong|khoi luong", Any)] private static partial Regex QuantityTitle();
    [GeneratedRegex(@"don gia|cuoc dich vu|gia ban", Any)] private static partial Regex PriceTitle();
    [GeneratedRegex(@"don vi|\bdvt\b", Any)] private static partial Regex UnitTitle();
    [GeneratedRegex(@"thue suat|%|(vat|tax) ?rate|^ts\b", Any)] private static partial Regex TaxRateTitle();
    [GeneratedRegex(@"sau thue|(?<!chua )(?<!chua bao )(da )?(co|gom) thue|tong tien thanh toan|gia tri thanh toan|tong tien\b", Any)] private static partial Regex GrossTitle();
    [GeneratedRegex(@"thanh tien|truoc thue|chua (co )?thue|^so tien", Any)] private static partial Regex NetTitle();
    [GeneratedRegex(@"tien thue|thue gtgt", Any)] private static partial Regex TaxTitle();
    [GeneratedRegex(@"> *(currency|loai tien|dong tien|tien te)", Any)] private static partial Regex CurrencyTitle();
    [GeneratedRegex(@"ghi chu|remark|^notes?$", Any)] private static partial Regex RemarkTitle();
    [GeneratedRegex(@"description|\bgoods\b|\bservices?\b|\bproducts?\b|particulars|^name\b", Any)] private static partial Regex NameEnglish();
    [GeneratedRegex(@"\bquantity\b|\bqty\b|\bq'?ty\b|\bweight\b|\bhours\b", Any)] private static partial Regex QuantityEnglish();
    [GeneratedRegex(@"price|unit cost|\bcharge\b|^rate\b", Any)] private static partial Regex PriceEnglish();
    [GeneratedRegex(@"\bunits?\b|\buom\b", Any)] private static partial Regex UnitEnglish();
    [GeneratedRegex(@"(incl|with|after).*(vat|tax)|gross", Any)] private static partial Regex GrossEnglish();
    [GeneratedRegex(@"^(?!.*(vat|tax) amount).*(\bamount\b|\btotal\b|n\.amt|net)", Any)] private static partial Regex NetEnglish();
    [GeneratedRegex(@"\bvat\b|\btax\b", Any)] private static partial Regex TaxEnglish();
    [GeneratedRegex(@"^(\W*(don|vi|tinh|so|luong|thue|suat|gtgt|tien|vat|rate|amount|excluding|unit|price|quantity|description|no|name|chua|co|truoc|sau|incl\w*|excl\w*|hang|of|goods|services|and)\b\W*)+$", Any)] private static partial Regex TitleWords();
    [GeneratedRegex(@"\d{1,3}([.,]\d{3})+|\d+[.,]\d+")] private static partial Regex HasAmount();
    [GeneratedRegex(@"^\W*(cong (tien|\(|:)|cong$|t\w{1,2}ng (cong|tien|hop|thanh tien|so tien|gia tri)|thanh tien (truoc|chua)|so tien (viet )?bang chu|bang chu|thue suat|tien thue|sub ?-?total|total\b|grand total|net amount|n\.? ?amt|amount in words|sum of|vat (rate|amount)|execution date|ty gia|ti gia|exchange rate|balance due|amount due|nguoi mua hang|gia tri theo|thue$|tien hang hoa|khong (chiu|ke khai) thue)", Any)] private static partial Regex TotalLine();
    [GeneratedRegex(@"\(?tota\w{1,2} (amount|vat)|^t\S{1,3}ng c\S{1,2}ng\b", Any)] private static partial Regex ScannedTotal();
    [GeneratedRegex(@"^\d{1,4}\.?$")] private static partial Regex RowNumber();
    [GeneratedRegex(@"^[\s\d()=+xX*.×ABCabc\[\]-]+$")] private static partial Regex NumberingLine();
    [GeneratedRegex(@"^[\d.,]+\s*([A-Za-z]\w{0,9})$")] private static partial Regex QuantityUnit();
    [GeneratedRegex(@"^\W*(chiet khau|giam gia|khuyen mai|discount|rebate)", Any)] private static partial Regex Discounted();
}

/// <summary>Reads printed amounts. "1.710" can be 1710 or 1.71, so several values are possible until others decide.</summary>
public static partial class Amounts
{
    /// <summary>The possible values, the most likely one first.</summary>
    public static IReadOnlyList<decimal> Of(string text, string currency = "VND")
    {
        text = Blank().Replace(text, "");
        // "32.600.000 VND" and "(1.000)", which is how accountants write minus.
        if (Shape().Match(text) is not { Success: true } match) return [];
        var minus = match.Groups[1].Value.Length > 0 || text.StartsWith('(') && text.EndsWith(')');
        var digits = match.Groups[2].Value;
        int comma = digits.LastIndexOf(','), dot = digits.LastIndexOf('.');
        List<string> ways = [];
        if (comma < 0 && dot < 0) ways.Add(digits);
        else if (comma >= 0 && dot >= 0) ways.Add(comma > dot ? digits.Replace(".", "").Replace(',', '.') : digits.Replace(",", ""));
        else
        {
            var mark = comma >= 0 ? ',' : '.';
            var parts = digits.Split(mark);
            var groups = parts[0].Length is > 0 and <= 3 && parts.Skip(1).All(p => p.Length == 3);
            // Dong have no decimals, so 1290.601 is a scan that lost the first dot.
            if (parts is [{ Length: > 3 }, { Length: 3 }] && currency == "VND") ways.Add(parts[0] + parts[1]);
            else if (parts.Length > 2) { if (groups) ways.Add(digits.Replace(mark.ToString(), "")); }
            else
            {
                if (groups) ways.Add(parts[0] + parts[1]);
                ways.Add($"{parts[0]}.{parts[1]}");
                // A dot is the English sign for decimals.
                if (groups && currency != "VND" && mark == '.') ways.Reverse();
            }
        }
        return [.. ways.Where(w => w.Length < 28).Select(w => decimal.Parse(w, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) * (minus ? -1 : 1)).Distinct()];
    }

    /// <summary>Chooses the values for which quantity × price is the amount.</summary>
    public static (decimal? Quantity, decimal? Price, decimal? Amount, bool Fits) Fit(string quantity, string price, string net, string gross, string currency)
    {
        IReadOnlyList<decimal> q = Of(quantity, currency), p = Of(price, currency), n = Of(net.Length > 0 ? net : gross, currency);
        if (q.Count > 0 && p.Count > 0 && n.Count > 0)
        {
            foreach (var amount in n)
                foreach (var one in p)
                    foreach (var count in q)
                        // Prices are often printed rounded, so the difference may grow with the quantity.
                        if (Math.Abs(count * one - amount) <= Math.Max(currency == "VND" ? 1 : 0.01m, Math.Abs(count) * (currency == "VND" ? 0.5m : 0.005m))) return (count, one, amount, true);
            // For freight, the quantity is a weight and the price is the whole charge.
            return (Usual(q, quantity), p[0], n[0], p[0] == n[0]);
        }
        return (q.Count > 0 ? Usual(q, quantity) : null, p.Cast<decimal?>().FirstOrDefault(), n.Cast<decimal?>().FirstOrDefault(), true);

        // "1,000" pieces is one piece when written with a comma in Vietnam.
        static decimal Usual(IReadOnlyList<decimal> values, string text) => text.Contains(',') ? values[^1] : values[0];
    }

    [GeneratedRegex(@"\s|\u00A0")] private static partial Regex Blank();
    [GeneratedRegex(@"^\(?(-?)((?:\d[\d.,]*\d|\d))\)?[A-Za-zđĐ₫$€%]{0,6}$")] private static partial Regex Shape();
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace MetaApp.Tools.Invoices;

/// <summary>
/// Reads the printed form of an invoice. Every program lays it out differently, so nothing depends on one layout:
/// all possible values get points for their label, place and form, and the best one wins. What is known about one
/// value checks the others: symbol C25... belongs to a date in 2025.
/// </summary>
public static partial class PrintedInvoice
{
    /// <summary>Reads the first page that has an invoice. Doubt says what a person should check; empty when all is clear.</summary>
    public static (Invoice Invoice, string Doubt) Read(IReadOnlyList<PageText> pages)
    {
        (Invoice Invoice, string Doubt)? best = null;
        var numbers = new HashSet<string>();
        foreach (var page in pages)
        {
            var read = new Reader(page).Read();
            if (read.Invoice.Number.Length > 0 && read.Invoice.Date is not null) numbers.Add($"{read.Invoice.Symbol} {read.Invoice.Number}");
            if (best is not { } old) best = read;
            else if (Found(read.Invoice) > Found(old.Invoice)) best = (Fill(read.Invoice, old.Invoice), read.Doubt);
            else if (Found(old.Invoice) < 2) best = (Fill(old.Invoice, read.Invoice), old.Doubt);
        }
        var (invoice, doubt) = best ?? (new Invoice(), "");
        if (numbers.Count > 1) doubt = pages.Any(p => p.IsRecognized) ? $"Could also be {string.Join(" or ", numbers)}" : "Has several invoices, named after the first one";
        return (invoice, doubt);

        static int Found(Invoice i) => (i.Number.Length > 0 ? 1 : 0) + (i.Date is null ? 0 : 1);
        static Invoice Fill(Invoice a, Invoice b) => new()
        {
            Number = a.Number.Length > 0 ? a.Number : b.Number, Date = a.Date ?? b.Date, Symbol = a.Symbol.Length > 0 ? a.Symbol : b.Symbol, Total = a.Total ?? b.Total,
            Seller = a.Seller != Party.None ? a.Seller : b.Seller, Buyer = a.Buyer != Party.None ? a.Buyer : b.Buyer,
        };
    }

    private sealed record Found<T>(T Value, int Points, string Doubt = "");

    private sealed class Reader
    {
        private readonly PageText page;
        private readonly List<Piece> pieces;
        private readonly List<List<Piece>> lines;
        private readonly bool recognized;

        public Reader(PageText page)
        {
            this.page = page;
            recognized = page.IsRecognized;
            lines = [.. page.Lines.Select(l => l.ToList())];
            foreach (var line in lines) SplitAtLabels(line);
            RemoveOtherInvoices();
            pieces = [.. lines.SelectMany(l => l)];
        }

        private string Plain(Piece piece) => recognized ? Repair(piece.Plain) : piece.Plain;

        public (Invoice Invoice, string Doubt) Read()
        {
            var (symbol, place, year) = FindSymbol();
            var number = FindNumber(place);
            var date = FindDate(place, year);
            var (seller, buyer) = FindParties();
            string[] doubts = [number?.Doubt ?? "", date?.Doubt ?? ""];
            return (new Invoice
            {
                Number = Numbers.InvoiceNumber(number?.Value ?? ""), Date = date?.Value, Symbol = symbol, Seller = seller, Buyer = buyer,
                Total = recognized ? null : FindTotal(),
            }, string.Join(". ", doubts.Where(d => d.Length > 0)));
        }

        /// <summary>"Phone: 123 Tax code: 456" without a wide gap becomes two pieces.</summary>
        private void SplitAtLabels(List<Piece> line)
        {
            for (var i = 0; i < line.Count; i++)
            {
                if (InnerLabel().Match(Plain(line[i])) is not { Success: true } match) continue;
                var (piece, at) = (line[i], match.Index);
                var middle = piece.Left + (piece.Right - piece.Left) * at / piece.Text.Length;
                line[i] = new(piece.Text[..at].TrimEnd(), piece.Left, middle - 1, piece.Top, piece.Bottom);
                line.Insert(i + 1, new(piece.Text[at..], middle, piece.Right, piece.Top, piece.Bottom));
            }
        }

        /// <summary>"Replaces invoice C25TAA number 130 of 20 August" has everything an invoice has, but of another one.</summary>
        private void RemoveOtherInvoices()
        {
            for (var i = 0; i < lines.Count; i++)
                for (var k = 0; k < lines[i].Count; k++)
                {
                    var piece = lines[i][k];
                    if (OtherInvoice().Match(Plain(piece)) is not { Success: true } match) continue;
                    var sentence = Plain(piece)[match.Index..];
                    // It can continue in the pieces to the right and in the next lines, up to its date.
                    while (!AnyDate(sentence) && k + 1 < lines[i].Count && !HeaderLabel().IsMatch(Plain(lines[i][k + 1])))
                    {
                        sentence += " " + Plain(lines[i][k + 1]);
                        lines[i].RemoveAt(k + 1);
                    }
                    for (var next = i + 1; next < Math.Min(lines.Count, i + 3) && !AnyDate(sentence); next++)
                    {
                        var more = lines[next].Where(p => p.Left < piece.Right && p.Right > piece.Left && OtherInvoiceRest().IsMatch(Plain(p)) && (IsOpen(sentence) || !HeaderLabel().IsMatch(Plain(p)))).ToList();
                        if (more.Count == 0) break;
                        sentence += " " + string.Join(' ', more.Select(Plain));
                        lines[next].RemoveAll(more.Contains);
                    }
                    lines[i][k] = new(piece.Text[..match.Index], piece.Left, piece.Right, piece.Top, piece.Bottom);
                }
            foreach (var line in lines) line.RemoveAll(p => p.Text.Trim().Length == 0);
            lines.RemoveAll(l => l.Count == 0);
            static bool IsOpen(string text) => text.TrimEnd().EndsWith(',');
            static bool AnyDate(string text) => DateWords().IsMatch(text) || DateDigits().IsMatch(text);
        }

        // ---- Symbol

        private (string Symbol, Piece? Place, int? Year) FindSymbol()
        {
            Found<(string, Piece, int)>? best = null;
            foreach (var piece in pieces)
            {
                var text = recognized ? RepairSymbol().Replace(piece.Text, m => (m.Groups[1].Length > 0 ? "1" : "") + m.Groups[2].Value) : piece.Text;
                if (recognized) text = RepairOldSymbol().Replace(text, "$1/$2");
                foreach (Match match in NewSymbol().Matches(text)) Add(match.Groups[1].Value + match.Groups[2].Value, int.Parse(match.Groups[2].ValueSpan.Slice(1, 2)), 3);
                foreach (Match match in OldSymbol().Matches(text)) Add(match.Value, int.Parse(match.ValueSpan.Slice(3, 2)), 2);
                void Add(string symbol, int year, int points)
                {
                    if (SymbolLabel().IsMatch(Plain(piece)) || Before(piece) is { } label && SymbolLabel().IsMatch(Plain(label))) points += 4;
                    if (piece.Middle < page.Height / 2) points += 2;
                    if (best is null || points > best.Points) best = new((symbol, piece, 2000 + year), points);
                }
            }
            if (best is null)
                return ("", pieces.FirstOrDefault(p => SymbolLabel().IsMatch(Plain(p)) && p.Middle < page.Height / 2), null);
            var (found, place, full) = best.Value;
            // "Form: 1" and "Symbol: C25TAA" are printed apart by some programs. Together they are the symbol.
            if (found.Length == 6 && found[2] != '/')
                foreach (var piece in pieces)
                    if (FormLabel().Match(Plain(piece)) is { Success: true } form)
                    {
                        var digit = form.Groups[1].Success ? form.Groups[1].Value : After(piece) is { } next && OneDigit().Match(next.Text) is { Success: true } one ? one.Groups[1].Value : "";
                        if (digit.Length > 0) { found = digit + found; break; }
                    }
            return (found, place, full);
        }

        // ---- Number

        private Found<string>? FindNumber(Piece? symbol)
        {
            var all = new List<Found<string>>();
            foreach (var piece in pieces)
            {
                var plain = Plain(piece);
                foreach (Match label in NumberLabel().Matches(plain))
                {
                    // "Contract no.", "account no.", "order no." and so on: another word stands directly before.
                    var before = plain[..label.Index].TrimEnd();
                    if (before.Length > 0 && char.IsLetter(before[^1]) && !BeforeNumber().IsMatch(before)) continue;
                    if (label.Groups["weak"].Success && Before(piece) is { } left && label.Index == 0 && left.Right > piece.Left - 2 * piece.Height && OtherNumber().IsMatch(Plain(left))) continue;
                    var points = label.Groups["strong"].Success ? 6 : label.Groups["note"].Value.Contains("no") ? 5 : label.Groups["contract"].Success ? 3 : 4;
                    var rest = Digits(piece.Text[(label.Index + label.Length)..]);
                    var isBare = label.Groups["weak"].Success && !label.Groups["note"].Success && !label.Value.Contains(':');
                    var near = Near(piece, symbol) ? 4 : 0;
                    if (NumberValue().Match(rest) is { Success: true } value)
                    {
                        // "No. 21 Cat Linh street"
                        var follows = rest[value.Length..].TrimStart() is [var next, ..] && (char.IsLetter(next) || next == ',') && !AfterNumber().IsMatch(Piece.Fold(rest[value.Length..]));
                        if (isBare && (follows || value.Groups[1].Length < 6 && near == 0)) continue;
                        if (follows) points -= 5;
                        Add(value.Groups[1].Value, points + near, piece);
                    }
                    else if (rest.Trim(' ', ':', '.', ';').Length == 0)
                    {
                        foreach (var (other, distance) in Values(piece))
                            if (NumberAlone().Match(Digits(other.Text)) is { Success: true } alone) { Add(alone.Groups[1].Value, points + near - distance, other); break; }
                    }
                }
                // "1C25TAA 123", below a line with both labels.
                if (piece == symbol && AfterSymbol().Match(piece.Text) is { Success: true } joined) Add(joined.Groups[1].Value, 6, piece);
                // Without a readable label, eight digits next to the symbol are still the number.
                if (symbol is not null && LongNumber().Match(Digits(piece.Text)) is { Success: true } bare && Near(piece, symbol) && piece.Middle > symbol.Middle - symbol.Height) Add(bare.Groups[1].Value, 3, piece);
            }
            if (all.Count == 0) return null;
            var ranked = all.GroupBy(c => c.Value.TrimStart('0')).Select(g => g.MaxBy(c => c.Points)!).OrderByDescending(c => c.Points).ToList();
            if (ranked[0].Points < 3) return null;
            var unclear = ranked.Count > 1 && ranked[0].Points - ranked[1].Points < 2;
            return ranked[0] with { Doubt = unclear ? $"Number could also be {Numbers.InvoiceNumber(ranked[1].Value)}" : ranked[0].Points < 5 ? "Number isn't certain" : "" };

            void Add(string value, int points, Piece place)
            {
                value = value.Replace(" ", "");
                if (value.Length > 8) return;
                if (value.Length >= 7) points += 2; else if (value.Length < 3) points--;
                if (value[0] == '0' && value.Length > 4) points += 1;
                points += place.Middle < page.Height * 0.45 ? 2 : -1;
                all.Add(new(value, points));
            }
        }

        private static bool Near(Piece piece, Piece? symbol) => symbol is not null && Math.Abs(piece.Middle - symbol.Middle) < 6 * Math.Max(symbol.Height, piece.Height) && (piece.Left < symbol.Right + 12 * symbol.Height && piece.Right > symbol.Left - 12 * symbol.Height);

        // ---- Date

        private Found<DateTime>? FindDate(Piece? symbol, int? year)
        {
            var title = pieces.FirstOrDefault(p => Title().IsMatch(Plain(p)));
            var all = new List<Found<DateTime>>();
            for (var i = 0; i < lines.Count; i++)
            {
                // A date can be spread over the pieces of a line.
                var plain = string.Join("  ", lines[i].Select(Plain));
                var text = recognized ? RepairDate().Replace(plain, m => m.Value.Replace('o', '0').Replace('i', '1').Replace('l', '1')) : plain;
                foreach (Match match in DateWords().Matches(text)) Add(match, 7);
                foreach (Match match in DateLabel().Matches(text)) Add(match, match.Groups["sure"].Success ? 8 : 4);
                foreach (Match match in DateDigits().Matches(text)) Add(match, 1);
                void Add(Match match, int points)
                {
                    var value = match.Groups["iso"].Success ? match.Groups["iso"].Value : $"{match.Groups["d"].Value}/{match.Groups["m"].Value}/{match.Groups["y"].Value}";
                    if (Numbers.Date(value) is not { } date) return;
                    var place = lines[i][0];
                    var before = text[..match.Index];
                    if (before.Length > 40) before = before[^40..];
                    // The label can also stand above its value.
                    if (before.Trim().Length == 0 && points < 4 && i > 0) before = string.Join(' ', lines[i - 1].Where(p => p.Left < place.Right && p.Right > place.Left).Select(Plain));
                    var doubt = "";
                    if (SignedBefore().IsMatch(before) || points < 7 && i > 0 && SignedAbove().IsMatch(string.Join(' ', lines.Skip(i - 1).Take(2).SelectMany(l => l).Select(Plain)))) (points, doubt) = (1, "Date of the signature, no other date found");
                    else if (OtherDate().IsMatch(before)) points = -2;
                    if (points > 1)
                    {
                        if (place.Middle < page.Height / 2) points++;
                        if (title is not null && Math.Abs(place.Middle - title.Middle) < 9 * title.Height) points++;
                        if (Near(place, symbol)) points++;
                    }
                    if (year is not null && points > 0) points += date.Year == year ? 3 : -3;
                    if (date > DateTime.Today.AddDays(2)) points -= 3;
                    all.Add(new(date, points, doubt));
                }
            }
            if (all.Count == 0) return null;
            var ranked = all.GroupBy(c => c.Value).Select(g => g.MaxBy(c => c.Points)!).OrderByDescending(c => c.Points).ToList();
            var best = ranked[0];
            if (best.Points < 1) return null;
            if (best.Doubt.Length > 0) return best;
            if (year is not null && best.Value.Year != year) return best with { Doubt = $"Date and symbol are from different years ({best.Value.Year} and {year})" };
            if (ranked.Count > 1 && ranked[1].Points == best.Points) return best with { Doubt = $"Date could also be {ranked[1].Value:dd/MM/yyyy}" };
            return best with { Doubt = best.Points < 6 && year is null || best.Points < 5 ? "Date isn't certain" : "" };
        }

        // ---- Seller and buyer

        private (Party Seller, Party Buyer) FindParties()
        {
            var items = pieces.FindIndex(p => ItemList().IsMatch(Plain(p)));
            var head = items < 0 ? pieces : pieces[..items];
            var buyerAt = head.FindIndex(p => BuyerLabel().IsMatch(Plain(p)));
            var sellerAt = head.FindIndex(p => SellerLabel().Match(Plain(p)) is { Success: true } && !Provider().IsMatch(Plain(p)));
            var (sellerLabel, buyerLabel) = (sellerAt < 0 ? null : head[sellerAt], buyerAt < 0 ? null : head[buyerAt]);
            // Side by side: the column decides instead of the order.
            var isBeside = sellerLabel is not null && buyerLabel is not null && Math.Abs(sellerLabel.Middle - buyerLabel.Middle) < 3 * buyerLabel.Height && buyerLabel.Left > sellerLabel.Left + page.Width / 5;
            var border = isBeside ? (sellerLabel!.Right + buyerLabel!.Left) / 2 : 0;
            bool IsBuyer(Piece piece) => buyerLabel is not null && (isBeside ? piece.Left > border && piece.Middle > buyerLabel.Middle - buyerLabel.Height / 2 : piece.Middle > buyerLabel.Middle - buyerLabel.Height / 2);

            string sellerTax = "", buyerTax = "";
            Piece? sellerTaxPlace = null;
            foreach (var piece in head.Where(p => !Provider().IsMatch(Plain(p))))
                foreach (Match label in TaxLabel().Matches(Plain(piece)))
                {
                    var rest = Digits(piece.Text[(label.Index + label.Length)..]);
                    var code = TaxValue().Match(rest) is { Success: true } value ? value.Groups[1].Value
                        : rest.Trim(' ', ':', '.', ';').Length > 0 ? "" : After(piece) is { } next && TaxValue().Match(Digits(next.Text)) is { Success: true } other ? other.Groups[1].Value : "";
                    code = NotDigits().Replace(code, "");
                    if (code.Length == 13) code = code[..10] + "-" + code[10..];
                    if (code.Length == 0 || recognized && !Numbers.IsTaxCode(code)) continue;
                    if (IsBuyer(piece) || buyerLabel is null && sellerTax.Length > 0) { if (buyerTax.Length == 0) buyerTax = code; }
                    else if (sellerTax.Length == 0) (sellerTax, sellerTaxPlace) = (code, piece);
                }
            var seller = head.Where(p => !IsBuyer(p) && SellerLabel().IsMatch(Plain(p)) && !Provider().IsMatch(Plain(p))).Select(p => Value(p, SellerLabel())).FirstOrDefault(v => v.Length > 0) ?? "";
            if (seller.Length == 0) seller = NameAbove(sellerTaxPlace ?? head.TakeWhile(p => p != buyerLabel).FirstOrDefault(p => Address().IsMatch(Plain(p))), p => p == buyerLabel);
            string First(Regex label) => head.Where(p => IsBuyer(p) && label.IsMatch(Plain(p))).Select(p => Value(p, label)).FirstOrDefault(v => v.Length > 0) ?? "";
            var buyer = First(CompanyLabel()) is { Length: > 0 } company ? company : First(BuyerLabel());
            // The recognition invents accents. Without any, a name is at least readable.
            if (recognized) (seller, buyer) = (WithoutAccents(seller), WithoutAccents(buyer));
            return (new(seller, sellerTax, ""), new(buyer, buyerTax, ""));
        }

        /// <summary>What stands behind a label, with the lines a long name continues on.</summary>
        private string Value(Piece piece, Regex label)
        {
            var match = label.Match(Plain(piece));
            var end = match.Index + match.Length;
            var text = piece.Text[end..];
            // The label itself can go on: "Seller (Company name): ABC"
            if (Piece.Fold(text) is var plain && LabelRest().Match(plain) is { Success: true } more) text = text[more.Length..];
            var place = piece;
            if (text.Trim(' ', ':', '.', ';').Length == 0)
            {
                if (After(piece) is not { } next || AnyLabel().IsMatch(Plain(next))) return "";
                // "Buyer" and "Seller" also stand next to each other above the signatures.
                if (recognized && piece.Text.TrimEnd() is not [.., ':' or ';' or ')'] && next.Text.TrimStart() is not [':', ..]) return "";
                (text, place) = (next.Text, next);
                // A label in the middle of a cell with two lines: one stands higher, the other one lower.
                var cell = pieces.Where(p => p != next && Math.Abs(p.Left - next.Left) < next.Height / 2 && Math.Abs(p.Middle - piece.Middle) < 1.2 * piece.Height && Math.Abs(p.Middle - next.Middle) < 2 * piece.Height && IsMoreOfName(p, piece)).Append(next).OrderBy(p => p.Middle).ToList();
                if (cell.Count > 1 && cell[0].Middle < piece.Middle && cell[^1].Middle > piece.Middle) return string.Join(' ', cell.Select(p => p.Text.Trim(' ', ':', ';', '-')));
            }
            text = text.Trim(' ', ':', ';', '-');
            if (text.Length < 3 || AnyLabel().IsMatch(Piece.Fold(text))) return "";
            var below = pieces.Where(p => p.Top > place.Middle && p.Top - place.Bottom < place.Height * 0.9 && p.Left < place.Right && p.Right > place.Left).MinBy(p => p.Top);
            var goesOn = below is not null && IsMoreOfName(below)
                && (IsUpper(text) ? IsUpper(below.Text) : place.Right - piece.Left > page.Width / 4 && Math.Min(Math.Abs(below.Left - piece.Left), Math.Abs(below.Left - place.Left)) < piece.Height && below.Right < place.Right);
            if (goesOn) text += " " + below!.Text.Trim();
            return text;
        }

        /// <summary>The second line of a name, and not the next label or its value.</summary>
        private bool IsMoreOfName(Piece piece, Piece? label = null) => !piece.Text.TrimStart(' ', ':').Contains(':') && !Title().IsMatch(Plain(piece)) && !AnyLabel().IsMatch(Plain(piece)) && piece.Text.Trim() is [not '(', ..]
            && piece.Text.Count(char.IsLetter) > piece.Text.Count(char.IsDigit) && !(Before(piece) is { } left && left != label && piece.Left - left.Right < page.Width / 4 && left.Text.TrimEnd() is [.., ':' or ')'] && AnyLabel().IsMatch(Plain(left)));

        /// <summary>Without a label, the seller's name is the line above its tax code or address.</summary>
        private string NameAbove(Piece? place, Predicate<Piece> stop)
        {
            if (place is null) return "";
            var names = new List<Piece>();
            var next = place;
            for (var i = 0; i < 6; i++)
            {
                var above = pieces.Where(p => p != next && p.Middle < next.Top && next.Top - p.Bottom < 2.2 * Math.Max(next.Height, p.Height) && p.Left < next.Right && p.Right > next.Left && p.Text.Count(char.IsLetter) > 3).MaxBy(p => p.Middle);
                if (above is null || stop(above) || Title().IsMatch(Plain(above))) break;
                if (AnyLabel().IsMatch(Plain(above)) || recognized && !IsUpper(above.Text) || above.Text.Contains(':')) 
                {
                    // What was found so far is the second line of the address.
                    if (Address().IsMatch(Plain(above))) names.Clear();
                    else if (names.Count > 0) break;
                }
                else if (names.Count > 0 && !(IsUpper(above.Text) && IsUpper(names[0].Text) && !CompanyStart().IsMatch(names[0].Plain))) break;
                else names.Insert(0, above);
                next = above;
            }
            // The address can stand between them without a label.
            if (names.Count == 0 || !CompanyStart().IsMatch(names[0].Plain))
                if (pieces.Where(p => p.Middle < place.Middle && place.Middle - p.Middle < 9 * place.Height && p.Left < place.Right && p.Right > place.Left && CompanyStart().IsMatch(Plain(p)) && !Title().IsMatch(Plain(p)) && !p.Text.Contains(':')).MaxBy(p => p.Middle) is { } company && !stop(company))
                    names = [company];
            return recognized && (names.Count == 0 || !CompanyStart().IsMatch(names[0].Plain)) ? "" : string.Join(' ', names.Select(n => n.Text.Trim()));
        }

        // ---- Total

        private decimal? FindTotal()
        {
            foreach (var line in Enumerable.Reverse(lines))
                for (var i = 0; i < line.Count; i++)
                    if (TotalLabel().Match(Plain(line[i])) is { Success: true } label)
                    {
                        var amounts = Amount().Matches(line[i].Text[(label.Index + label.Length)..] + "  " + string.Join("  ", line.Skip(i + 1).Select(p => p.Text)));
                        if (amounts.Count == 0) continue;
                        var text = amounts[^1].Value;
                        return Numbers.Parse(Numbers.HasOneDotGroup(text) ? text.Replace(".", "") : text);
                    }
            return null;
        }

        // ---- Places

        /// <summary>The next piece to the right, also when it sits a little higher or lower.</summary>
        private Piece? After(Piece piece) => pieces.Where(p => p != piece && p.Left > piece.Right - piece.Height / 2 && Math.Abs(p.Middle - piece.Middle) < 0.8 * piece.Height)
            .MinBy(p => p.Left - piece.Right + 4 * Math.Abs(p.Middle - piece.Middle));

        private Piece? Before(Piece piece) => pieces.Where(p => p != piece && p.Right < piece.Left + piece.Height / 2 && Math.Abs(p.Middle - piece.Middle) < 0.8 * piece.Height)
            .MaxBy(p => p.Right - 4 * Math.Abs(p.Middle - piece.Middle));

        /// <summary>Where the value of a label can be: to the right, below, or above.</summary>
        private IEnumerable<(Piece Piece, int Distance)> Values(Piece label)
        {
            if (After(label) is { } right && right.Left - label.Right < page.Width * 0.35) yield return (right, 0);
            foreach (var beside in pieces.Where(p => p.Left > label.Right - label.Height && p.Left - label.Right < page.Width * 0.2 && Math.Abs(p.Middle - label.Middle) < 1.7 * label.Height).OrderBy(p => Math.Abs(p.Middle - label.Middle)).Take(2)) yield return (beside, 1);
            foreach (var below in pieces.Where(p => p.Middle > label.Bottom && p.Top - label.Bottom < 1.6 * label.Height && Overlaps(p)).OrderBy(p => p.Middle).Take(1)) yield return (below, 1);
            foreach (var above in pieces.Where(p => p.Middle < label.Top && label.Top - p.Bottom < 1.2 * label.Height && Overlaps(p)).OrderByDescending(p => p.Middle).Take(1)) yield return (above, 2);
            bool Overlaps(Piece p) => p.Left < label.Right + label.Height && p.Right > label.Left - label.Height;
        }

        private string Digits(string text) => recognized ? RepairDigits().Replace(text, m => m.Value.Replace('O', '0').Replace('o', '0').Replace('I', '1').Replace('l', '1')) : text;
    }

    private static bool IsUpper(string text) => text.Count(char.IsLetter) is > 1 and var all && text.Count(char.IsUpper) > all * 0.85;

    /// <summary>English text recognition reads "Số" as s6, sb or sd. Keeps the length, so places in the text stay the same.</summary>
    private static string Repair(string plain) => RepairWord().Replace(RepairInvoice().Replace(plain, "hoa don"), "so");

    private static string WithoutAccents(string text) => string.Concat(text.Select(c => Piece.Fold(c.ToString()) is var plain && char.IsUpper(c) ? plain.ToUpperInvariant() : plain));

    // All patterns are for small letters without accents, unless they read symbols or values.
    private const string Note = @"(?<note>\s*(?:\([^)\n]{0,30}\)?|/\s*(?:invoice\s*)?(?:no|number)\b)?)";
    private const string Gap = @"[\s:.,]*(?:\([^)\n]{0,20}\)?|/\s*[a-z]+)?[\s:.,]*";
    private const string Day = @"(?:(?<!\d)(?<d>\d{1,2})\s?[/.\-]\s?(?<m>\d{1,2})\s?[/.\-]\s?(?<y>20\d{2})(?!\d)|(?<!\d)(?<iso>20\d{2}-\d{2}-\d{2})(?!\d))";

    [GeneratedRegex(@"(?<![a-z\d])s[a0b6dse35](?=\s*[:;(/.]|\s*$|\s+(?:hoa|thue|tai|tien|luong|\d))")] private static partial Regex RepairWord();
    [GeneratedRegex(@"\bh[\w&]a d[\w&][nm]\b")] private static partial Regex RepairInvoice();
    [GeneratedRegex(@"(?<![A-Za-z\d])(?=[OoIl]*\d)[\dOoIl]{4,10}(?![A-Za-z\d])")] private static partial Regex RepairDigits();
    [GeneratedRegex(@"(?<=ng[ao]y[^\d]{0,12})(?<![a-z])[\doil]{1,2}(?![a-z])(?=\s*th)|(?<=ng[ao]y\s*)[\doil]{1,2}(?=th)|(?<=thang[^\d]{0,12})(?<![a-z])[\doil]{1,2}(?![a-z])(?=\s*n)|(?<=thang\s*)[\doil]{1,2}(?=n)")] private static partial Regex RepairDate();
    [GeneratedRegex(@"(?<![A-Z0-9])([Il])?([CK]\d{2}[TDLMNBGHXF][A-Z]{2})(?![A-Z0-9])")] private static partial Regex RepairSymbol();
    [GeneratedRegex(@"(?<![A-Z0-9])([A-Z]{2})[1Il](\d{2}E)(?![A-Z0-9])")] private static partial Regex RepairOldSymbol();

    [GeneratedRegex(@"(?:thay\s*the|dieu\s*chinh(?:\s*(?:tang|giam|thong\s*tin))?|replac\w*|adjust\w*)(?:\s*\([^)]*\))?\s*(?:cho|for|of|the)?\s*(?:hoa\s*don|hd|invoice)(?=.*\S)")] private static partial Regex OtherInvoice();
    [GeneratedRegex(@"\b(?:so|ngay|ky\s*hieu|mau|thang|nam)\b|\d")] private static partial Regex OtherInvoiceRest();
    // "Symbol: 1C25TAA" alone, and not in a sentence with commas.
    [GeneratedRegex(@"^\s*(?:so|ky\s*hieu|mau\s*so|serial|no)\b[^:,]{0,30}:[^,]*$|^\s*ngay[^,]*nam[^,]*$")] private static partial Regex HeaderLabel();

    [GeneratedRegex(@"(?<![A-Z0-9])([1-9])?\s?([CK]\d{2}[TDLMNBGHXF][A-Z]{2})(?![A-Z0-9])")] private static partial Regex NewSymbol();
    // Until 2022: AA/19E
    [GeneratedRegex(@"(?<![A-Z0-9/])[A-Z]{2}/\d{2}[EPT](?![A-Z0-9])")] private static partial Regex OldSymbol();
    [GeneratedRegex(@"k\S{1,2}\s*hi?\S{1,2}u\b|serial|\bk/h\b|\bky\s*hieu")] private static partial Regex SymbolLabel();
    [GeneratedRegex(@"m[ai]u\s*(?:so|hd|hoa\s*don)?\s*(?:\([^)]*\)|/\s*\w+)?\s*[:.]?\s*(?:0?([1-9])(?![\d\w/])|$)")] private static partial Regex FormLabel();
    [GeneratedRegex(@"^\s*:?\s*0?([1-9])\s*$")] private static partial Regex OneDigit();

    [GeneratedRegex(@"(?<![a-z])(?:(?<strong>so\s*(?:hoa\s*don|hddt)|(?:invoice|inv\.?|bill)\s*(?:no|number|num|n[o°º])\b)|(?<contract>so\s*hd)|(?<weak>so|n[o°º]))(?![a-z])\.?" + Note + @"[\s:;.•)]*(?=[\doil]|$)")] private static partial Regex NumberLabel();
    [GeneratedRegex(@"(?:hoa\s*don|invoice|display|tu|(?<!\S)(?=\S*\d)\S+)$")] private static partial Regex BeforeNumber();
    [GeneratedRegex(@"hop\s*dong|don\s*hang|tai\s*khoan|phieu|lenh|quyet\s*dinh|thong\s*bao|tham\s*chieu|van\s*don|cong\s*to|bang\s*ke|order|contract|account")] private static partial Regex OtherNumber();
    [GeneratedRegex(@"^\s*[:;.]*\s*((?:\d ){4,7}\d|\d{1,8})(?![\d/]|[.,\-]\d)")] private static partial Regex NumberValue();
    [GeneratedRegex(@"^\s*(?:ngay|ky\s*hieu|date|mau|\()")] private static partial Regex AfterNumber();
    [GeneratedRegex(@"^\s*[:;.]*\s*((?:\d ){4,7}\d|\d{1,8})\s*$")] private static partial Regex NumberAlone();
    [GeneratedRegex(@"[CK]\d{2}[A-Z]{3}\s+(\d{1,8})\s*$")] private static partial Regex AfterSymbol();
    [GeneratedRegex(@"^\s*[:;.]*\s*(\d{7,8})\s*$")] private static partial Regex LongNumber();

    [GeneratedRegex(@"ng[aoi]y" + Gap + @"(?<d>\d{1,2})" + Gap + @"th[aoi]ng" + Gap + @"(?<m>\d{1,2})" + Gap + @"n[aio]m" + Gap + @"(?<y>20\d{2})(?!\d)")] private static partial Regex DateWords();
    [GeneratedRegex(@"(?:(?<sure>ngay\s*(?:lap|xuat|phat\s*hanh|tao)?\s*(?:hoa\s*don|hd)|ngay\s*lap|invoice\s*date|date\s*of\s*invoice|issued?\s*date|ngay\s*,?\s*thang\s*,?\s*nam)|ngay|dated?)" + @"\s*(?:\([^)\n]{0,30}\)?|/\s*[a-z ]+)?\s*[:.]?\s*" + Day)] private static partial Regex DateLabel();
    [GeneratedRegex(Day)] private static partial Regex DateDigits();
    [GeneratedRegex(@"(?:\bky\b(?!\s*hieu)|signed|signing|signature)[^\d]{0,30}$")] private static partial Regex SignedBefore();
    [GeneratedRegex(@"signature\s*valid|ky\s*boi|duoc\s*ky|da\s*ky|signed\s*by|ky\s*dien\s*tu|ky\s*so")] private static partial Regex SignedAbove();
    [GeneratedRegex(@"(?:\btu|\bden|han|due|thanh\s*toan|payment|giao|delivery|nhan|hop\s*dong|contract|sinh|birth|dau\s*ky|cuoi\s*ky|don\s*hang|order|\bpo|hieu\s*luc|chuyen\s*doi|check.?(?:in|out)|\bdi|from|\bto|\bin|dang\s*ky|quyet\s*dinh|thong\s*bao)\b[^\d]{0,16}$")] private static partial Regex OtherDate();
    [GeneratedRegex(@"^\s*\(?(?:hoa\s*don|hoadon|vat\s*invoice|invoice|gia\s*tri\s*gia\s*tang|phieu|bien\s*lai|ban\s*the\s*hien|electronic|cong\s*hoa|doc\s*lap|sale)|gia\s*tri\s*gia\s*tang")] private static partial Regex Title();

    [GeneratedRegex(@"^\s*(?:\w[.)]\s*)?(?:stt|tt|ten\s*hang\s*hoa|description)\b")] private static partial Regex ItemList();
    [GeneratedRegex(@"^\s*(?:\w[.)]\s*)?(?:thong\s*tin\s*(?:khach|nguoi\s*mua)[a-z ]*|h\S{1,3}\s*(?:va\s*)?t[eo]n\s*(?:ng\S{2,6}|khach)[a-z&• ]*|(?:ten\s*)?ng\S{2,5}\s*(?:mua|nop)[a-z ]*|(?:ten\s*)?khach\s*hang|(?:ten\s*)?don\s*vi\s*mua[a-z ]*|ten\s*don\s*vi\s*hoac\s*nguoi\s*nop[a-z ]*|ben\s*mua|buyer|customer(?:'?s)?(?:\s*name)?|bill\s*to|ten\s*(?:don\s*vi|cong\s*ty)(?!\s*(?:ban|thu)))(?=\s*[-:;(/\d]|\s*$)")] private static partial Regex BuyerLabel();
    [GeneratedRegex(@"^\s*(?:\w[.)]\s*)?(?:thong\s*tin\s*(?:don\s*vi|nguoi)\s*ban[a-z ]*|(?:ten\s*)?(?:don\s*vi|doanh\s*nghiep|to\s*chuc|cong\s*ty|cua\s*hang)\s*(?:ban|thu|xuat|cung\s*cap)[a-z ]*(?:-\s*thu\s*tien)?|(?:ten\s*)?nguoi\s*ban(?:\s*hang)?|ben\s*ban|seller|supplier|issued\s*by|name\s*of\s*retailer)(?=\s*[-:;(/]|\s*$)")] private static partial Regex SellerLabel();
    [GeneratedRegex(@"^\s*(?:ten\s*(?:don\s*vi|cong\s*ty|to\s*chuc)|don\s*vi(?:\s*mua(?:\s*hang)?)?|cong\s*ty|company(?:'?s)?(?:\s*name)?)(?=\s*[:;(/]|\s*$)")] private static partial Regex CompanyLabel();
    [GeneratedRegex(@"^\s*(?:/[^:]{0,30}(?=:|$)|\([^)]*\)?)?\s*[:;]?")] private static partial Regex LabelRest();
    [GeneratedRegex(@"^\s*(?:thong\s*tin|ma\s|mst|ms\s|dia\s*chi|address|dien\s*thoai|dt\b|tel|fax|email|website|so\s*(?:tai|tk|dien|hop|cong|ho\b)|stk|tai\s|ngan\s*hang|hinh\s*thuc|ho\s*(?:va\s*)?ten|ten\s*(?:don|cong|khach|nguoi)|don\s*vi|nguoi\s|ky\s*hieu|mau\s*so|so\s*:|ngay|tax|hotline|ghi\s*chu)")] private static partial Regex AnyLabel();
    [GeneratedRegex(@"(?<=\S\s+)(?<!\bso\s+)(?:ho\s*(?:va\s*)?ten\s*nguoi|(?<!ten\s+)nguoi\s*mua|ten\s*khach|ten\s*(?:don\s*vi|cong\s*ty|nguoi)|ma\s*so\s*thue|mst|dia\s*chi|dien\s*thoai|so\s*tai\s*khoan|hinh\s*thuc\s*thanh|hop\s*dong|ky\s*hieu)(?=[^:]{0,40}:|[a-z ]*(?:\([^)]*\)\s*)?$)")] private static partial Regex InnerLabel();
    [GeneratedRegex(@"^\s*(?:dia\s*chi|address)")] private static partial Regex Address();
    [GeneratedRegex(@"phan\s*mem|giai\s*phap|cung\s*cap\s*(?:boi|dich\s*vu|hoa\s*don)|phat\s*hanh\s*boi|khoi\s*tao|tra\s*cuu|software|powered|to\s*chuc\s*cung\s*cap|in\s*tai")] private static partial Regex Provider();
    [GeneratedRegex(@"^\s*(?:chi\s*nhanh|tong\s*cong|cong\s*ty|cty|tap\s*doan|ngan\s*hang|doanh\s*nghiep|ho\s*kinh|hop\s*tac|benh\s*vien|truong|trung\s*tam|van\s*phong)")] private static partial Regex CompanyStart();
    [GeneratedRegex(@"(?:m\S{0,2}\s*s\S{0,2}\s*th\S{1,3}\b|ms\s*thue|\bmst\b|\btax\s*(?:code|id|no|reg)\b|ma\s*so\s*thue)[^\d:]{0,30}[:;.]*")] private static partial Regex TaxLabel();
    [GeneratedRegex(@"^\s*[:;]*\s*((?:\d[ .]?){12}(?!\d)|(?:\d[ .]?){10}(?:\s?-\s?(?:\d ?){3})?)(?!\d)")] private static partial Regex TaxValue();
    [GeneratedRegex(@"\D")] private static partial Regex NotDigits();
    [GeneratedRegex(@"(?:tong\s*(?:cong|so)?\s*(?:so\s*)?(?:tien)?\s*(?:hang\s*)?(?:hoa\s*,?\s*dich\s*vu\s*)?(?:phai\s*)?thanh\s*toan|tong\s*(?:cong\s*)?tien\s*da\s*co\s*thue|total\s*(?:payment|amount\s*due)|grand\s*total)[^\d]*")] private static partial Regex TotalLabel();
    [GeneratedRegex(@"(?<![\d.,])\d{1,3}(?:[.,]\d{3})+(?:[.,]\d{1,2})?(?![\d.,]*\d)|(?<![\d.,])\d+(?:[.,]\d{1,2})?(?![\d.,]*[\d%])")] private static partial Regex Amount();
}

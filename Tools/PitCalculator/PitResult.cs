using System.Globalization;
using System.Text.RegularExpressions;
using Tooliko.Tables;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.PitCalculator;

/// <summary>How much a note matters: only good to know, something is missing or has to be decided, or a number is wrong.</summary>
internal enum PitLevel { Fine, Remark, Check, Wrong }

internal sealed record PitNote(PitLevel Level, string Text);

/// <summary>The payments to the chosen people with their tax, checked against the other lists.</summary>
internal sealed partial class PitResult
{
    public List<PitRow> Rows { get; } = [];
    /// <summary>Freelancers, interns, employees and so on, with the number of their requests in the whole list.</summary>
    public IReadOnlyList<(string Name, int Count)> Groups { get; private set; } = [];
    /// <summary>Lists that have nothing of these requests. They aren't used, or everything would be missing.</summary>
    public List<PitList> OtherPeriod { get; } = [];
    public IReadOnlyList<DateTime> Months => [.. Rows.Select(r => r.Month).OfType<DateTime>().Distinct().OrderDescending()];

    /// <summary>All texts are in the language of the app, so it runs again after another one was chosen.</summary>
    public static PitResult Run(PitList requests, PitList? invoices, PitList? payments, PitList? ledger, PitSettings settings)
    {
        var result = new PitResult();
        string[] usual = ["CTV", "TTS", "NV"];
        result.Groups = [.. requests.Requests.GroupBy(r => PitSettings.GroupOf(r.Code)).Select(g => (g.Key, g.Count())).OrderBy(g => Array.IndexOf(usual, g.Key) is >= 0 and var at ? at : usual.Length).ThenByDescending(g => g.Item2).ThenBy(g => g.Key)];
        // Only says that somebody is new when the list of people has others like them.
        var known = settings.People.Keys.Select(PitSettings.GroupOf).ToHashSet();
        (List<PitRow>, HashSet<Entry>, HashSet<Entry>) Match(PitSettings with)
        {
            var found = requests.Requests.Where(r => with.IsChosen(r.Code)).Select(r => new PitRow(requests, r) { Lists = (invoices, payments, ledger) }).ToList();
            foreach (var row in found) SetType(row, with, known);
            FindInvoices(found, invoices);
            SetTaxes(found, with);
            var (foundPaid, foundBooked) = (FindPayments(found, payments, with), FindTax(found, ledger, with));
            if (with.ByMonth && found.Exists(r => r.Counts != IsCounted(r, with)))
            {
                // Counts because it was paid or recorded, so it belongs to the total of its month too.
                SetTaxes(found, with);
                foreach (var row in found) { row.Payments.Clear(); row.TaxEntries.Clear(); }
                (foundPaid, foundBooked) = (FindPayments(found, payments, with), FindTax(found, ledger, with));
            }
            return (found, foundPaid, foundBooked);
        }

        // Whether a list belongs to this one doesn't depend on whose tax is wanted, so it is found out with everybody.
        if ((invoices ?? payments ?? ledger) is not null)
        {
            var everybody = new PitSettings();
            everybody.Take(settings);
            everybody.Groups = [.. result.Groups.Select(g => g.Name)];
            var (all, anyPaid, anyBooked) = Match(everybody);
            if (all.Count > 0)
            {
                if (invoices is not null && all.All(r => r.Invoice is null)) invoices = Leave(invoices);
                if (payments is not null && anyPaid.Count == 0) payments = Leave(payments);
                if (ledger is not null && anyBooked.Count == 0 && all.Any(r => r.Tax.Tax > 0)) ledger = Leave(ledger);
            }
        }
        PitList? Leave(PitList list) { result.OtherPeriod.Add(list); return null; }
        var (rows, paid, booked) = Match(settings);

        foreach (var row in rows) row.Counts = IsCounted(row, settings);
        foreach (var row in rows)
        {
            if (row.Counts) Check(row, invoices, payments, ledger, settings);
            else row.Notes.AddRange(WhyNot(row, settings));
        }
        CompareRows(rows, settings);
        foreach (var row in rows) if (row.Counts && row.Level < PitLevel.Check && Matches(row) is { Length: > 0 } fine) row.Notes.Insert(0, new(PitLevel.Fine, fine));
        result.Rows.AddRange(rows);

        // Paid or taxed, but nobody asked for it in this list. A request of the month before can be paid now.
        var first = rows.Select(r => r.Month).OfType<DateTime>().DefaultIfEmpty(DateTime.MaxValue).Min();
        foreach (var (list, used) in new[] { (payments, paid), (ledger, booked) })
            if (list is not null)
                foreach (var entry in list.Entries.Where(e => settings.IsChosen(e.Code) && !used.Contains(e) && e.Day >= first))
                {
                    var row = new PitRow(list, entry);
                    row.Notes.Add(new(PitLevel.Check, list == payments ? F($"Paid {Money(entry.Amount)}, but the request isn't in the list") : F($"The ledger has {Money(entry.Amount)} tax, but the request isn't in the list")));
                    if (entry.Remark.Length > 0) row.Notes.Add(new(PitLevel.Fine, entry.Remark));
                    result.Rows.Add(row);
                }
        return result;
    }

    private static void SetType(PitRow row, PitSettings settings, HashSet<string> known)
    {
        var type = settings.Payments.GetValueOrDefault(row.Number) ?? settings.TypeOf(row.Code);
        (row.IsNet, row.IsNew, row.Asks) = (type == "Net", type is null && known.Contains(row.Group), type is null or "Gross" or "Net" ? null : type);
    }

    private static void SetTaxes(List<PitRow> rows, PitSettings settings)
    {
        foreach (var row in rows) row.Counts = IsCounted(row, settings);
        var months = rows.Where(r => r.Counts && r.Day is not null).ToLookup(KeyOf);
        foreach (var row in rows)
        {
            var others = row.Day is null ? [] : months[KeyOf(row)].Where(r => r != row).ToList();
            row.InMonth = (row.Amount + others.Sum(r => r.Amount), others.Count + 1);
            row.Tax = PitTax.Of(row.Amount, row.IsNet, settings.Limit, settings.Rate, settings.ByMonth ? row.InMonth.Amount : null);
        }
        static (string, DateTime?) KeyOf(PitRow row) => (row.Code.ToUpperInvariant(), row.Day is { } day ? PitList.MonthOf(day) : null);
    }

    // ---- What belongs together

    private static void FindInvoices(List<PitRow> rows, PitList? invoices)
    {
        if (invoices is null) return;
        var byRequest = invoices.Entries.Where(e => e.Request.Length > 0).ToLookup(e => (Values.Key(e.Request), e.Code.ToUpperInvariant()));
        foreach (var row in rows) row.Invoice = byRequest[(Values.Key(row.Number), row.Code.ToUpperInvariant())].FirstOrDefault();
    }

    [GeneratedRegex(@"[^\s,;:()\[\]""']+")] private static partial Regex Word();

    /// <summary>"EC99120001" becomes "EC00000000", like all numbers of that kind.</summary>
    private static string ShapeOf(string number) => string.Concat(Values.Key(number).Select(c => char.IsAsciiDigit(c) ? '0' : c));

    /// <summary>A bank payment names its requests: "Thanh toan hoa don EC99.12.0001".</summary>
    private static HashSet<Entry> FindPayments(List<PitRow> rows, PitList? payments, PitSettings settings)
    {
        var used = new HashSet<Entry>();
        if (payments is null) return used;
        var byNumber = rows.ToLookup(r => Values.Key(r.Number));
        var own = payments.Entries.Where(e => settings.IsChosen(e.Code)).ToList();
        foreach (var payment in own)
        {
            var found = Word().Matches(payment.Remark).Select(m => m.Value.TrimEnd('.')).Where(w => w.Any(char.IsAsciiDigit)).SelectMany(w => byNumber[Values.Key(w)]).Where(r => r.Code.Equals(payment.Code, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
            if (found.Count == 0) continue;
            used.Add(payment);
            // One payment for several requests: each gets its part, and the last one what remains.
            var rest = payment.Amount ?? 0;
            foreach (var row in found)
            {
                var part = row == found[^1] ? rest : Math.Min(rest, row.Tax.Pay);
                row.Payments.Add((payment, part));
                rest -= part;
            }
        }
        // Without a number, the person and the amount have to do. A payment for another request, or from before this one, isn't meant.
        var shapes = rows.Select(r => ShapeOf(r.Number)).ToHashSet();
        foreach (var payment in own.Where(p => !used.Contains(p) && !Word().Matches(p.Remark).Any(m => shapes.Contains(ShapeOf(m.Value)))).ToList())
            if (rows.Where(r => r.Payments.Count == 0 && r.Tax.Pay == payment.Amount && !(payment.Day < r.Day) && r.Code.Equals(payment.Code, StringComparison.OrdinalIgnoreCase)).Take(2).ToList() is [var row])
            {
                row.Payments.Add((payment, payment.Amount ?? 0));
                used.Add(payment);
            }
        return used;
    }

    /// <summary>The ledger has the number of the purchase invoice. Without that list, the person and the same tax have to do.</summary>
    private static HashSet<Entry> FindTax(List<PitRow> rows, PitList? ledger, PitSettings settings)
    {
        var used = new HashSet<Entry>();
        if (ledger is null) return used;
        var byNumber = ledger.Entries.Where(e => settings.IsChosen(e.Code)).ToLookup(e => (Values.Key(e.Number), e.Code.ToUpperInvariant()));
        foreach (var row in rows.Where(r => r.Invoice is not null)) row.TaxEntries.AddRange(byNumber[(Values.Key(row.Invoice!.Number), row.Code.ToUpperInvariant())].Where(used.Add));
        foreach (var row in rows.Where(r => r.Invoice is null && r.Tax.Tax > 0))
            if (ledger.Entries.Find(e => !used.Contains(e) && e.Code.Equals(row.Code, StringComparison.OrdinalIgnoreCase) && e.Amount == row.Tax.Tax && !(e.Day < row.Day)) is { } same)
            {
                row.TaxEntries.Add(same);
                used.Add(same);
            }
        return used;
    }

    // ---- What counts

    private enum Stage { Approved, Waiting, Draft, Closed }

    private static Stage StageOf(string status) => Values.Title(status) switch
    {
        "dong" or "huy" => Stage.Closed,
        var s when s.StartsWith("lap") => Stage.Draft,
        var s when s.StartsWith("choduyet") => Stage.Waiting,
        _ => Stage.Approved,
    };

    private static bool IsUsed(PitRow row) => row.Invoice is not null || row.Payments.Count > 0 || row.TaxEntries.Count > 0;
    private static bool IsVnd(PitRow row) => row.Currency is "" or "VND";
    private static bool CountsByItself(PitRow row) => row.Amount > 0 && IsVnd(row) && (StageOf(row.Status) == Stage.Approved || IsUsed(row));

    private static bool IsCounted(PitRow row, PitSettings settings) => settings.Counted.TryGetValue(row.Number, out var chosen) ? chosen : CountsByItself(row);

    private static IEnumerable<PitNote> WhyNot(PitRow row, PitSettings settings)
    {
        yield return new(PitLevel.Fine, CountsByItself(row) || settings.Counted.ContainsKey(row.Number) ? T("Left out by you") : !IsVnd(row) ? F($"Not in VND but in {row.Currency}") : row.Amount <= 0 ? T("Without an amount") : F($"Not counted: {row.Status}"));
        if (row.Reason.Length > 0) yield return new(PitLevel.Fine, row.Reason);
    }

    // ---- What to look at

    private static void Check(PitRow row, PitList? invoices, PitList? payments, PitList? ledger, PitSettings settings)
    {
        void Add(PitLevel level, string text) => row.Notes.Add(new(level, text));
        var ((_, tax, pay), missing) = (row.Tax, new List<string>());
        if (row.Group == "NV") Add(PitLevel.Remark, T("Employee: income, or a cost that is paid back?"));
        if (row.Invoice is { } invoice)
        {
            if (invoice.Amount != pay)
            {
                row.Wrong.Add(PitKind.Invoices);
                Add(PitLevel.Wrong, F($"{invoice.Number} has {Money(invoice.Amount)}, calculated {Money(pay)}: {Difference(invoice.Amount - pay)}"));
            }
        }
        else if (invoices?.Covers(row.Day) == true) missing.Add(T("invoice"));

        if (row.Payments.Count > 0)
        {
            if (row.Paid != pay)
            {
                row.Wrong.Add(PitKind.Payments);
                Add(PitLevel.Wrong, F($"Paid {Money(row.Paid)}, calculated {Money(pay)}: {Difference(row.Paid - pay)}"));
            }
        }
        else if (payments?.Covers(row.Day) == true) missing.Add(T("payment"));

        if (row.TaxEntries.Count > 0)
        {
            if (row.Booked != tax)
            {
                row.Wrong.Add(PitKind.Ledger);
                Add(PitLevel.Wrong, F($"The ledger has {Money(row.Booked)} tax, calculated {Money(tax)}: {Difference(row.Booked - tax)}"));
            }
        }
        else if (tax > 0 && ledger?.Covers(row.Invoice?.Day ?? row.Day) == true) missing.Add(T("ledger"));

        if (missing.Count > 0) Add(PitLevel.Check, F($"Not there yet: {string.Join(", ", missing)}"));
        if (row.Asks is { } remark) Add(PitLevel.Check, F($"Gross or Net? The list says: {remark}"));
        else if (row.IsNew) Add(PitLevel.Check, T("New person: Gross or Net?"));
        if (StageOf(row.Status) != Stage.Approved) Add(PitLevel.Check, IsUsed(row) ? F($"{row.Status}, but already recorded or paid") : F($"Status: {row.Status}"));
        if (row.Invoice is { } about && Values.Fold(about.Remark).Contains("cong tac")) Add(PitLevel.Check, T("Travel costs? Then it may not be income"));
        if (row.IsNet && tax > 0) Add(PitLevel.Fine, F($"Net: the income before tax is {Money(row.Tax.Income)}"));
        var (total, count) = row.InMonth;
        if (settings.ByMonth && count > 1 && row.Amount < settings.Limit)
        {
            var month = row.Day!.Value.ToString("MM/yyyy", CultureInfo.InvariantCulture);
            if (tax > 0) Add(PitLevel.Remark, F($"{count} requests of {month} come to {Money(total)}, so each is taxed"));
            else Add(PitLevel.Fine, F($"{count} requests of {month} come to {Money(total)}, under {Money(settings.Limit)}: nothing is withheld"));
        }
        else if (tax == 0 && row.Amount < settings.Limit) Add(PitLevel.Fine, F($"Under {Money(settings.Limit)}, nothing is withheld"));
    }

    /// <summary>What only several payments of one person in a month show.</summary>
    private static void CompareRows(List<PitRow> rows, PitSettings settings)
    {
        foreach (var month in rows.Where(r => r.Counts).GroupBy(r => (r.Code.ToUpperInvariant(), r.Month)).Where(g => g.Count() > 1))
        {
            foreach (var same in month.GroupBy(r => r.Amount).Where(g => g.Count() > 1))
                foreach (var row in same) row.Notes.Add(new(PitLevel.Check, F($"The same amount as {string.Join(", ", same.Where(r => r != row).Select(r => r.Number))}")));
            var untaxed = month.Where(r => r.Tax.Tax == 0).ToList();
            if (settings.ByMonth || untaxed.Count < 2 || settings.Limit <= 0 || untaxed.Sum(r => r.Amount) < settings.Limit) continue;
            foreach (var row in untaxed) row.Notes.Add(new(PitLevel.Remark, F($"{untaxed.Count} payments this month come to {Money(untaxed.Sum(r => r.Amount))}, but each is under {Money(settings.Limit)}")));
        }
    }

    private static string Matches(PitRow row)
    {
        List<string> fits = [];
        if (row.Invoice is not null) fits.Add(T("invoice"));
        if (row.Payments.Count > 0) fits.Add(T("payment"));
        if (row.TaxEntries.Count > 0) fits.Add(T("ledger"));
        return fits.Count == 0 ? "" : F($"Matches: {string.Join(", ", fits)}");
    }

    private static string Difference(decimal? more) => more > 0 ? F($"{Money(more)} more") : F($"{Money(-more)} less");
    private static string Money(decimal? amount) => Values.Money(amount);
}

using System.Text.RegularExpressions;
using Tooliko.Tables;

namespace Tooliko.Tools.CoupaFast;

/// <summary>What the comparison says about an invoice, the most important first.</summary>
internal enum Verdict { MissingInFast, MissingInCoupa, Different, OtherTerm, Same, NotCompared }

/// <summary>More about a verdict.</summary>
internal enum Reason
{
    None,
    /// <summary>The supplier isn't in the customer list.</summary>
    UnknownSupplier,
    /// <summary>The invoice was made before the list from Fast begins.</summary>
    EarlierPeriod,
    /// <summary>The same invoice is there twice, and only once in the other program.</summary>
    Repeated,
    /// <summary>Fast has a Coupa number for it, but it isn't in the list from Coupa.</summary>
    NotInCoupaList,
    /// <summary>The supplier sends its invoices with Coupa, but this one was entered by hand.</summary>
    EnteredByHand,
    /// <summary>It was never in Coupa, such as an expense claim.</summary>
    OutsideCoupa,
    /// <summary>Not approved in Coupa, so it doesn't have to be in Fast.</summary>
    NotApproved,
}

/// <summary>Signs that a file is the wrong one, although it has the right columns.</summary>
internal enum Doubt { None, OtherPeriod, OtherCustomers }

internal enum Detail { Total, Tax, Currency, Number, Supplier, Date, Status, Term }

/// <summary>One invoice with what both programs have of it. Fast may have split it into several entries.</summary>
internal sealed record Result(Verdict Verdict, CoupaInvoice? Coupa, IReadOnlyList<FastEntry> Fast)
{
    public Reason Reason { get; init; }
    public IReadOnlyList<Detail> Differences { get; init; } = [];
    public decimal? FastTotal => Sum(Fast, f => f.Total);
    public decimal? FastTax => Sum(Fast, f => f.Tax);

    internal static decimal? Sum(IReadOnlyList<FastEntry> entries, Func<FastEntry, decimal?> amount) => entries.Count == 0 || entries.Any(e => amount(e) is null) ? null : entries.Sum(amount);
}

/// <summary>Finds each invoice from Coupa in Fast. Only sure pairs are made, so an invoice that looks similar is still reported as missing.</summary>
internal static partial class Comparison
{
    private static string Key(string number) => Values.Key(number);

    /// <summary>The days until an invoice is paid: 60 for "EOM NET 60". Null for terms that can't be compared, such as "CT".</summary>
    public static int? Days(string term) => Term().Match(term) is { Success: true } match ? int.Parse(match.Groups[1].Value) : null;

    [GeneratedRegex(@"^\s*(?:(?:EOM\s+)?NET\s*)?(\d{1,3})\s*$", RegexOptions.IgnoreCase)] private static partial Regex Term();

    /// <summary>The first month in the list from Fast. An invoice from before may have been recorded in an earlier one.</summary>
    public static DateTime? Begins(IEnumerable<FastEntry> fast) => fast.Min(f => f.Posted) is { } first ? new(first.Year, first.Month, 1) : null;

    /// <summary>With the right files, nearly every supplier is known and most invoices are found.</summary>
    public static Doubt Doubt(CustomerList customers, IReadOnlyList<Result> results)
    {
        var invoices = results.Where(r => r.Coupa is { IsApproved: true }).ToList();
        var suppliers = invoices.Select(r => r.Coupa!.Supplier).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return suppliers.Count(s => !customers.Knows(s)) * 4 > suppliers.Count ? CoupaFast.Doubt.OtherCustomers
            : invoices.Count(r => r.Fast.Count > 0) * 2 < invoices.Count ? CoupaFast.Doubt.OtherPeriod : CoupaFast.Doubt.None;
    }

    public static List<Result> Run(CustomerList customers, IReadOnlyList<CoupaInvoice> coupa, IReadOnlyList<FastEntry> fast)
    {
        var results = new List<Result>();
        var open = new HashSet<CoupaInvoice>(coupa, ReferenceEqualityComparer.Instance);
        var free = new HashSet<FastEntry>(fast, ReferenceEqualityComparer.Instance);
        var byNumber = fast.ToLookup(f => Key(f.Number));
        var byCustomer = fast.ToLookup(f => f.Customer, StringComparer.OrdinalIgnoreCase);
        IEnumerable<FastEntry> OfSupplier(string supplier) => customers.Of(supplier).Distinct(StringComparer.OrdinalIgnoreCase).SelectMany(c => byCustomer[c]).Where(free.Contains);
        void Pair(CoupaInvoice invoice, params IReadOnlyList<FastEntry> entries)
        {
            open.Remove(invoice);
            free.ExceptWith(entries);
            results.Add(Compare(customers, invoice, entries));
        }

        // 1. The same supplier and number. A supplier can use a number twice, such as 77 and 0077: then the amounts tell which is which.
        foreach (var group in coupa.GroupBy(c => (Supplier: c.Supplier.ToUpperInvariant(), Number: Key(c.Number))))
        {
            var entries = OfSupplier(group.Key.Supplier).Where(f => Key(f.Number) == group.Key.Number).ToList();
            if (group.Count() == 1 && entries.Count > 1 && group.First() is { Total: not null } whole && entries.All(e => e.Total != whole.Total) && Result.Sum(entries, e => e.Total) == whole.Total) { Pair(whole, entries); continue; }
            foreach (var (invoice, entry, _) in group.SelectMany(c => entries.Select(f => (c, f, Score: Likeness(c, f)))).OrderByDescending(p => p.Score).ToList())
                if (open.Contains(invoice) && free.Contains(entry)) Pair(invoice, entry);
        }

        // 2. The same supplier and amount, with another number: a typing mistake, or Fast has cut it off.
        var similar = open.Where(c => c.IsApproved && c.Total is not null).SelectMany(c => OfSupplier(c.Supplier).Where(f => f.Total == c.Total && SameCurrency(c, f) && (IsPartOf(c.Number, f.Number) || c.Date is not null && c.Date == f.Date)).Select(f => (Invoice: c, Entry: f))).ToList();
        foreach (var (invoice, entry) in similar.OrderByDescending(p => IsPartOf(p.Invoice.Number, p.Entry.Number)).ToList())
        {
            var isOnly = similar.Count(p => ReferenceEquals(p.Invoice, invoice) && free.Contains(p.Entry)) == 1 && similar.Count(p => ReferenceEquals(p.Entry, entry) && open.Contains(p.Invoice)) == 1;
            if (open.Contains(invoice) && free.Contains(entry) && (isOnly || IsPartOf(invoice.Number, entry.Number))) Pair(invoice, entry);
        }

        // 3. The same number and amount with another supplier.
        foreach (var invoice in open.Where(c => c.IsApproved && c.Total is not null and not 0).ToList())
            if (byNumber[Key(invoice.Number)].Where(f => free.Contains(f) && f.Total == invoice.Total && SameCurrency(invoice, f)).Take(2).ToList() is [var entry]) Pair(invoice, entry);

        // What is left is only on one side.
        var begins = Begins(fast);
        var found = results.Select(r => (r.Coupa!.Supplier.ToUpperInvariant(), Key(r.Coupa.Number), r.Coupa.Total)).ToHashSet();
        foreach (var invoice in open)
        {
            var reason = !invoice.IsApproved ? Reason.NotApproved
                : found.Contains((invoice.Supplier.ToUpperInvariant(), Key(invoice.Number), invoice.Total)) ? Reason.Repeated
                : !customers.Knows(invoice.Supplier) ? Reason.UnknownSupplier
                : (invoice.Created ?? invoice.Date) < begins ? Reason.EarlierPeriod : Reason.None;
            results.Add(new(reason == Reason.NotApproved ? Verdict.NotCompared : Verdict.MissingInFast, invoice, []) { Reason = reason });
        }
        var paired = results.SelectMany(r => r.Fast).Select(f => (f.Customer.ToUpperInvariant(), Key(f.Number), f.Total)).ToHashSet();
        var withCoupa = coupa.SelectMany(c => customers.Of(c.Supplier)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in free)
        {
            var reason = paired.Contains((entry.Customer.ToUpperInvariant(), Key(entry.Number), entry.Total)) ? Reason.Repeated
                : entry.CoupaNumber.Length > 0 ? Reason.NotInCoupaList
                : withCoupa.Contains(entry.Customer) ? Reason.EnteredByHand : Reason.OutsideCoupa;
            results.Add(new(reason == Reason.OutsideCoupa ? Verdict.NotCompared : Verdict.MissingInCoupa, null, [entry]) { Reason = reason });
        }
        return [.. results.OrderBy(r => r.Verdict).ThenBy(r => r.Reason).ThenBy(r => r.Coupa?.Row ?? int.MaxValue).ThenBy(r => r.Fast.Count > 0 ? r.Fast[0].Row : 0)];
    }

    private static Result Compare(CustomerList customers, CoupaInvoice invoice, IReadOnlyList<FastEntry> entries)
    {
        var (differences, first) = (new List<Detail>(), entries[0]);
        if (Result.Sum(entries, e => e.Total) != invoice.Total) differences.Add(Detail.Total);
        // Not every export has all columns.
        if (invoice.Tax is { } tax && Result.Sum(entries, e => e.Tax) is { } fastTax && tax != fastTax) differences.Add(Detail.Tax);
        if (!SameCurrency(invoice, first)) differences.Add(Detail.Currency);
        if (Key(invoice.Number) != Key(first.Number)) differences.Add(Detail.Number);
        if (!customers.Of(invoice.Supplier).Contains(first.Customer, StringComparer.OrdinalIgnoreCase)) differences.Add(Detail.Supplier);
        if (invoice.Date is { } date && entries.Any(e => e.Date is { } other && other != date)) differences.Add(Detail.Date);
        if (!invoice.IsApproved) differences.Add(Detail.Status);
        var isSame = differences.Count == 0;
        if (Days(invoice.Term) is { } days && entries.Any(e => Days(e.Term) is { } other && other != days)) differences.Add(Detail.Term);
        return new(!isSame ? Verdict.Different : differences.Count > 0 ? Verdict.OtherTerm : Verdict.Same, invoice, entries) { Differences = differences };
    }

    private static int Likeness(CoupaInvoice invoice, FastEntry entry) =>
        (invoice.IsApproved ? 32 : 0) + (invoice.Total == entry.Total ? 16 : 0) + (invoice.Tax == entry.Tax ? 4 : 0) + (invoice.Date == entry.Date ? 2 : 0) + (invoice.Number == entry.Number ? 1 : 0);

    /// <summary>"2030.01.02_0" is a part of "2030.01.02_055". Short numbers are too often the end of another one.</summary>
    private static bool IsPartOf(string one, string other)
    {
        var (longer, shorter) = (Key(one), Key(other));
        if (longer.Length < shorter.Length) (longer, shorter) = (shorter, longer);
        return shorter.Length >= 6 && (longer.StartsWith(shorter, StringComparison.Ordinal) || longer.EndsWith(shorter, StringComparison.Ordinal));
    }

    private static bool SameCurrency(CoupaInvoice invoice, FastEntry entry) =>
        invoice.Currency.Length == 0 || entry.Currency.Length == 0 || invoice.Currency.Equals(entry.Currency, StringComparison.OrdinalIgnoreCase);
}

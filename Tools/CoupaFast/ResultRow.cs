using System.Globalization;
using Tooliko.Tables;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.CoupaFast;

/// <summary>A result as the list shows it, in the language of the app.</summary>
internal sealed class ResultRow
{
    private readonly Result result;
    private readonly CoupaInvoice? coupa;
    private readonly FastEntry? fast;

    /// <param name="begins">The first month in the list from Fast.</param>
    public ResultRow(Result result, CustomerList customers, DateTime? begins)
    {
        (this.result, coupa, fast) = (result, result.Coupa, result.Fast.FirstOrDefault());
        Number = coupa?.Number ?? fast!.Number;
        Day = coupa?.Date ?? fast?.Date;
        Supplier = coupa is { Name.Length: > 0 } ? coupa.Name : fast?.Name ?? "";
        Codes = string.Join(" → ", new[] { coupa?.Supplier, fast?.Customer ?? (coupa is not null && customers.Knows(coupa.Supplier) ? string.Join(" / ", customers.Of(coupa.Supplier)) : null) }.Where(c => c is not null).Distinct());
        Currency = coupa is { Currency.Length: > 0 } ? coupa.Currency : fast?.Currency ?? "";
        CoupaText = coupa is null ? (result.Verdict == Verdict.MissingInCoupa ? T("Missing") : "–") : Money(coupa.Total, coupa.Currency);
        FastText = fast is null ? (result.Verdict == Verdict.MissingInFast ? T("Missing") : "–") : Money(result.FastTotal, fast.Currency);
        Lines = [.. Explain(customers, begins)];
        Place = string.Concat(Places().Where(p => p.Length > 0).Select(p => "  ·  " + p));
        Link = string.Join(" ⇄ ", new[] { coupa is null ? null : F($"Coupa row {coupa.Row}"), fast is null ? null : F($"Fast row {string.Join(", ", result.Fast.Select(f => f.Row))}") }.OfType<string>().Select(Joined));
        Search = Values.Fold(string.Join(' ', [Number, fast?.Number ?? "", Supplier, fast?.Name ?? "", Codes, coupa?.Order ?? "", coupa?.Requester ?? "", .. result.Fast.SelectMany(f => new[] { f.Document, f.CoupaNumber, f.Remark }), CoupaText, FastText, Plain(coupa?.Total), Plain(result.FastTotal)]));
    }

    public Verdict Verdict => result.Verdict;
    public string Number { get; }
    public DateTime? Day { get; }
    public string DayText => Values.Day(Day);
    public string Supplier { get; }
    /// <summary>The supplier in Coupa and the customer in Fast.</summary>
    public string Codes { get; }
    public string Currency { get; }
    public string CoupaText { get; }
    public string FastText { get; }
    public decimal CoupaTotal => coupa?.Total ?? decimal.MinValue;
    public decimal FastTotal => result.FastTotal ?? decimal.MinValue;
    /// <summary>The amount that a sum counts.</summary>
    public decimal Total => coupa?.Total ?? result.FastTotal ?? 0;
    /// <summary>What is wrong, one thing in a line.</summary>
    public IReadOnlyList<string> Lines { get; }
    public string Title => Lines[0];
    public string More => string.Join("\n", Lines.Skip(1));
    /// <summary>Leads to the rows in Excel.</summary>
    public string Link { get; }
    public string LinkHint => coupa is not null && fast is not null ? T("Show both files side by side in Excel") : T("Show in Excel");
    /// <summary>More that helps to find it.</summary>
    public string Place { get; }
    public string Search { get; }

    public string Mark => Verdict switch { Verdict.MissingInFast or Verdict.MissingInCoupa => "\uEB90", Verdict.Different or Verdict.OtherTerm => "\uE7BA", Verdict.Same => "\uE73E", _ => "\uE738" };
    public bool IsMissing => Verdict is Verdict.MissingInFast or Verdict.MissingInCoupa;
    public bool MissesFast => Verdict == Verdict.MissingInFast;
    public bool MissesCoupa => Verdict == Verdict.MissingInCoupa;
    public bool HasOtherTotal => result.Differences.Contains(Detail.Total);

    private IEnumerable<string> Explain(CustomerList customers, DateTime? begins)
    {
        switch (Verdict)
        {
            case Verdict.MissingInFast:
                yield return T("Not in Fast");
                if (result.Reason == Reason.UnknownSupplier) yield return F($"The customer list doesn't have supplier {coupa!.Supplier}");
                if (result.Reason == Reason.Repeated) yield return T("It is in Coupa several times, but only once in Fast");
                if (result.Reason == Reason.EarlierPeriod) yield return F($"Created on {Values.Day(coupa!.Created ?? coupa.Date)}, but this Fast list begins with {begins:MM/yyyy}: it may be in the period before");
                break;
            case Verdict.MissingInCoupa:
                yield return T("Not in Coupa");
                if (result.Reason == Reason.Repeated) yield return T("It is in Fast several times, but only once in Coupa");
                if (result.Reason == Reason.NotInCoupaList) yield return F($"Fast has Coupa number {fast!.CoupaNumber} for it, but the Coupa list doesn't have the invoice");
                if (result.Reason == Reason.EnteredByHand) yield return T("Other invoices of this supplier are in Coupa. This one was entered by hand");
                break;
            case Verdict.Same: yield return T("Matches"); break;
            case Verdict.NotCompared: yield return result.Reason == Reason.NotApproved ? F($"Not approved in Coupa: {coupa!.Status}") : T("Not from Coupa"); break;
            default:
                foreach (var detail in result.Differences) yield return Explain(detail, customers);
                break;
        }
    }

    private string Explain(Detail detail, CustomerList customers) => detail switch
    {
        Detail.Total => coupa!.Total is { } one && result.FastTotal is { } other ? other > one ? F($"Amount: Fast has {Money(other - one, coupa.Currency)} more") : F($"Amount: Fast has {Money(one - other, coupa.Currency)} less") : T("Amount: one of them has none"),
        Detail.Tax => Both(T("Tax"), Money(coupa!.Tax, coupa.Currency), Money(result.FastTax, fast!.Currency)),
        Detail.Currency => Both(T("Currency"), coupa!.Currency, fast!.Currency),
        Detail.Number => Both(T("Invoice number"), coupa!.Number, fast!.Number),
        Detail.Supplier => F($"Supplier: should be {string.Join(" / ", customers.Of(coupa!.Supplier))}, Fast has {fast!.Customer} {fast.Name}"),
        Detail.Date => Both(T("Invoice date"), Values.Day(coupa!.Date), Values.Day(result.Fast.First(f => f.Date is not null && f.Date != coupa.Date).Date)),
        Detail.Status => F($"In Fast, but not approved in Coupa: {coupa!.Status}"),
        _ => Both(T("Payment term"), coupa!.Term, result.Fast.First(f => Comparison.Days(f.Term) != Comparison.Days(coupa.Term)).Term),
    };

    /// <summary>A line only breaks between the two programs.</summary>
    private static string Both(string what, string inCoupa, string inFast) => $"{what}: {Joined("Coupa " + inCoupa)} ≠ {Joined("Fast " + inFast)}";
    private static string Joined(string text) => text.Replace(' ', '\u00A0');

    private IEnumerable<string> Places()
    {
        if (coupa is not null)
        {
            yield return coupa.Order;
            yield return coupa.Requester;
        }
        foreach (var entry in result.Fast) yield return entry.Document;
        if (coupa is null) yield return fast!.Remark;
    }

    /// <summary>The rows in one or both files, with what is different.</summary>
    public IReadOnlyList<ExcelPlace> ExcelPlaces(DataList coupaList, DataList fastList)
    {
        var places = new List<ExcelPlace>();
        if (coupa is not null) places.Add(coupaList.PlaceOf([coupa.Row], coupa.Number, result.Differences, IsMissing));
        if (fast is not null) places.Add(fastList.PlaceOf([.. result.Fast.Select(f => f.Row)], fast.Number, result.Differences, IsMissing));
        return places;
    }

    /// <summary>The titles and cells of a copy, for Excel or a message.</summary>
    public static string[] CopyTitles => [T("Result"), T("Invoice number"), T("Invoice date"), T("Supplier in Coupa"), T("Customer in Fast"), T("Supplier"), T("Currency"), "Coupa", "Fast", T("Details"), "PO", T("Requester"), T("Entry in Fast"), T("Coupa row"), T("Fast row")];
    public string[] CopyCells =>
    [
        Title, Number, DayText, coupa?.Supplier ?? "", fast?.Customer ?? "", Supplier, Currency, coupa?.Total?.ToString("0.##") ?? "", result.FastTotal?.ToString("0.##") ?? "", string.Join("; ", Lines.Skip(1)),
        coupa?.Order ?? "", coupa?.Requester ?? "", string.Join(", ", result.Fast.Select(f => f.Document)), coupa?.Row.ToString() ?? "", string.Join(", ", result.Fast.Select(f => f.Row)),
    ];

    private static string Plain(decimal? amount) => amount?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";

    /// <summary>The usual currency isn't written, so the others stand out.</summary>
    public static string Money(decimal? amount, string currency) => amount is null ? "–" : Values.Money(amount) + (currency is "VND" or "" ? "" : " " + currency);
}

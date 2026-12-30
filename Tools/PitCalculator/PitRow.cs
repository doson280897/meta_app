using System.Globalization;
using Tooliko.Tables;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.PitCalculator;

/// <summary>Leads to a row in one of the files.</summary>
internal sealed record PitLink(string Text, ExcelPlace Place);

/// <summary>A payment to a freelancer. Without a request, it is only in one of the other lists.</summary>
internal sealed class PitRow
{
    private readonly PitList list;
    private readonly int row;

    public PitRow(PitList requests, PayRequest request)
    {
        (list, row, HasRequest) = (requests, request.Row, true);
        (Number, Code, Name, Day, Amount, Currency, Status, Reason) = (request.Number, request.Code, request.Name, request.Day, request.Amount ?? 0, request.Currency, request.Status, request.Reason);
    }

    public PitRow(PitList other, Entry entry)
    {
        (list, row) = (other, entry.Row);
        (Number, Code, Name, Day) = (entry.Number, entry.Code, entry.Name, entry.Day);
    }

    public bool HasRequest { get; }
    public string Number { get; }
    public string Code { get; }
    public string Name { get; }
    public string Group => PitSettings.GroupOf(Code);
    /// <summary>When it was asked for.</summary>
    public DateTime? Day { get; }
    public decimal Amount { get; }
    public string Currency { get; } = "";
    public string Status { get; } = "";
    public string Reason { get; } = "";

    public bool IsNet { get; set; }
    /// <summary>Not in the list of people, so it was taken as Gross.</summary>
    public bool IsNew { get; set; }
    /// <summary>What the list of people says about somebody who gets both, until it is decided.</summary>
    public string? Asks { get; set; }
    public PitTax Tax { get; set; }
    /// <summary>All that counts for this person in the month of the request, and how many requests that is. The month of the payment isn't meant: two months can be paid together.</summary>
    public (decimal Amount, int Count) InMonth { get; set; }
    public bool Counts { get; set; }
    public List<PitNote> Notes { get; } = [];
    /// <summary>The lists that have another amount.</summary>
    public HashSet<PitKind> Wrong { get; } = [];

    public Entry? Invoice { get; set; }
    /// <summary>With the part that is for this request.</summary>
    public List<(Entry Entry, decimal Part)> Payments { get; } = [];
    public List<Entry> TaxEntries { get; } = [];
    public decimal? Paid => Payments.Count > 0 ? Payments.Sum(p => p.Part) : null;
    public decimal? Booked => TaxEntries.Count > 0 ? TaxEntries.Sum(t => t.Amount ?? 0) : null;
    public DateTime? PaidDay => Payments.Count > 0 ? Payments.Max(p => p.Entry.Day) : null;
    /// <summary>The tax belongs to the month in which it was paid.</summary>
    public DateTime? Month => (PaidDay ?? Day) is { } day ? PitList.MonthOf(day) : null;
    public PitLevel Level => Notes.Count > 0 ? Notes.Max(n => n.Level) : PitLevel.Fine;
    public string Remark => Invoice?.Remark ?? "";

    // ---- For the list on screen

    public string DayText => PaidDay is { } paid ? F($"Paid {Values.Day(paid)}") : Values.Day(Day);
    public DateTime? SortDay => PaidDay ?? Day;
    public string Type => IsNet ? "Net" : "Gross";
    public string TypeText => HasRequest ? IsNew || Asks is not null ? Type + " ?" : Type : "";
    public string AmountText => HasRequest ? Values.Money(Amount) : "–";
    public string TaxText => Counts ? Values.Money(Tax.Tax) : "–";
    public string PayText => Counts ? Values.Money(Tax.Pay) : "–";
    public bool HasTax => Counts && Tax.Tax > 0;
    /// <summary>The most important ones first.</summary>
    public IReadOnlyList<PitNote> SortedNotes => [.. Notes.OrderByDescending(n => n.Level)];
    public string Mark => !Counts && HasRequest ? "" : Level switch { PitLevel.Wrong => "\uEB90", PitLevel.Check => "\uE7BA", _ => "" };

    private IReadOnlyList<PitLink>? links;
    public IReadOnlyList<PitLink> Links => links ??= [.. AllLinks()];

    private IEnumerable<PitLink> AllLinks()
    {
        PitLink Link(PitList of, int at, string number, bool isWrong, bool isMissing = false) =>
            new((of.Kind switch { PitKind.Requests => F($"Request row {at}"), PitKind.Invoices => F($"Invoice row {at}"), PitKind.Payments => F($"Bank row {at}"), _ => F($"Ledger row {at}") }).Replace(' ', '\u00A0'), of.PlaceOf(at, number, isWrong ? CellColor.Red : isMissing ? CellColor.Yellow : null));
        yield return Link(list, row, Number, Wrong.Count > 0, Level == PitLevel.Check);
        if (Invoice is { } invoice && Lists.Invoices is { } invoices) yield return Link(invoices, invoice.Row, invoice.Number, Wrong.Contains(PitKind.Invoices));
        if (Lists.Payments is { } payments) foreach (var (entry, _) in Payments) yield return Link(payments, entry.Row, entry.Number, Wrong.Contains(PitKind.Payments));
        if (Lists.Ledger is { } ledger) foreach (var entry in TaxEntries) yield return Link(ledger, entry.Row, entry.Number, Wrong.Contains(PitKind.Ledger));
    }

    /// <summary>Where its entries come from.</summary>
    public (PitList? Invoices, PitList? Payments, PitList? Ledger) Lists { get; set; }

    private string? search;
    /// <summary>For a search without accents and capitals.</summary>
    public string Search => search ??= Values.Fold(string.Join(' ', [Number, Code, Name, Type, Remark, Invoice?.Number ?? "", .. Payments.Select(p => p.Entry.Number), .. Notes.Select(n => n.Text), AmountText, TaxText, PayText, .. new[] { Amount, Tax.Tax, Tax.Pay }.Select(a => a.ToString("0.##", CultureInfo.InvariantCulture))]));

    public string NoteText => string.Join("; ", SortedNotes.Select(n => n.Text));

    /// <summary>The titles and cells of a copy, for Excel or a message.</summary>
    public static string[] CopyTitles => [T("Kind of person"), T("Gross / Net"), T("Request"), T("Request date"), T("Payment date"), T("Purchase invoice"), T("Code"), T("Full name"), T("Description"), T("Requested amount"), T("Income before tax"), T("Tax withheld"), T("To pay"), T("Remarks")];
    public string[] CopyCells =>
    [
        Group, HasRequest ? Type : "", Number, Values.Day(Day), PaidDay is null ? "" : Values.Day(PaidDay), Invoice?.Number ?? "", Code, Name, Remark, HasRequest ? Plain(Amount) : "", Counts ? Plain(Tax.Income) : "", Counts ? Plain(Tax.Tax) : "", Counts ? Plain(Tax.Pay) : "", NoteText,
    ];

    private static string Plain(decimal amount) => amount.ToString("0.##");
}

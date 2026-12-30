using System.Globalization;
using Tooliko.Tables;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.PitCalculator;

/// <summary>The Excel file: all payments with formulas that can be checked, what each person got, and what was left out.</summary>
internal static class PitSheets
{
    /// <param name="month">Null for all months.</param>
    public static List<Sheet> Create(IReadOnlyList<PitRow> rows, PitSettings settings, DateTime? month)
    {
        var counted = rows.Where(r => r.Counts).OrderBy(r => r.SortDay).ThenBy(r => r.Number, StringComparer.OrdinalIgnoreCase).ToList();
        var used = new HashSet<string>();
        var details = new Sheet(ExcelFile.SheetName(month is { } known ? $"{T("PIT")} {known.ToString("MM.yyyy", CultureInfo.InvariantCulture)}" : T("PIT"), used));
        var (hasInvoices, hasPayments, hasLedger) = (counted.Exists(r => r.Invoice is not null), counted.Exists(r => r.Payments.Count > 0), counted.Exists(r => r.TaxEntries.Count > 0));

        var columns = new List<(string Key, string Title, Func<PitRow, int, object?> Cell)>();
        string At(string key) => ExcelFile.Column(columns.FindIndex(c => c.Key == key));
        var (limit, kept) = (Plain(settings.Limit), Plain(1 - settings.Rate / 100));
        var bottom = Math.Max(2, counted.Count + 1);
        string Rows(string key) => $"${At(key)}$2:${At(key)}${bottom}";
        string Compared(int at) => $"{At(settings.ByMonth ? "month" : "amount")}{at}>={limit}";
        void Add(string key, string title, Func<PitRow, int, object?> cell) => columns.Add((key, title, cell));
        Add("group", T("Kind of person"), (r, _) => r.Group);
        Add("type", T("Gross / Net"), (r, _) => new Cell(r.Type, r.IsNew || r.Asks is not null ? CellStyle.Warning : CellStyle.Normal));
        Add("day", T("Request date"), (r, _) => r.Day);
        if (hasPayments) Add("paid day", T("Payment date"), (r, _) => r.PaidDay);
        Add("number", T("Request"), (r, _) => r.Number);
        if (hasInvoices) Add("invoice", T("Purchase invoice"), (r, _) => r.Invoice?.Number);
        Add("code", T("Code"), (r, _) => r.Code);
        Add("name", T("Full name"), (r, _) => r.Name);
        if (hasInvoices) Add("remark", T("Description"), (r, _) => r.Remark);
        Add("amount", T("Requested amount"), (r, _) => r.Amount);
        if (settings.ByMonth) Add("month", T("Total of the month"), (r, at) => new Cell(r.InMonth.Amount, Formula: FromMonth(r, at)));
        // A request of that month can be on the sheet of another month, by its payment. Then the number stays as it is.
        string? FromMonth(PitRow row, int at) => row.Day is { } day && PitList.MonthOf(day) is var from
            && counted.Where(r => r.Code.Equals(row.Code, StringComparison.OrdinalIgnoreCase) && r.Day is { } other && PitList.MonthOf(other) == from).Sum(r => r.Amount) == row.InMonth.Amount
            ? $"SUMIFS({Rows("amount")},{Rows("code")},{At("code")}{at},{Rows("day")},\">=\"&{Date(from)},{Rows("day")},\"<\"&{Date(from.AddMonths(1))})" : null;
        static string Date(DateTime day) => $"DATE({day.Year},{day.Month},{day.Day})";
        Add("income", T("Income before tax"), (r, at) => new Cell(r.Tax.Income, Formula: $"IF(AND({At("type")}{at}=\"Net\",{Compared(at)}),ROUND({At("amount")}{at}/{kept},0),{At("amount")}{at})"));
        Add("tax", F($"Tax {settings.Rate:0.##}%"), (r, at) => new Cell(r.Tax.Tax, Formula: $"{At("income")}{at}-{At("pay")}{at}"));
        Add("pay", T("To pay"), (r, at) => new Cell(r.Tax.Pay, Formula: $"IF(AND({At("type")}{at}<>\"Net\",{Compared(at)}),ROUND({At("amount")}{at}*{kept},0),{At("amount")}{at})"));
        if (hasLedger) Add("booked", T("Tax in the ledger"), (r, _) => new Cell(r.Booked, r.Wrong.Contains(PitKind.Ledger) ? CellStyle.Error : CellStyle.Normal));
        if (hasPayments)
        {
            Add("paid", T("Paid"), (r, _) => new Cell(r.Paid, r.Wrong.Contains(PitKind.Payments) ? CellStyle.Error : CellStyle.Normal));
            Add("rest", T("Paid too much or too little"), (r, at) => r.Paid is null ? null : new Cell(r.Paid - r.Tax.Pay, Formula: $"{At("paid")}{at}-{At("pay")}{at}"));
        }
        Add("notes", T("Remarks"), (r, _) => new Cell(r.NoteText, r.Level switch { PitLevel.Wrong => CellStyle.Error, PitLevel.Check => CellStyle.Warning, _ => CellStyle.Normal }));

        details.AddHeader([.. columns.Select(c => c.Title)]);
        foreach (var row in counted) details.Add([.. columns.Select(c => c.Cell(row, details.Rows.Count + 1))]);
        var last = details.LastFilterRow = Math.Max(2, details.Rows.Count);
        // Only counts the rows that a filter shows.
        Cell Sum(string key, decimal value) => new(value, CellStyle.Bold, Formula: $"SUBTOTAL(9,{At(key)}2:{At(key)}{last})");
        details.Add([.. columns.Select(c => c.Key switch
        {
            "name" => new Cell(T("Grand total"), CellStyle.Bold),
            "amount" => Sum(c.Key, counted.Sum(r => r.Amount)),
            "income" => Sum(c.Key, counted.Sum(r => r.Tax.Income)),
            "tax" => Sum(c.Key, counted.Sum(r => r.Tax.Tax)),
            "pay" => Sum(c.Key, counted.Sum(r => r.Tax.Pay)),
            "booked" => Sum(c.Key, counted.Sum(r => r.Booked ?? 0)),
            "paid" => Sum(c.Key, counted.Sum(r => r.Paid ?? 0)),
            _ => (object?)new Cell(null, CellStyle.Bold),
        })]);

        var people = new Sheet(ExcelFile.SheetName(T("By person"), used));
        people.AddHeader(T("Code"), T("Full name"), T("Payments"), T("Requested amount"), T("Income before tax"), F($"Tax {settings.Rate:0.##}%"), T("To pay"));
        var place = $"'{details.Name}'!";
        string Range(string key) => $"{place}${At(key)}$2:${At(key)}${last}";
        foreach (var person in counted.GroupBy(r => r.Code.ToUpperInvariant()).OrderBy(g => g.Key))
        {
            var at = people.Rows.Count + 1;
            Cell Of(string key, decimal value) => new(value, Formula: $"SUMIF({Range("code")},A{at},{Range(key)})");
            people.Add(person.First().Code, person.First().Name, new Cell(person.Count(), Formula: $"COUNTIF({Range("code")},A{at})"),
                Of("amount", person.Sum(r => r.Amount)), Of("income", person.Sum(r => r.Tax.Income)), Of("tax", person.Sum(r => r.Tax.Tax)), Of("pay", person.Sum(r => r.Tax.Pay)));
        }
        var end = people.LastFilterRow = Math.Max(2, people.Rows.Count);
        Cell All(int column, decimal value) => new(value, CellStyle.Bold, Formula: $"SUBTOTAL(9,{ExcelFile.Column(column)}2:{ExcelFile.Column(column)}{end})");
        people.Add(new Cell(null, CellStyle.Bold), new Cell(T("Grand total"), CellStyle.Bold), All(2, counted.Count), All(3, counted.Sum(r => r.Amount)), All(4, counted.Sum(r => r.Tax.Income)), All(5, counted.Sum(r => r.Tax.Tax)), All(6, counted.Sum(r => r.Tax.Pay)));

        List<Sheet> sheets = [details, people];
        var groups = counted.GroupBy(r => r.Group).OrderBy(g => g.Key).ToList();
        if (groups.Count > 1)
        {
            var kinds = new Sheet(ExcelFile.SheetName(T("By group"), used));
            kinds.AddHeader(T("Kind of person"), T("Payments"), T("Requested amount"), T("Income before tax"), F($"Tax {settings.Rate:0.##}%"), T("To pay"));
            foreach (var group in groups)
            {
                var at = kinds.Rows.Count + 1;
                Cell Of(string key, decimal value) => new(value, Formula: $"SUMIF({Range("group")},A{at},{Range(key)})");
                kinds.Add(group.Key, new Cell(group.Count(), Formula: $"COUNTIF({Range("group")},A{at})"), Of("amount", group.Sum(r => r.Amount)), Of("income", group.Sum(r => r.Tax.Income)), Of("tax", group.Sum(r => r.Tax.Tax)), Of("pay", group.Sum(r => r.Tax.Pay)));
            }
            sheets.Add(kinds);
        }
        if (rows.Any(r => !r.Counts))
        {
            var others = new Sheet(ExcelFile.SheetName(T("Not counted"), used));
            others.AddHeader(T("Document number"), T("Document date"), T("Code"), T("Full name"), T("Requested amount"), T("Request status"), T("Remarks"));
            foreach (var row in rows.Where(r => !r.Counts)) others.Add(row.Number, row.Day, row.Code, row.Name, row.HasRequest ? row.Amount : null, row.Status, new Cell(row.NoteText, row.HasRequest ? CellStyle.Normal : CellStyle.Warning));
            sheets.Add(others);
        }
        return sheets;
    }

    private static string Plain(decimal value) => value.ToString("0.##########", CultureInfo.InvariantCulture);
}

using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tooliko.Core;
using Microsoft.Win32;
using Tooliko.InvoiceFiles;
using Tooliko.Tables;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.InvoicesToExcel;

/// <summary>Checks invoices and saves them to Excel.</summary>
public partial class ReportView : UserControl
{
    private sealed record InvoiceLine(string Mark, Brush MarkBrush, string Date, string Number, string Partner, string Info, string Total, InvoiceFile File);
    private sealed record CheckLine(string Mark, Brush MarkBrush, string Text, string Where, InvoiceFile? File);
    private sealed record ColumnLine(string Id, string Label);

    private InvoiceReport? report;
    private string result = "";
    private int build;
    private bool filling;

    public ReportView()
    {
        InitializeComponent();
        InvoiceSource.AcceptDrops(this);
        EachSheet.IsChecked = InvoiceSettings.Current.SheetPerInvoice;
        EachSheet.Click += (_, _) =>
        {
            InvoiceSettings.Current.SheetPerInvoice = EachSheet.IsChecked == true;
            AppSettings.Current.SaveSoon();
        };
        InvoiceSession.Changed += async () => await Build();
        Loaded += (_, _) => ShowLines(); // The theme may have changed the colors.
        SizeChanged += (_, _) =>
        {
            // In a small window the lists need the room more.
            Heading.Visibility = ActualHeight < 430 ? Visibility.Collapsed : Visibility.Visible;
            CompanyLabel.Visibility = ActualWidth < 660 ? Visibility.Collapsed : Visibility.Visible;
        };
        AppSettings.Replaced += ShowColumns;
        Changed += () =>
        {
            ShowLines();
            if (report is null) return;
            ShowEarlier();
            ShowColumns();
            Say(message);
        };
        _ = Build();
    }

    private async Task Build()
    {
        SaveButton.IsEnabled = false;
        if (InvoiceSession.IsLoading) return;
        // The choice is only for these files. Another time it could hide invoices without anyone noticing.
        if (InvoiceSession.Files.Count == 0) LeaveOut.IsChecked = false;
        var (number, files, own, leaveOut) = (++build, InvoiceSession.Files, InvoiceSettings.Current.OwnTaxCode, LeaveOut.IsChecked == true);
        var made = await Task.Run(() => InvoiceReport.Create(files, own, InvoiceMemory.InExcel, leaveOut));
        if (number != build) return;
        report = made;

        filling = true;
        Company.Items.Clear();
        Company.Items.Add(AutomaticItem(made.Companies.Count > 0));
        foreach (var company in made.Companies.Take(30))
            Company.Items.Add(new ComboBoxItem { Content = $"{company.Name} · {company.TaxCode}", Tag = company.TaxCode, IsSelected = company.TaxCode == made.Own?.TaxCode });
        if (Company.SelectedIndex < 0) Company.SelectedIndex = 0;
        Company.IsEnabled = made.Companies.Count > 0;
        filling = false;

        SaveButton.IsEnabled = made.Rows.Count > 0;
        OpenButton.Visibility = Visibility.Collapsed;
        ShowEarlier();
        ShowLines();
        ShowColumns();
        ShowTotals();
    }

    private void ShowEarlier()
    {
        EarlierBar.Visibility = report is { Earlier: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (report is { Earlier: > 0 } made) EarlierText.Text = F($"{made.Earlier:N0} of {made.All:N0} invoices are already in an earlier Excel file");
    }

    private void LeaveOutChanged(object sender, RoutedEventArgs e)
    {
        if (InvoiceSession.Files.Count > 0) _ = Build();
    }

    private static ComboBoxItem AutomaticItem(bool found)
    {
        var item = new ComboBoxItem { Tag = "" };
        Set(item, ContentProperty, () => found ? T("Automatic") : "–");
        return item;
    }

    private Func<string> message = () => "";

    /// <summary>Shows a line at the bottom, also after the language changed.</summary>
    private void Say(Func<string> text) => Message.Text = (message = text)();

    // ---- Lists

    private (string, Brush) MarkOf(Level? level) => level switch
    {
        Level.Error => ("\uEA39", Brush("SystemFillColorCriticalBrush")),
        Level.Warning => ("\uE7BA", Brush("SystemFillColorCautionBrush")),
        Level.Note => ("\uE946", Brush("MutedBrush")),
        _ => ("\uE73E", Brush("AccentBrush")),
    };

    private Brush Brush(string key) => (Brush)FindResource(key);
    private static string Money(decimal? value) => value?.ToString("#,##0.##", CultureInfo.InvariantCulture) ?? "–";

    private void ShowLines()
    {
        if (report is null) return;
        Invoices.ItemsSource = report.Rows.Select(row =>
        {
            var invoice = row.Invoice;
            var (mark, brush) = MarkOf(row.Issues.Where(i => i.Level > Level.Note).Select(i => (Level?)i.Level).Max());
            var partner = row.Direction == Direction.Sale ? invoice.Buyer : invoice.Seller;
            var kind = row.Direction switch { Direction.Purchase => T("Purchase"), Direction.Sale => T("Sale"), _ => "" };
            var relation = !row.Counts ? T("Replaced, not added up") : invoice.Relation switch { 1 => T("Replacement"), 2 => T("Correction"), _ => "" };
            return new InvoiceLine(mark, brush, $"{invoice.Date:dd/MM/yyyy}", invoice.Number, partner.Name,
                string.Join("  ·  ", new[] { kind, relation, invoice.Symbol, partner.TaxCode, invoice.Items.Count == 1 ? T("1 item") : F($"{invoice.Items.Count} items"), row.Earlier is { } use ? F($"Already in {use.Name}") : "" }.Where(t => t.Length > 0)),
                $"{Money(invoice.Total)} {invoice.Currency}", row.File);
        }).ToList();
        Checks.ItemsSource = report.Issues.Select(issue =>
        {
            var (mark, brush) = MarkOf(issue.Level);
            var invoice = issue.File is { Problem.Length: 0 } ? issue.File.Invoice : null;
            return new CheckLine(mark, brush, TextOf(issue), string.Join("  ·  ", new[] { invoice is null ? "" : F($"No. {invoice.Number}"), invoice?.Seller.Name ?? "", issue.File?.Name ?? "" }.Where(t => t.Length > 0)), issue.File);
        }).ToList();
        var serious = report.Issues.Count(i => i.Level > Level.Note);
        InvoicesTab.Content = report.Rows.Count == 0 ? T("Invoices") : F($"Invoices  {report.Rows.Count:N0}");
        ChecksTab.Content = serious == 0 ? T("Checks") : F($"Checks  {serious:N0}");
        ShowTab();
    }

    /// <summary>The Excel file has its own Vietnamese texts.</summary>
    private static string TextOf(Issue issue) =>
        !IsVietnamese ? issue.Text
        : issue.File is { Problem: { Length: > 0 } problem } && Show(problem) is var shown ? F($"Not in the report: {char.ToLower(shown[0]) + shown[1..]}")
        : issue.Vietnamese;

    private void ShowTotals() => Say(Totals);

    private string Totals()
    {
        var counted = report!.Rows.Where(r => r.Counts).ToList();
        var parts = counted.GroupBy(r => (r.Direction, r.Invoice.Currency)).OrderBy(g => g.Key.Direction).ThenBy(g => g.Key.Currency != "VND")
            .Select(g => F($"{g.Key.Direction switch { Direction.Purchase => T("Purchases"), Direction.Sale => T("Sales"), _ => T("Total") }} {Money(g.Sum(r => r.Invoice.Total ?? 0))} {g.Key.Currency}, tax {Money(g.Sum(r => r.Invoice.Tax ?? 0))}")).ToList();
        if (report.Repeated > 0) parts.Add(F($"{report.Repeated:N0} repeated file{(report.Repeated == 1 ? "" : "s")} counted once"));
        return string.Join("  ·  ", parts);
    }

    private void TabChanged(object sender, RoutedEventArgs e) => ShowTab();

    private void ShowTab()
    {
        if (ColumnsPage is null) return; // Still being created.
        static Visibility When(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        bool columns = ColumnsTab.IsChecked == true, checks = ChecksTab.IsChecked == true;
        ColumnsPage.Visibility = When(columns);
        ListCard.Visibility = When(!columns);
        Invoices.Visibility = When(!checks);
        Checks.Visibility = When(checks);
        var none = report is null || report.Rows.Count == 0 && report.Issues.Count == 0;
        Empty.Text = none ? T("Open your invoices to see them here, checked and added up.")
            : checks ? report!.Issues.Count == 0 ? T("No problems found") : "" : report!.Rows.Count == 0 ? report.Earlier > 0 ? T("All of these invoices are already in an earlier Excel file.") : T("None of these files can be used. The Checks page says why.") : "";
    }

    private void CompanyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (filling || Company.SelectedItem is not ComboBoxItem { Tag: string code }) return;
        InvoiceSettings.Current.OwnTaxCode = code;
        AppSettings.Current.SaveSoon();
        _ = Build();
    }

    private void OpenInvoice(object sender, MouseButtonEventArgs e)
    {
        var file = ((ListBox)sender).SelectedItem switch { InvoiceLine line => line.File, CheckLine line => line.File, _ => null };
        if (file is null) return;
        try { AppInfo.Open(file.Path); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { Say(() => F($"The file can't be opened. {error.Message}")); }
    }

    // ---- Columns

    private static IReadOnlyList<string> Default => InvoiceSettings.Current.InvoiceDefaultColumns is { Count: > 0 } columns ? columns : InvoiceReport.DefaultColumns;
    private static List<string> Selected => InvoiceSettings.Current.InvoiceColumns is { Count: > 0 } columns ? columns : [.. Default];

    private void ShowColumns()
    {
        var chosen = Selected;
        Chosen.ItemsSource = chosen.Select(c => new ColumnLine(c, FieldNames.Of(c))).ToList();
        ChosenTitle.Text = F($"{chosen.Count} columns");
        var changed = !chosen.SequenceEqual(Default);
        var own = InvoiceSettings.Current.InvoiceDefaultColumns is { Count: > 0 };
        DefaultBar.Visibility = changed || own ? Visibility.Visible : Visibility.Collapsed;
        DefaultText.Text = changed ? T("Changed from your default") : T("These are your default columns");
        UseDefaultButton.Visibility = SaveDefaultButton.Visibility = changed ? Visibility.Visible : Visibility.Collapsed;
        OriginalButton.Visibility = own && !changed ? Visibility.Visible : Visibility.Collapsed;
        var search = Search.Text.Trim();
        Available.ItemsSource = (report?.Columns() ?? InvoiceReport.DefaultColumns).Except(chosen).Select(c => new ColumnLine(c, FieldNames.Of(c)))
            .Where(c => Contains(c.Label, search) || Contains(c.Id, search)).ToList();
    }

    /// <summary>"nguoi ban" also finds "Người bán".</summary>
    private static bool Contains(string text, string part) =>
        CultureInfo.InvariantCulture.CompareInfo.IndexOf(text.Replace('đ', 'd').Replace('Đ', 'D'), part.Replace('đ', 'd').Replace('Đ', 'D'), CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    private void Use(List<string>? columns, IReadOnlyCollection<string> select)
    {
        InvoiceSettings.Current.InvoiceColumns = columns;
        AppSettings.Current.SaveSoon();
        ShowColumns();
        foreach (ColumnLine line in Chosen.Items)
            if (select.Contains(line.Id)) Chosen.SelectedItems.Add(line);
        if (Chosen.SelectedItem is { } item) Chosen.ScrollIntoView(item);
    }

    private static List<string> Ids(ListBox list) => [.. list.SelectedItems.Cast<ColumnLine>().Select(c => c.Id)];

    private void AddColumn(object sender, RoutedEventArgs e)
    {
        var ids = Ids(Available);
        if (ids.Count > 0) Use([.. Selected, .. ids], ids);
    }

    private void RemoveColumn(object sender, RoutedEventArgs e)
    {
        var ids = Ids(Chosen);
        var left = Selected.Except(ids).ToList();
        if (ids.Count > 0 && left.Count > 0) Use(left, []);
    }

    private void MoveUp(object sender, RoutedEventArgs e) => MoveColumns(-1);
    private void MoveDown(object sender, RoutedEventArgs e) => MoveColumns(1);

    private void MoveColumns(int step)
    {
        var (columns, ids) = (Selected.ToList(), Ids(Chosen));
        var order = Enumerable.Range(0, columns.Count);
        foreach (var i in (step < 0 ? order : order.Reverse()).ToList())
        {
            var to = i + step;
            if (ids.Contains(columns[i]) && to >= 0 && to < columns.Count && !ids.Contains(columns[to])) (columns[i], columns[to]) = (columns[to], columns[i]);
        }
        if (ids.Count > 0) Use(columns, ids);
    }

    private void UseDefault(object sender, RoutedEventArgs e) => Use(null, []);

    private void SaveDefault(object sender, RoutedEventArgs e)
    {
        InvoiceSettings.Current.InvoiceDefaultColumns = Selected.SequenceEqual(InvoiceReport.DefaultColumns) ? null : [.. Selected];
        Use(null, []);
    }

    private void UseOriginal(object sender, RoutedEventArgs e)
    {
        InvoiceSettings.Current.InvoiceDefaultColumns = null;
        Use(null, []);
    }
    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowColumns();
    }

    // ---- Excel

    private async void Save(object sender, RoutedEventArgs e)
    {
        if (report is not { Rows.Count: > 0 } current) return;
        var (first, last) = (current.Rows.Min(r => r.Invoice.Date)!.Value, current.Rows.Max(r => r.Invoice.Date)!.Value);
        var time = first.ToString("yyyy-MM") == last.ToString("yyyy-MM") ? first.ToString("yyyy-MM") : $"{first:yyyy-MM} - {last:yyyy-MM}";
        var dialog = new SaveFileDialog { Title = T("Save to Excel"), Filter = "Excel|*.xlsx", FileName = $"Hoa don {time}.xlsx" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        SaveButton.IsEnabled = false;
        Say(() => T("Saving…"));
        var (columns, each) = (Selected, EachSheet.IsChecked == true);
        try
        {
            await Task.Run(() => ExcelFile.Save(dialog.FileName, InvoiceSheets.Create(current, columns, each)));
            await InvoiceMemory.SavedToExcelAsync(current.Rows.Select(r => r.Invoice), dialog.FileName);
            result = dialog.FileName;
            var saved = result;
            Say(() => F($"Saved {saved}"));
            OpenButton.Visibility = Visibility.Visible;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Say(() => F($"The file wasn't saved. If it is open in Excel, close it there first. {error.Message}"));
        }
        SaveButton.IsEnabled = report is { Rows.Count: > 0 };
    }

    private void OpenResult(object sender, RoutedEventArgs e)
    {
        try { AppInfo.Open(result); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException) { Say(() => F($"The file can't be opened. {error.Message}")); }
    }
}

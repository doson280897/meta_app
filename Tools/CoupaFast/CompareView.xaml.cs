using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Tooliko.Core;
using Tooliko.Tables;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.CoupaFast;

/// <summary>Three files, and right after that what is missing or different.</summary>
public partial class CompareView : UserControl
{
    /// <summary>What a filter shows. The first one is everything that needs a look.</summary>
    private static readonly (string Title, Verdict[] Verdicts, string Brush)[] Kinds =
    [
        ("To check", [Verdict.MissingInFast, Verdict.MissingInCoupa, Verdict.Different, Verdict.OtherTerm], "TextFillColorPrimaryBrush"),
        ("Missing in Fast", [Verdict.MissingInFast], "SystemFillColorCautionBrush"),
        ("Missing in Coupa", [Verdict.MissingInCoupa], "SystemFillColorCautionBrush"),
        ("Different", [Verdict.Different], "SystemFillColorCriticalBrush"),
        ("Payment term", [Verdict.OtherTerm], "TermBrush"),
        ("Matching", [Verdict.Same], "AccentBrush"),
        ("Not compared", [Verdict.NotCompared], "MutedBrush"),
    ];

    private readonly DispatcherTimer typing = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DataList?[] lists = new DataList?[3];
    private readonly RadioButton[] filters;
    private List<Result>? results;
    private List<ResultRow> rows = [], shown = [];
    private string[] words = [];
    private Func<string> problem = () => "";
    private bool isReading;

    public CompareView()
    {
        InitializeComponent();
        SetColors();
        filters = [.. Kinds.Select(kind =>
        {
            var filter = new RadioButton { Style = (Style)Resources["Filter"], GroupName = "CoupaFast" };
            filter.SetResourceReference(BorderBrushProperty, kind.Brush);
            filter.Checked += (_, _) => ShowRows();
            Filters.Children.Add(filter);
            return filter;
        })];
        CustomersCard.Open += async () => await Choose(ListKind.Customers);
        CoupaCard.Open += async () => await Choose(ListKind.Coupa);
        FastCard.Open += async () => await Choose(ListKind.Fast);
        typing.Tick += (_, _) => { typing.Stop(); ShowRows(); };
        SizeChanged += (_, _) =>
        {
            FitHeading();
            SearchBar.Width = Math.Clamp(ActualWidth - 660, 150, 300);
        };
        // The user may have closed the files in Excel.
        Window? owner = null;
        Loaded += (_, _) =>
        {
            CheckExcel();
            if (owner is not null) owner.Activated -= CheckExcel;
            owner = Window.GetWindow(this);
            if (owner is not null) owner.Activated += CheckExcel;
        };
        Unloaded += (_, _) => { if (owner is not null) owner.Activated -= CheckExcel; owner = null; };
        Changed += ShowAll;
        Appearance.Changed += SetColors;
        List.CommandBindings.Add(new(ApplicationCommands.Copy, CopyRows, (_, e) => e.CanExecute = shown.Count > 0));
        AcceptDrops();
        ShowAll();
        if (CompareSettings.Current.CustomerList is { Length: > 0 } known && File.Exists(known)) _ = Read([known], ListKind.Customers);
    }

    /// <summary>Windows has no blue for text that is the same with every accent color.</summary>
    private void SetColors() => Resources["TermBrush"] = Appearance.Solid(Appearance.Parse(Appearance.IsDark ? "#6CB8FF" : "#1D5FD0"));

    /// <summary>In a small window, the results need the room more than the title.</summary>
    private void FitHeading() => Heading.Visibility = ActualHeight < (results is null ? 430 : 680) ? Visibility.Collapsed : Visibility.Visible;

    // ---- Files

    private void AcceptDrops()
    {
        AllowDrop = true;
        PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = isReading ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        };
        PreviewDrop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            await Read(paths);
        };
    }

    private async Task Choose(ListKind kind)
    {
        var dialog = new OpenFileDialog
        {
            Title = kind == ListKind.Customers ? T("Choose the customer list") : F($"Choose the list from {DataList.NameOf(kind)}"), Filter = T("Excel and CSV|*.xlsx;*.xlsm;*.csv"),
            InitialDirectory = lists.FirstOrDefault(l => l is not null) is { } other ? Path.GetDirectoryName(other.Path) : "",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Read([dialog.FileName], kind);
    }

    private async void ReadAgain(object sender, RoutedEventArgs e) => await Read([.. lists.OfType<DataList>().Select(l => l.Path)]);

    /// <summary>Opens files in any order. Each is recognized by its columns, so it can't end up in the wrong place.</summary>
    internal async Task Read(IReadOnlyList<string> paths, ListKind? wanted = null)
    {
        if (isReading || paths.Count == 0) return;
        (isReading, problem) = (true, () => "");
        ShowAll();
        try
        {
            var read = await Task.Run(() => paths.Select((string Path, DataList? List, Func<string>? Problem) (path) =>
            {
                try { return (path, DataList.Read(path, wanted), null); }
                catch (InvalidDataException error) { return (path, null, () => Show(error.Message)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return (path, null, () => F($"The file can't be opened. {error.Message}")); }
            }).ToList());
            var bad = read.Where(r => r.Problem is not null).ToList();
            foreach (var group in read.Select(r => r.List).OfType<DataList>().GroupBy(l => l.Kind).OrderBy(g => g.Key))
            {
                var list = group.First();
                if (group.Count() > 1)
                {
                    // Taking one of them would be a guess.
                    bad.AddRange(group.Select(l => ((string, DataList?, Func<string>?))(l.Path, null, () => F($"There are several files for \"{DataList.NameOf(l.Kind)}\". Please open only one."))));
                    continue;
                }
                if (list.Kind != ListKind.Customers && lists[(int)ListKind.Customers] is null) bad.Add((list.Path, null, () => T("Open the customer list first")));
                else lists[(int)list.Kind] = list;
                if (list.Kind == ListKind.Customers && CompareSettings.Current.CustomerList != list.Path)
                {
                    CompareSettings.Current.CustomerList = list.Path;
                    AppSettings.Current.SaveSoon();
                }
            }
            problem = () => string.Join("\n", bad.Select(b => $"{Path.GetFileName(b.Path)}: {b.Problem!()}"));
            if (lists is [{ } customers, { } coupa, { } fast])
            {
                results = await Task.Run(() => Comparison.Run(customers.Customers, coupa.Invoices, fast.Entries));
                filters[0].IsChecked = true;
            }
        }
        finally
        {
            isReading = false;
            ShowAll();
        }
    }

    // ---- Result

    /// <summary>Also after the language changed.</summary>
    private void ShowAll()
    {
        var hasCustomers = lists[(int)ListKind.Customers] is not null;
        foreach (var (card, kind) in new[] { (CustomersCard, ListKind.Customers), (CoupaCard, ListKind.Coupa), (FastCard, ListKind.Fast) })
            card.Show(kind, lists[(int)kind], kind == ListKind.Customers || hasCustomers, isReading);
        ShowProblem();
        (InvoiceColumn.Header, SupplierColumn.Header, ResultColumn.Header) = (T("Invoice"), T("Supplier"), T("Result"));
        Summary.Visibility = results is null ? Visibility.Collapsed : Visibility.Visible;
        AgainButton.IsEnabled = !isReading;
        FitHeading();
        if (results is not null) ShowSummary(results);
        DoubtCard.Visibility = results is not null && DoubtText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowRows();
    }

    private void ShowProblem()
    {
        Problem.Text = problem();
        Problem.Visibility = Problem.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowSummary(List<Result> all)
    {
        var customers = lists[(int)ListKind.Customers]!.Customers;
        var begins = Comparison.Begins(lists[(int)ListKind.Fast]!.Entries);
        rows = [.. all.Select(r => new ResultRow(r, customers, begins))];
        foreach (var (filter, kind) in filters.Zip(Kinds))
        {
            var count = rows.Count(r => kind.Verdicts.Contains(r.Verdict));
            (filter.Content, filter.Tag) = (T(kind.Title), $"{count:N0}");
            filter.IsEnabled = count > 0 || kind == Kinds[0];
            System.Windows.Automation.AutomationProperties.SetName(filter, $"{T(kind.Title)} {count:N0}");
        }
        filters[^1].ToolTip = T("In Fast without coming from Coupa, such as expense claims, and invoices that Coupa hasn't approved");
        var (toCheck, matching, invoices) = (rows.Count(r => Kinds[0].Verdicts.Contains(r.Verdict)), rows.Count(r => r.Verdict == Verdict.Same), all.Count(r => r.Coupa is not null));
        var (inFast, coupaDays, fastDays) = (all.Count(r => r is { Coupa: not null, Fast.Count: > 0 }), Values.Days(lists[(int)ListKind.Coupa]!.Period), Values.Days(lists[(int)ListKind.Fast]!.Period));
        var unknown = all.Where(r => r.Coupa is not null && !customers.Knows(r.Coupa.Supplier)).Select(r => r.Coupa!.Supplier.ToUpperInvariant()).Distinct().Count();
        DoubtText.Text = Comparison.Doubt(customers, all) switch
        {
            Doubt.OtherPeriod => F($"Only {inFast:N0} of {invoices:N0} invoices from Coupa are in Fast. Are both files from the same period? Coupa: {coupaDays}. Fast: {fastDays}."),
            Doubt.OtherCustomers => F($"The customer list doesn't have {unknown:N0} suppliers from Coupa. Is it the current one?"),
            _ => "",
        };
        SummaryTitle.Text = toCheck switch { 0 => T("Everything matches"), 1 => T("1 invoice to check"), _ => F($"{toCheck:N0} invoices to check") };
        SummaryRemark.Text = F($"{matching:N0} of {invoices:N0} invoices from Coupa match Fast");
        SummaryMark.Text = toCheck == 0 ? "\uE930" : "\uE7BA";
        SummaryMark.SetResourceReference(TextBlock.ForegroundProperty, toCheck == 0 ? "AccentBrush" : rows.Any(r => r.Verdict == Verdict.Different) ? "SystemFillColorCriticalBrush" : "SystemFillColorCautionBrush");
    }

    private void ShowRows()
    {
        var chosen = Array.FindIndex(filters, f => f.IsChecked == true) is >= 0 and var at ? Kinds[at] : Kinds[0];
        shown = results is null ? [] : [.. rows.Where(r => chosen.Verdicts.Contains(r.Verdict) && Values.HasAll(r.Search, words))];
        // The list sorts by itself, and keeps doing so with other rows.
        var sorted = List.Items.SortDescriptions.ToList();
        var column = List.Columns.FirstOrDefault(c => c.SortDirection is not null);
        var direction = column?.SortDirection;
        List.ItemsSource = shown;
        foreach (var order in sorted) List.Items.SortDescriptions.Add(order);
        if (column is not null) column.SortDirection = direction;
        List.Visibility = shown.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        Empty.Visibility = shown.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        CopyButton.IsEnabled = shown.Count > 0;
        (EmptyTitle.Text, EmptyRemark.Text) = results is not null ? (words.Length > 0 ? T("Nothing found") : chosen == Kinds[0] ? T("Everything matches") : T("Nothing here"), "")
            : isReading ? (T("Reading…"), "")
            : lists[(int)ListKind.Customers] is null ? (T("Open the customer list first"), T("It tells which supplier in Coupa is which customer in Fast. You can also drop all three files here. Nothing leaves this PC."))
            : (lists[1] is null && lists[2] is null ? T("Now open the lists from Coupa and Fast") : F($"Now open the list from {(lists[1] is null ? "Coupa" : "Fast")}"), T("The result appears here as soon as both are open."));
        SelectionMoved();
    }

    private List<ResultRow> Chosen => List.SelectedItems.Count > 1 ? [.. List.Items.OfType<ResultRow>().Where(List.SelectedItems.Contains)] : [.. List.Items.OfType<ResultRow>()];

    private void SelectionMoved(object? sender = null, SelectionChangedEventArgs? e = null)
    {
        var counted = Chosen;
        var sums = counted.GroupBy(r => r.Currency).OrderBy(g => g.Key != "VND").Select(g => $"{Values.Money(g.Sum(r => r.Total))} {g.Key}".TrimEnd());
        Message.Text = counted.Count == 0 ? "" : $"{(List.SelectedItems.Count > 1 ? F($"{counted.Count:N0} selected") : F($"{counted.Count:N0} invoices"))}  ·  {string.Join(" + ", sums)}";
    }

    // ---- Excel

    private async void LinkPressed(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkContentElement)?.DataContext is ResultRow row) await ShowInExcel(row);
    }

    private async void RowPressed(object sender, MouseButtonEventArgs e)
    {
        // Not for a double-click on a title or the scroll bar.
        for (var at = e.OriginalSource as DependencyObject; at is Visual; at = VisualTreeHelper.GetParent(at))
            if (at is DataGridRow { Item: ResultRow row }) { await ShowInExcel(row); return; }
    }

    private bool isInExcel;

    private async Task ShowInExcel(ResultRow row)
    {
        if (lists is not [_, { } coupa, { } fast]) return;
        // Stays marked, so the place in the list is easy to find again.
        List.SelectedItem = row;
        await UseExcel(T("Opening Excel…"), () => ExcelRows.ShowAsync(row.ExcelPlaces(coupa, fast), new WindowInteropHelper(Window.GetWindow(this)!).Handle));
    }

    private async void CloseExcel(object sender, RoutedEventArgs e) => await UseExcel(T("Closing the Excel files…"), ExcelRows.CloseAsync);

    private void CheckExcel(object? sender = null, EventArgs? e = null) => CloseButton.IsEnabled = !isInExcel && ExcelRows.HasOpened;

    private async Task UseExcel(string message, Func<Task<string>> work)
    {
        if (isInExcel) return;
        isInExcel = true;
        CheckExcel();
        problem = () => "";
        ShowProblem();
        Message.Text = message;
        try
        {
            var remark = await work();
            SelectionMoved();
            if (remark.Length == 0) return;
            // Excel may be above this window now.
            problem = () => remark;
            ShowProblem();
            Window.GetWindow(this)?.Activate();
        }
        finally
        {
            isInExcel = false;
            CheckExcel();
        }
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        words = Values.Fold(Search.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        typing.Stop();
        typing.Start();
    }

    /// <summary>The selected rows, or all that are shown.</summary>
    private void CopyRows(object sender, RoutedEventArgs e)
    {
        var copied = Chosen;
        try
        {
            Clipboard.SetText(Table(copied));
            Message.Text = F($"{copied.Count:N0} rows copied");
        }
        catch (ExternalException) { Message.Text = T("The clipboard is in use. Please try again."); }
    }

    internal static string Table(IEnumerable<ResultRow> rows) => Values.Table(rows.Select(r => r.CopyCells).Prepend(ResultRow.CopyTitles));
}

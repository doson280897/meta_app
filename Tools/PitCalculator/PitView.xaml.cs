using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Tooliko.Core;
using Tooliko.Tables;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.PitCalculator;

/// <summary>One file with payment requests, and right after that the tax. More files only check it.</summary>
public partial class PitView : UserControl
{
    private static readonly (string Title, Func<PitRow, bool> Shows, string Brush)[] Kinds =
    [
        ("All payments", _ => true, "TextFillColorPrimaryBrush"),
        ("With tax", r => r.HasTax, "AccentBrush"),
        ("Without tax", r => r.Counts && !r.HasTax, "MutedBrush"),
        ("To check", r => r.Level >= PitLevel.Check, "SystemFillColorCautionBrush"),
        ("Not counted", r => !r.Counts, "MutedBrush"),
    ];

    private readonly DispatcherTimer typing = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly PitSettings settings = PitSettings.Current;
    private readonly Dictionary<PitKind, PitList> lists = [];
    private readonly Dictionary<PitKind, Button> chips = [];
    private readonly RadioButton[] filters;
    private PitResult? result;
    private List<PitRow> inMonth = [], shown = [];
    private DateTime? month;
    private string[] words = [];
    private Func<string> problem = () => "";
    private string? saved;
    private bool isReading, isFilling, isInExcel;

    public PitView()
    {
        InitializeComponent();
        SetColors();
        filters = [.. Kinds.Select(kind =>
        {
            var filter = new RadioButton { Style = (Style)Resources["Filter"], GroupName = "Pit" };
            filter.SetResourceReference(BorderBrushProperty, kind.Brush);
            filter.Checked += (_, _) => ShowRows();
            Filters.Children.Add(filter);
            return filter;
        })];
        foreach (var kind in new[] { PitKind.People, PitKind.Invoices, PitKind.Payments, PitKind.Ledger })
        {
            var chip = chips[kind] = new Button { Style = (Style)Resources["Chip"] };
            chip.Click += async (_, _) => await PressChip(kind);
            Chips.Children.Add(chip);
        }
        typing.Tick += (_, _) => { typing.Stop(); ShowRows(); };
        SizeChanged += (_, _) =>
        {
            FitHeading();
            SearchBar.Width = Math.Clamp(ActualWidth - 480, 150, 380);
        };
        // Below the button, with the same right edge. "Bottom" would depend on a setting of Windows for people who write with the left hand.
        SavedPopup.CustomPopupPlacementCallback = RulePopup.CustomPopupPlacementCallback = (popup, button, _) => [new(new(button.Width - popup.Width - 8 * VisualTreeHelper.GetDpi(this).DpiScaleX, button.Height), PopupPrimaryAxis.Horizontal)];
        // A click on the button while the popup is open closes it, instead of opening it again.
        RuleButton.Checked += (_, _) => OpenRule();
        RulePopup.Closed += (_, _) => Dispatcher.BeginInvoke(() => RuleButton.IsChecked = false, DispatcherPriority.Input);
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
        Changed += Calculate;
        Appearance.Changed += SetColors;
        List.CommandBindings.Add(new(ApplicationCommands.Copy, CopyRows, (_, e) => e.CanExecute = shown.Count > 0));
        AcceptDrops();
        filters[0].IsChecked = true;
        Calculate();
    }

    private void SetColors()
    {
        // Windows has no blue for text that is the same with every accent color.
        Resources["RemarkBrush"] = Appearance.Solid(Appearance.Parse(Appearance.IsDark ? "#6CB8FF" : "#1D5FD0"));
        // What is checked has the color of the app, not the one of Windows.
        foreach (var state in new[] { "", "PointerOver", "Pressed" }) Resources["CheckBoxCheckBackgroundFillChecked" + state] = Resources["CheckBoxCheckBackgroundStrokeChecked" + state] = FindResource("AccentBrush");
        Resources["CheckBoxCheckGlyphForegroundChecked"] = FindResource("OnAccentBrush");
        foreach (var part in new[] { "OuterEllipseCheckedFill", "OuterEllipseCheckedStroke", "OuterEllipseCheckedStrokePointerOver", "CheckOuterEllipseCheckedFillPointerOver", "CheckOuterEllipseCheckedFillPressed", "CheckOuterEllipseCheckedStrokePressed" }) Resources["RadioButton" + part] = FindResource("AccentBrush");
        Resources["RadioButtonCheckGlyphFill"] = FindResource("OnAccentBrush");
    }

    /// <summary>In a small window, the results need the room more than the title.</summary>
    private void FitHeading() => Heading.Visibility = ActualHeight < (result is null ? 430 : 700) ? Visibility.Collapsed : Visibility.Visible;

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

    private async void OpenPressed(object sender, RoutedEventArgs e) => await Choose(PitKind.Requests);

    private async Task Choose(PitKind kind)
    {
        var dialog = new OpenFileDialog
        {
            Title = F($"Choose the list \"{PitList.NameOf(kind)}\""), Filter = T("Excel and CSV|*.xlsx;*.xlsm;*.csv"),
            InitialDirectory = lists.Values.FirstOrDefault() is { } other ? Path.GetDirectoryName(other.Path) : "",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await Read([dialog.FileName], kind);
    }

    /// <summary>Opens the first file at once. Later, a menu can also take it away.</summary>
    private async Task PressChip(PitKind kind)
    {
        var (list, isPeople) = (lists.GetValueOrDefault(kind), kind == PitKind.People);
        if (list is null && !(isPeople && settings.People.Count > 0)) { await Choose(kind); return; }
        var menu = new ContextMenu { PlacementTarget = chips[kind], Placement = PlacementMode.Bottom };
        AddTitle(menu, list is null ? F($"{settings.People.Count:N0} people") : Path.GetFileName(list.Path));
        AddItem(menu, T("Open another file") + "…", async () => await Choose(kind));
        AddItem(menu, isPeople ? T("Forget everybody") : T("Don't check with it"), () =>
        {
            if (isPeople) { settings.People.Clear(); AppSettings.Current.SaveSoon(); }
            else lists.Remove(kind);
            Calculate();
        });
        menu.IsOpen = true;
    }

    private static void AddTitle(ContextMenu menu, string text)
    {
        menu.Items.Add(new MenuItem { Header = new TextBlock { Text = text }, IsEnabled = false });
        menu.Items.Add(new Separator());
    }

    private static MenuItem AddItem(ContextMenu menu, string text, Action action, bool isChosen = false)
    {
        var item = new MenuItem { Header = text, IsChecked = isChosen };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;
    }

    private async void ReadAgain(object sender, RoutedEventArgs e) => await Read([.. lists.Values.Select(l => l.Path).Distinct()], isAgain: true);

    /// <summary>Opens files in any order. Each list is recognized by its columns, so it can't end up in the wrong place.</summary>
    internal async Task Read(IReadOnlyList<string> paths, PitKind? wanted = null, bool isAgain = false)
    {
        if (isReading || paths.Count == 0) return;
        (isReading, problem) = (true, () => "");
        ShowFiles();
        ShowProblem();
        try
        {
            var read = await Task.Run(() => paths.Select((string Path, List<PitList> Lists, Func<string>? Problem) (path) =>
            {
                try { return (path, PitList.Read(path, wanted), null); }
                catch (InvalidDataException error) { return (path, [], () => Show(error.Message)); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return (path, [], () => F($"The file can't be opened. {error.Message}")); }
            }).ToList());
            var bad = read.Where(r => r.Problem is not null).Select(r => (r.Path, r.Problem!)).ToList();
            foreach (var group in read.SelectMany(r => r.Lists).GroupBy(l => l.Kind))
            {
                // A file with only this list is meant more than a workbook that has it too.
                var own = group.Where(l => !l.IsOneOfMany).ToList();
                if (own.Count > 1)
                {
                    // Taking one of them would be a guess.
                    bad.AddRange(own.Select(l => (l.Path, (Func<string>)(() => F($"There are several files for \"{PitList.NameOf(l.Kind)}\". Please open only one.")))));
                    continue;
                }
                var (list, now) = (own.FirstOrDefault() ?? group.First(), lists.GetValueOrDefault(group.Key));
                if (list.Kind == PitKind.People)
                {
                    // Reading again would undo what the user has decided since.
                    if (isAgain) continue;
                    foreach (var (code, type) in list.People) settings.SetType(code, type);
                    AppSettings.Current.SaveSoon();
                }
                else if (isAgain ? now?.Path == list.Path : wanted is not null || !list.IsOneOfMany || now is null or { IsOneOfMany: true }) lists[list.Kind] = list;
            }
            problem = () => string.Join("\n", bad.Select(b => $"{Path.GetFileName(b.Path)}: {b.Item2()}"));
        }
        finally
        {
            isReading = false;
            Calculate();
        }
    }

    // ---- Result

    /// <summary>Takes a few milliseconds, so it runs after every change, and also gives all texts in another language.</summary>
    private void Calculate()
    {
        result = lists.TryGetValue(PitKind.Requests, out var requests)
            ? PitResult.Run(requests, lists.GetValueOrDefault(PitKind.Invoices), lists.GetValueOrDefault(PitKind.Payments), lists.GetValueOrDefault(PitKind.Ledger), settings) : null;
        ShowFiles();
        ShowProblem();
        (NumberColumn.Header, PersonColumn.Header, AmountColumn.Header, TaxColumn.Header, PayColumn.Header, NotesColumn.Header) = (T("Request"), T("Person"), T("Requested"), T("Tax"), T("To pay"), T("Remarks"));
        Summary.Visibility = result is null ? Visibility.Collapsed : Visibility.Visible;
        RuleButton.Content = settings.ByMonth ? F($"{settings.Rate:0.##}% from {settings.Limit:#,##0} a month") : F($"{settings.Rate:0.##}% from {settings.Limit:#,##0} each time");
        FillMonths();
        FitHeading();
        ShowMonth();
    }

    private void ShowFiles()
    {
        var requests = lists.GetValueOrDefault(PitKind.Requests);
        Mark.Text = requests is null ? "\uE8A5" : "\uE73E";
        FileRemark.Text = isReading ? T("Reading…") : requests is null ? T("The list from Fast, as Excel file") : string.Join("  ·  ", new[] { Values.Days(requests.Period), Path.GetFileName(requests.Path) }.Where(t => t.Length > 0));
        FileRemark.ToolTip = requests?.Path;
        ShowGroups();
        OpenButton.SetResourceReference(StyleProperty, requests is null ? "PrimaryButton" : "SecondaryButton");
        OpenButton.Content = requests is null ? T("Open…") : "\uE8E5";
        if (requests is null) OpenButton.ClearValue(FontFamilyProperty);
        else OpenButton.SetResourceReference(FontFamilyProperty, "IconFont");
        OpenButton.ToolTip = requests is null ? null : T("Open another file");
        AutomationProperties.SetName(OpenButton, $"{T("Open…")} {T("Payment requests")}");
        OpenButton.IsEnabled = AgainButton.IsEnabled = !isReading;
        foreach (var (kind, chip) in chips)
        {
            var list = lists.GetValueOrDefault(kind);
            var (count, isOther) = (kind == PitKind.People ? settings.People.Count : list?.Count ?? 0, list is not null && result?.OtherPeriod.Contains(list) == true);
            chip.Content = count > 0 ? $"{PitList.NameOf(kind)}  ·  {count:N0}" : PitList.NameOf(kind);
            chip.Tag = isOther ? "\uE7BA" : count > 0 ? "\uE73E" : "\uE710";
            chip.SetResourceReference(BorderBrushProperty, isOther ? "SystemFillColorCautionBrush" : count > 0 ? "AccentBrush" : "MutedBrush");
            chip.ToolTip = list is not null ? $"{list.Path}\n{Values.Days(list.Period)}" : kind switch
            {
                PitKind.People => T("Who gets a gross and who a net amount. It is remembered."),
                PitKind.Invoices => T("Shows which requests are recorded, and whether the amount after tax is right"),
                PitKind.Payments => T("Shows which requests are paid, when, and whether the amount is right"),
                _ => T("Shows whether the tax in account 3335 is right"),
            };
            chip.IsEnabled = !isReading;
            AutomationProperties.SetName(chip, (string)chip.Content);
        }
        DoubtText.Text = result is null ? "" : string.Join("\n", result.OtherPeriod.Select(l => F($"{PitList.NameOf(l.Kind)} ({Values.Days(l.Period)}) has none of these requests, so it isn't used. Is it from the same period?")));
        DoubtCard.Visibility = DoubtText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private readonly Dictionary<string, ToggleButton> groups = [];

    private void ShowGroups()
    {
        var found = result?.Groups ?? [];
        // The buttons stay while the list is the same, and with them the place of the keyboard.
        if (!groups.Keys.Order().SequenceEqual(found.Select(g => g.Name).Order()))
        {
            groups.Clear();
            Groups.Children.Clear();
            foreach (var (name, _) in found)
            {
                var chip = groups[name] = new ToggleButton { Style = (Style)Resources["GroupChip"], Content = name };
                // Not Click, which screen readers don't cause.
                chip.Checked += (_, _) => ChooseGroup(name, true);
                chip.Unchecked += (_, _) => ChooseGroup(name, false);
                Groups.Children.Add(chip);
            }
        }
        foreach (var (name, count) in found)
        {
            var chip = groups[name];
            (chip.Tag, chip.IsChecked) = ($"{count:N0}", settings.Groups.Contains(name));
            var meaning = name switch { "CTV" => T("Freelancers"), "TTS" => T("Interns"), "NV" => T("Employees"), "TIENMAT" => T("Cash"), _ => name };
            chip.ToolTip = F($"{meaning}: click to calculate their tax or leave them out") + (name == "NV" ? "\n" + T("The salary of employees is usually taxed with progressive rates, and their requests can be expenses that they get back. Untick what isn't income.") : "");
            AutomationProperties.SetName(chip, $"{name} {count:N0}");
        }
    }

    private void ChooseGroup(string name, bool isChosen)
    {
        if (settings.Groups.Contains(name) == isChosen) return;
        Decide(() =>
        {
            settings.Groups.Remove(name);
            // Without anybody, there would be nothing to calculate.
            if (isChosen || !groups.Keys.Any(settings.Groups.Contains)) settings.Groups.Add(name);
        });
    }

    private void ShowProblem()
    {
        Problem.Text = problem();
        Problem.Visibility = Problem.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Begins with the newest month, and stays at the one that was chosen.</summary>
    private void FillMonths()
    {
        isFilling = true;
        var months = result?.Months ?? [];
        var chosen = Month.SelectedIndex > 0 || Month.Items.Count == 0 ? month : null;
        var wasAll = Month.Items.Count > 1 && Month.SelectedIndex == 0;
        Month.Items.Clear();
        Month.Items.Add(new ComboBoxItem { Content = T("All months") });
        foreach (var each in months) Month.Items.Add(new ComboBoxItem { Content = each.ToString("MM/yyyy", CultureInfo.InvariantCulture), Tag = each });
        var newest = result?.Rows.Where(r => r.Counts).Select(r => r.Month).OfType<DateTime>().DefaultIfEmpty(months.FirstOrDefault()).Max();
        month = wasAll || months.Count == 0 ? null : chosen is { } known && months.Contains(known) ? known : newest;
        Month.SelectedIndex = month is { } at ? months.ToList().IndexOf(at) + 1 : 0;
        isFilling = false;
    }

    private void MonthChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isFilling) return;
        month = (Month.SelectedItem as ComboBoxItem)?.Tag as DateTime?;
        ShowMonth();
    }

    private void ShowMonth()
    {
        inMonth = result is null ? [] : [.. result.Rows.Where(r => month is null || r.Month == month || r.Month is null).OrderBy(r => r.SortDay).ThenBy(r => r.Number, StringComparer.OrdinalIgnoreCase)];
        // Each has room for the number of all requests, so they stay in place when the numbers change.
        var most = $"{result?.Groups.Sum(g => g.Count) ?? 0:N0}";
        foreach (var (filter, kind) in filters.Zip(Kinds))
        {
            // WPF doesn't measure the parts of a control again when it is asked in between, so another one is measured.
            var sample = new RadioButton { Style = filter.Style, Content = T(kind.Title), Tag = most, Margin = new(0), FontFamily = FontFamily, UseLayoutRounding = UseLayoutRounding };
            sample.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            (filter.Content, filter.MinWidth) = (sample.Content, sample.DesiredSize.Width);
            var count = inMonth.Count(kind.Shows);
            filter.Tag = $"{count:N0}";
            filter.IsEnabled = count > 0 || kind == Kinds[0];
            AutomationProperties.SetName(filter, $"{T(kind.Title)} {count:N0}");
        }
        // The last one was just decided.
        if (filters.FirstOrDefault(f => f.IsChecked == true) is { IsEnabled: false }) filters[0].IsChecked = true;
        var counted = inMonth.Where(r => r.Counts).ToList();
        TaxTitle.Text = F($"Tax {settings.Rate:0.##}%");
        (IncomeSum.Text, TaxSum.Text, PaySum.Text) = (Values.Money(counted.Sum(r => r.Tax.Income)), Values.Money(counted.Sum(r => r.Tax.Tax)), Values.Money(counted.Sum(r => r.Tax.Pay)));
        CountText.Text = $"{F($"{counted.Select(r => r.Code.ToUpperInvariant()).Distinct().Count():N0} people")}\n{F($"{counted.Count:N0} payments")}";
        var news = inMonth.Where(r => r.Counts && r.IsNew).Select(r => r.Code.ToUpperInvariant()).Distinct().Count();
        NewPeopleButton.Visibility = news > 0 ? Visibility.Visible : Visibility.Collapsed;
        NewPeopleButton.Content = F($"All {news:N0} new people are Gross");
        SaveButton.IsEnabled = counted.Count > 0;
        ShowRows();
    }

    private void ShowRows()
    {
        var chosen = Array.FindIndex(filters, f => f.IsChecked == true) is >= 0 and var at ? Kinds[at] : Kinds[0];
        shown = [.. inMonth.Where(r => chosen.Shows(r) && Values.HasAll(r.Search, words))];
        // The list sorts by itself, and keeps doing so with other rows. It also stays where it is.
        var (sorted, place) = (List.Items.SortDescriptions.ToList(), Scroller?.VerticalOffset ?? 0);
        var selected = List.SelectedItems.OfType<PitRow>().Select(r => r.Number).ToHashSet();
        var column = List.Columns.FirstOrDefault(c => c.SortDirection is not null);
        var direction = column?.SortDirection;
        List.ItemsSource = shown;
        foreach (var order in sorted) List.Items.SortDescriptions.Add(order);
        if (column is not null) column.SortDirection = direction;
        foreach (var row in shown.Where(r => selected.Contains(r.Number))) List.SelectedItems.Add(row);
        Scroller?.ScrollToVerticalOffset(place);
        List.Visibility = shown.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        Empty.Visibility = shown.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        CopyButton.IsEnabled = shown.Count > 0;
        (EmptyTitle.Text, EmptyRemark.Text) = result?.Rows.Exists(r => r.HasRequest) == false ? (F($"This file has no requests of {string.Join(", ", settings.Groups)}"), T("Choose others above, below the name of the file."))
            : result is not null ? (words.Length > 0 ? T("Nothing found") : T("No payments here"), "")
            : isReading ? (T("Reading…"), "")
            : (T("Open the payment requests from Fast"), T("You can also drop all files here, even the workbook of an earlier month: the tool finds the lists in it. Nothing leaves this PC."));
        SelectionMoved();
    }

    private ScrollViewer? scroller;
    private ScrollViewer? Scroller => scroller ??= FindScroller(List);
    private static ScrollViewer? FindScroller(DependencyObject at)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
            if (VisualTreeHelper.GetChild(at, i) is var child && (child as ScrollViewer ?? FindScroller(child)) is { } found) return found;
        return null;
    }

    private List<PitRow> Chosen => List.SelectedItems.Count > 1 ? [.. List.Items.OfType<PitRow>().Where(List.SelectedItems.Contains)] : [.. List.Items.OfType<PitRow>()];

    private void SelectionMoved(object? sender = null, SelectionChangedEventArgs? e = null)
    {
        var (chosen, isPart) = (Chosen, List.SelectedItems.Count > 1);
        var counted = chosen.Where(r => r.Counts).ToList();
        Message.Text = chosen.Count == 0 ? "" : $"{(isPart ? F($"{chosen.Count:N0} selected") : F($"{chosen.Count:N0} payments"))}  ·  {T("Income before tax")} {Values.Money(counted.Sum(r => r.Tax.Income))}  ·  {T("Tax withheld")} {Values.Money(counted.Sum(r => r.Tax.Tax))}  ·  {T("To pay")} {Values.Money(counted.Sum(r => r.Tax.Pay))}";
    }

    // ---- Decisions

    private static PitRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as PitRow;

    private void CountChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { IsChecked: var counts } || RowOf(sender) is not { } row || row.Counts == counts) return;
        // With several rows selected, one click is for all of them.
        var chosen = List.SelectedItems.Count > 1 && List.SelectedItems.Contains(row) ? List.SelectedItems.OfType<PitRow>().Where(r => r.HasRequest).Select(r => r.Number).ToHashSet() : [row.Number];
        // What it would be without a decision isn't kept as one.
        foreach (var number in chosen) settings.Counted.Remove(number);
        Calculate();
        Decide(() =>
        {
            foreach (var other in result!.Rows.Where(r => r.HasRequest && r.Counts != counts && chosen.Contains(r.Number))) settings.Counted[other.Number] = counts == true;
        });
    }

    private void TypePressed(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || RowOf(sender) is not { } row) return;
        var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
        AddTitle(menu, row.Name);
        var (person, payment) = (settings.TypeOf(row.Code), settings.Payments.GetValueOrDefault(row.Number));
        foreach (var type in new[] { "Gross", "Net" }) AddItem(menu, F($"Always {type}"), () => Decide(() => { settings.SetType(row.Code, type); settings.Payments.Remove(row.Number); }), payment is null && person == type);
        foreach (var type in new[] { "Gross", "Net" }) AddItem(menu, F($"Only this payment is {type}"), () => Decide(() => settings.Payments[row.Number] = type), payment == type);
        menu.IsOpen = true;
    }

    private void TakeNewAsGross(object sender, RoutedEventArgs e) => Decide(() =>
    {
        foreach (var row in inMonth.Where(r => r.Counts && r.IsNew)) settings.SetType(row.Code, "Gross");
    });

    private void Decide(Action change)
    {
        change();
        AppSettings.Current.SaveSoon();
        Calculate();
    }

    private void OpenRule()
    {
        (RateBox.Text, LimitBox.Text) = (settings.Rate.ToString("0.##"), Values.Money(settings.Limit));
        (settings.ByMonth ? ByMonth : ByPayment).IsChecked = true;
        RulePopup.IsOpen = true;
        RateBox.Focus();
        RateBox.SelectAll();
    }

    private void RuleKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        if (e.Key == Key.Escape) OpenRule();
        RulePopup.IsOpen = false;
        e.Handled = true;
    }

    private void UseUsual(object sender, RoutedEventArgs e)
    {
        (RateBox.Text, LimitBox.Text, ByMonth.IsChecked) = (PitSettings.UsualRate.ToString("0.##"), Values.Money(PitSettings.UsualLimit), true);
        RulePopup.IsOpen = false;
    }

    /// <summary>A value that makes no sense stays as it was.</summary>
    private void RuleClosed(object? sender, EventArgs e) => Decide(() =>
    {
        if (Values.Amount(RateBox.Text) is >= 0 and < 100 and var rate) settings.Rate = rate;
        if (Values.Amount(LimitBox.Text) is >= 0 and var limit) settings.Limit = limit;
        settings.ByMonth = ByMonth.IsChecked == true;
    });

    // ---- Excel

    private async void LinkPressed(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkContentElement { DataContext: PitLink link } at) return;
        for (var parent = LogicalTreeHelper.GetParent(at); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is DataGridRow { Item: PitRow row }) { List.SelectedItem = row; break; }
        await ShowInExcel(link);
    }

    private async void RowPressed(object sender, MouseButtonEventArgs e)
    {
        // Not for a double-click on a title, the scroll bar, or a button.
        for (var at = e.OriginalSource as DependencyObject; at is Visual and not ButtonBase; at = VisualTreeHelper.GetParent(at))
            if (at is DataGridRow { Item: PitRow row }) { await ShowInExcel(row.Links[0]); return; }
    }

    private Task ShowInExcel(PitLink link) => UseExcel(T("Opening Excel…"), () => ExcelRows.ShowAsync([link.Place], new WindowInteropHelper(Window.GetWindow(this)!).Handle));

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
            Clipboard.SetText(Values.Table(copied.Select(r => r.CopyCells).Prepend(PitRow.CopyTitles)));
            Message.Text = F($"{copied.Count:N0} rows copied");
        }
        catch (ExternalException) { Message.Text = T("The clipboard is in use. Please try again."); }
    }

    /// <summary>The whole month, whatever the list shows now.</summary>
    private async void SaveExcel(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog
        {
            Title = T("Save as Excel…"), Filter = "Excel|*.xlsx", FileName = $"Thue TNCN{(month is { } known ? $" {known.ToString("MM.yyyy", CultureInfo.InvariantCulture)}" : "")}.xlsx",
            InitialDirectory = lists.GetValueOrDefault(PitKind.Requests) is { } requests ? Path.GetDirectoryName(requests.Path) : "",
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        SaveButton.IsEnabled = false;
        problem = () => "";
        try
        {
            // It must not replace a file that is read here.
            if (lists.Values.Any(l => l.Path.Equals(dialog.FileName, StringComparison.OrdinalIgnoreCase))) problem = () => T("This is one of the files that were opened here. Please choose another name.");
            else
            {
                var sheets = PitSheets.Create(inMonth, settings, month);
                await Task.Run(() => ExcelFile.Save(dialog.FileName, sheets));
                saved = dialog.FileName;
                (SavedName.Text, SavedName.ToolTip, ShowSaved.ToolTip) = (F($"Saved {Path.GetFileName(saved)}"), saved, saved);
                ShowSaved.Visibility = Visibility.Visible;
                SavedPopup.IsOpen = true;
                _ = Dispatcher.BeginInvoke(() => OpenSavedButton.Focus(), DispatcherPriority.Input);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            problem = () => F($"The file wasn't saved. If it is open in Excel, close it there first. {error.Message}");
        }
        SaveButton.IsEnabled = inMonth.Exists(r => r.Counts);
        ShowProblem();
    }

    private void SavedKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        SavedPopup.IsOpen = false;
        e.Handled = true;
    }

    private void OpenSaved(object sender, RoutedEventArgs e) => UseSaved(AppInfo.Open);
    private void OpenSavedFolder(object sender, RoutedEventArgs e) => UseSaved(path => Process.Start("explorer.exe", $"/select,\"{path}\"")?.Dispose());

    private void UseSaved(Action<string> use)
    {
        SavedPopup.IsOpen = false;
        problem = () => "";
        if (!File.Exists(saved))
        {
            var name = Path.GetFileName(saved);
            problem = () => F($"{name} isn't there any more.");
        }
        else
        {
            try { use(saved); }
            catch (Win32Exception error) { problem = () => F($"The file can't be opened. {error.Message}"); }
        }
        ShowProblem();
    }
}

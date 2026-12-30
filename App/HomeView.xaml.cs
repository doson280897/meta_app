using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko;

/// <summary>The main page: every tool, by group, with a search and a filter.</summary>
public partial class HomeView : UserControl
{
    private sealed record Header(ToolGroup Group, int Count)
    {
        public string Title => T(Group.Title);
    }

    /// <summary>What a card shows. It outlives the card, so a search doesn't clear the status.</summary>
    private sealed class CardData(Tool tool) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public Tool Tool => tool;
        /// <summary>The live line, or what the tool is for.</summary>
        public string Line => Status.Length > 0 ? Status : T(tool.Description);
        public string Title => T(tool.Title);
        public bool Live => tool.Status is not null;
        public string Status
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                PropertyChanged?.Invoke(this, new(nameof(Line)));
            }
        } = "";
        public bool IsPinned => AppSettings.Current.PinnedTools.Contains(tool.Title);
        public void PinChanged() => PropertyChanged?.Invoke(this, new(nameof(IsPinned)));
    }

    private readonly Dictionary<Tool, CardData> data = ToolCatalog.Tools.ToDictionary(t => t, t => new CardData(t));
    private readonly DispatcherTimer statusTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };

    private ToolGroup? type; // Null shows all types.
    private int columns = 3;
    /// <summary>A group shows this many tools. The rest is one click away, so no group pushes the others out of sight.</summary>
    private const int MostRows = 5;

    public HomeView()
    {
        InitializeComponent();
        AddType(null, "All", ToolCatalog.Tools.Count);
        foreach (var group in ToolCatalog.Groups) AddType(group, group.Title, ToolCatalog.Tools.Count(t => t.Group == group));
        Search.TextChanged += (_, _) =>
        {
            SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowTools();
        };
        SizeChanged += (_, e) =>
        {
            // On a narrow page, the search goes below the title.
            var narrow = e.NewSize.Width < 560;
            DockPanel.SetDock(SearchBox, narrow ? Dock.Bottom : Dock.Right);
            SearchBox.Width = narrow ? double.NaN : 340;
            // In a small window the tools need the room more than the title.
            Heading.Visibility = narrow && e.NewSize.Height < 480 ? Visibility.Collapsed : Visibility.Visible;
            SearchBox.Margin = new Thickness(0, narrow && Heading.Visibility == Visibility.Visible ? 12 : 0, 0, 0);
            // One line that scrolls, instead of several lines.
            TypeLine.HorizontalScrollBarVisibility = narrow ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
            var fit = Math.Clamp((int)(e.NewSize.Width / 240), 1, 6);
            if (fit == columns) return;
            columns = fit;
            ShowTools();
        };
        AppSettings.Replaced += ShowTools;
        Running.RoomChanged += room => Body.Margin = new Thickness(0, 0, -14, room); // So no tool stays behind the bubbles.
        Changed += () =>
        {
            foreach (var card in data.Values) card.Status = ""; // It comes again in the other language.
            UpdateGreeting(DateTime.Now);
            var place = Body.VerticalOffset;
            ShowTools();
            Body.ScrollToVerticalOffset(place);
            if (statusTimer.IsEnabled) ShowStatus();
        };
        statusTimer.Tick += (_, _) => ShowStatus();
        Loaded += (_, _) => // Runs each time the page opens.
        {
            UpdateGreeting(DateTime.Now);
            statusTimer.Interval = TimeSpan.FromSeconds(1);
            statusTimer.Start();
            ShowQuick(); // The last tool is now a recent one.
            Appear();
            FocusSearch(); // So typing finds a tool at once.
        };
        Unloaded += (_, _) => statusTimer.Stop();
        ShowTools();
    }

    public void FocusSearch()
    {
        // The page may have been shown just now.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            Search.Focus();
            Search.SelectAll();
        });
    }

    /// <summary>Lets the cards rise into place, one after another.</summary>
    private void Appear()
    {
        if (!Effects.On) return;
        var cards = QuickTools.Children.Cast<UIElement>().Concat(Groups.Children.Cast<Panel>().SelectMany(c => c.Children.Cast<UIElement>())).Take(16);
        var i = 0;
        foreach (var card in cards)
        {
            var wait = TimeSpan.FromMilliseconds(45 * i++);
            var move = new TranslateTransform();
            card.RenderTransform = move;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = wait, FillBehavior = FillBehavior.Stop });
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(22, 0, TimeSpan.FromMilliseconds(380)) { BeginTime = wait, EasingFunction = ease });
        }
    }

    /// <summary>Asks the tools for their live line, only while someone can see it.</summary>
    private async void ShowStatus()
    {
        statusTimer.Interval = TimeSpan.FromSeconds(data.Values.All(d => d.Status.Length == 0) ? 1 : 3);
        if (Window.GetWindow(this) is not { WindowState: not WindowState.Minimized }) return;
        foreach (var card in data.Values.Where(d => d.Tool.Status is not null).ToList())
        {
            try { card.Status = await card.Tool.Status!(); }
            catch (Exception) { card.Status = ""; } // Only an extra. The tool itself reports its problems.
        }
    }

    private void UpdateGreeting(DateTime now)
    {
        Greeting.Text = now.Hour switch
        {
            >= 5 and < 12 => T("Good morning"),
            >= 12 and < 18 => T("Good afternoon"),
            _ => T("Good evening"),
        };
    }

    // ---- Search and filter

    private bool Filtering => type is not null || Search.Text.Trim().Length > 0;

    /// <summary>The best match first: names that begin with the text, then names that contain it, then the rest.</summary>
    private List<Tool> Matches()
    {
        var text = Search.Text.Trim();
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return [.. ToolCatalog.InOrder.Where(t => (type is null || t.Group == type) && words.All(w => Find($"{t.Title} {t.Description} {t.Group!.Title} {t.Keywords} {T(t.Title)} {T(t.Description)} {T(t.Group!.Title)}", w) >= 0))
            .OrderBy(t => words.Length == 0 ? 0 : Find(T(t.Title), text) switch { 0 => 0, > 0 => 1, _ => words.All(w => Find(T(t.Title), w) >= 0) ? 2 : 3 })];
    }

    private static int Find(string text, string part) => CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, part, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);

    private void AddType(ToolGroup? group, string title, int count)
    {
        var chip = new RadioButton { Style = (Style)Resources["Chip"], IsChecked = group is null };
        Set(chip, ContentProperty, () => $"{T(title)}  {count}");
        Set(chip, AutomationProperties.NameProperty, () => F($"Show {T(title)}"));
        chip.Checked += (_, _) =>
        {
            type = group;
            chip.BringIntoView();
            ShowTools();
        };
        Types.Children.Add(chip);
    }

    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) ShowEverything(sender, e);
        else if (e.Key == Key.Enter && Search.Text.Trim().Length > 0 && Matches() is [var first, ..]) Open(first);
        else if (e.Key == Key.Down) Search.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        else return;
        e.Handled = true;
    }

    private void ScrollTypes(object sender, MouseWheelEventArgs e)
    {
        if (TypeLine.ScrollableWidth <= 0) return;
        TypeLine.ScrollToHorizontalOffset(TypeLine.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    private void ShowEverything(object sender, RoutedEventArgs e)
    {
        Search.Clear();
        ((RadioButton)Types.Children[0]).IsChecked = true;
    }

    // ---- Tools

    private void ShowTools()
    {
        Groups.Children.Clear();
        Groups.ColumnDefinitions.Clear();
        Results.Children.Clear();
        var matches = Matches();
        if (Filtering)
        {
            Results.Columns = columns;
            foreach (var tool in matches) Results.Children.Add(Row(tool, framed: true));
            // Enter opens this one.
            if (Search.Text.Trim().Length > 0 && matches.Count > 0) ((Button)((Grid)Results.Children[0]).Children[0]).Tag = "First";
        }
        else AddGroups(matches);
        Body.ScrollToTop();
        Nothing.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        NothingText.Text = Search.Text.Trim().Length > 0 ? F($"No tool found for “{Search.Text.Trim()}”") : T("No tools here yet");
        ShowQuick();
        ShowFoldButton();
    }

    /// <summary>Pinned tools, and with many tools also the recent ones, in one line.</summary>
    private void ShowQuick()
    {
        QuickTools.Children.Clear();
        var settings = AppSettings.Current;
        var byTitle = ToolCatalog.Tools.ToDictionary(t => t.Title);
        List<Tool> pinned = [.. settings.PinnedTools.Where(byTitle.ContainsKey).Select(t => byTitle[t])];
        // A few tools are all in sight anyway.
        var recent = ToolCatalog.Tools.Count <= 8 ? [] : settings.RecentTools.Where(byTitle.ContainsKey).Select(t => byTitle[t]).Except(pinned).Take(Math.Max(0, Math.Max(columns, 2) - pinned.Count)).ToList();
        Quick.Visibility = !Filtering && pinned.Count + recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        QuickTitle.Text = pinned.Count == 0 ? T("Recent") : recent.Count == 0 ? T("Pinned") : T("Pinned and recent");
        QuickTools.Columns = columns;
        foreach (var tool in pinned.Concat(recent)) QuickTools.Children.Add(Row(tool, framed: true));
    }

    /// <summary>Puts the groups side by side, each where there is most room.</summary>
    private void AddGroups(List<Tool> tools)
    {
        var groups = tools.GroupBy(t => t.Group!).ToList();
        var count = Math.Clamp(groups.Count, 1, columns);
        var heights = new double[count];
        for (var i = 0; i < count; i++)
        {
            Groups.ColumnDefinitions.Add(new ColumnDefinition());
            var stack = new StackPanel();
            Grid.SetColumn(stack, i);
            Groups.Children.Add(stack);
        }
        foreach (var group in groups)
        {
            var place = Array.IndexOf(heights, heights.Min());
            var rows = AppSettings.Current.ClosedGroups.Contains(group.Key.Title) ? 0 : Math.Min(group.Count(), MostRows + 1);
            heights[place] += 64 + rows * 54;
            ((StackPanel)Groups.Children[place]).Children.Add(GroupCard(group.Key, [.. group]));
        }
    }

    private Border GroupCard(ToolGroup group, List<Tool> tools)
    {
        var closed = AppSettings.Current.ClosedGroups;
        var rows = new StackPanel();
        foreach (var tool in tools.Take(tools.Count == MostRows + 1 ? tools.Count : MostRows)) rows.Children.Add(Row(tool, framed: false));
        if (tools.Count > MostRows + 1)
        {
            var more = new Button { Style = (Style)FindResource("QuietButton"), Content = F($"Show all {tools.Count}"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 4, 0, 2) };
            AutomationProperties.SetName(more, F($"Show all in {T(group.Title)}"));
            more.Click += (_, _) => ((RadioButton)Types.Children[ToolCatalog.Groups.ToList().IndexOf(group) + 1]).IsChecked = true;
            rows.Children.Add(more);
        }
        var header = new ToggleButton { Style = (Style)Resources["GroupHeader"], DataContext = new Header(group, tools.Count), IsChecked = !closed.Contains(group.Title) };
        AutomationProperties.SetName(header, T(group.Title));
        void Apply()
        {
            var open = header.IsChecked == true;
            rows.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            header.ToolTip = open ? T("Collapse") : T("Expand");
        }
        void Toggled(object sender, RoutedEventArgs e)
        {
            Apply();
            if (header.IsChecked == true) closed.Remove(group.Title);
            else closed.Add(group.Title);
            AppSettings.Current.SaveSoon();
            ShowFoldButton();
        }
        Apply();
        header.Checked += Toggled;
        header.Unchecked += Toggled;
        return new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(6), Margin = new Thickness(6, 0, 6, 12), Child = new StackPanel { Children = { header, rows } } };
    }

    private List<ToggleButton> Headers() =>
        [.. Groups.Children.Cast<Panel>().SelectMany(c => c.Children.OfType<Border>()).Select(b => (ToggleButton)((Panel)b.Child).Children[0])];

    private void FoldAll(object sender, RoutedEventArgs e)
    {
        var headers = Headers();
        var open = headers.All(h => h.IsChecked != true);
        foreach (var header in headers) header.IsChecked = open;
    }

    private void ShowFoldButton()
    {
        var headers = Headers();
        FoldButton.Content = headers.Count > 0 && headers.All(h => h.IsChecked != true) ? T("Expand all") : T("Collapse all");
        FoldButton.Visibility = headers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A tool with a button to pin it. Framed when it isn't on the card of a group.</summary>
    private Grid Row(Tool tool, bool framed)
    {
        var open = new Button { Style = (Style)Resources["ToolRow"], ContentTemplate = (DataTemplate)Resources["ToolContent"], Content = data[tool], ToolTip = T(tool.Description) };
        AutomationProperties.SetName(open, T(tool.Title));
        open.Click += (_, _) => Open(tool);
        var pin = new Button { Style = (Style)Resources["PinButton"], DataContext = data[tool], Content = data[tool].IsPinned ? "\uE735" : "\uE734", ToolTip = data[tool].IsPinned ? T("Unpin") : T("Pin to the top") };
        AutomationProperties.SetName(pin, $"{(data[tool].IsPinned ? T("Unpin") : T("Pin"))} {T(tool.Title)}");
        pin.Click += (_, _) =>
        {
            var pinned = AppSettings.Current.PinnedTools;
            if (!pinned.Remove(tool.Title)) pinned.Add(tool.Title);
            AppSettings.Current.SaveSoon();
            data[tool].PinChanged();
            var place = Body.VerticalOffset;
            ShowTools();
            Body.ScrollToVerticalOffset(place);
        };
        var row = new Grid { Children = { open, pin } };
        if (framed)
        {
            row.Margin = new Thickness(5, 0, 5, 10);
            row.Children.Insert(1, new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), IsHitTestVisible = false });
            ((Border)row.Children[1]).SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            ((Border)row.Children[1]).SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
            Panel.SetZIndex(row.Children[1], -1);
        }
        return row;
    }

    private void Open(Tool tool) => (Window.GetWindow(this) as MainWindow)?.OpenTool(tool);
}

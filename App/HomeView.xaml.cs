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

/// <summary>The main page: the tools on this PC, by group, with a search and a filter.</summary>
public partial class HomeView : UserControl
{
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

    private readonly Dictionary<Tool, CardData> data = [];
    private IReadOnlyList<HomeGroup> groups = [];
    private readonly DispatcherTimer statusTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };

    /// <summary>Which group the filter shows: one of the user, or the name of a type. Null shows all.</summary>
    private object? type;
    private int columns = 3;
    /// <summary>Whether the buttons beside the filter have names, or only symbols. The second is for the two ways to group.</summary>
    private (bool Buttons, bool Ways) names;
    /// <summary>A group shows this many tools. The rest is one click away, so no group pushes the others out of sight.</summary>
    private const int MostRows = 5;

    public HomeView()
    {
        InitializeComponent();
        ToolCatalog.Changed += ReadTools;
        ToolStore.Main.Changed += ShowEmpty;
        HomeGroups.Changed += ShowGroups;
        AutoButton.Checked += (_, _) => { if (HomeGroups.AreOwn) HomeGroups.UseOwn(false); };
        OwnButton.Checked += (_, _) => { if (!HomeGroups.AreOwn) HomeGroups.UseOwn(true); };
        LetDrop();
        NameButtons();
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
            // The filter needs the room more than the names of the buttons beside it.
            if ((e.NewSize.Width >= 900, e.NewSize.Width >= 560) is var named && named != names)
            {
                names = named;
                NameButtons();
            }
            var fit = Math.Clamp((int)(e.NewSize.Width / 240), 1, 6);
            if (fit == columns) return;
            columns = fit;
            ShowTools();
        };
        AppSettings.Replaced += ShowGroups;
        Running.RoomChanged += room => Body.Margin = new Thickness(0, 0, -14, room); // So no tool stays behind the bubbles.
        Changed += () =>
        {
            foreach (var card in data.Values) card.Status = ""; // It comes again in the other language.
            UpdateGreeting(DateTime.Now);
            NameButtons();
            ShowGroups();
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
        Unloaded += (_, _) =>
        {
            statusTimer.Stop();
            EndDrag();
        };
        ReadTools();
    }

    /// <summary>After a tool was added or removed.</summary>
    private void ReadTools()
    {
        foreach (var gone in data.Keys.Except(ToolCatalog.Tools).ToList()) data.Remove(gone);
        foreach (var tool in ToolCatalog.Tools) data.TryAdd(tool, new CardData(tool));
        ShowGroups();
    }

    /// <summary>After something about the groups changed. The page stays where it is.</summary>
    private void ShowGroups()
    {
        groups = HomeGroups.Read();
        if (type is not null && !groups.Any(g => Equals(KeyOf(g), type))) type = null;
        (AutoButton.IsChecked, OwnButton.IsChecked) = (!HomeGroups.AreOwn, HomeGroups.AreOwn);
        NewGroupButton.Visibility = HomeGroups.AreOwn ? Visibility.Visible : Visibility.Collapsed;
        ShowTypes();
        var place = Body.VerticalOffset;
        ShowTools();
        Body.ScrollToVerticalOffset(place);
        ShowEmpty();
    }

    private static object KeyOf(HomeGroup group) => (object?)group.Own ?? group.Type;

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
        return [.. groups.Where(g => type is null || Equals(KeyOf(g), type)).SelectMany(g => g.Tools.Select(t => (Tool: t, Group: g.Title)))
            .Where(p => p.Tool is var t && words.All(w => Find($"{t.Title} {t.Description} {t.Group!.Title} {p.Group} {t.Keywords} {T(t.Title)} {T(t.Description)} {T(t.Group!.Title)}", w) >= 0)).Select(p => p.Tool)
            .OrderBy(t => words.Length == 0 ? 0 : Find(T(t.Title), text) switch { 0 => 0, > 0 => 1, _ => words.All(w => Find(T(t.Title), w) >= 0) ? 2 : 3 })];
    }

    private static int Find(string text, string part) => CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, part, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace);

    private void ShowTypes()
    {
        Types.Children.Clear();
        AddType(null, () => T("All"), ToolCatalog.Tools.Count);
        foreach (var group in groups.Where(g => g.Tools.Count > 0)) AddType(KeyOf(group), () => group.Title, group.Tools.Count);
    }

    private void AddType(object? key, Func<string> title, int count)
    {
        var chip = new RadioButton { Style = (Style)Resources["Chip"], IsChecked = Equals(key, type), Content = $"{title()}  {count}", Tag = key };
        AutomationProperties.SetName(chip, F($"Show {title()}"));
        chip.Checked += (_, _) =>
        {
            type = key;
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
        EndDrag();
        shown.Clear();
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
        else AddGroups();
        Body.ScrollToTop();
        Nothing.Visibility = matches.Count == 0 && ToolCatalog.Tools.Count > 0 && Filtering ? Visibility.Visible : Visibility.Collapsed;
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

    /// <summary>Puts the groups side by side.</summary>
    private void AddGroups()
    {
        var count = Math.Clamp(groups.Count, 1, columns);
        var heights = new double[count];
        for (var i = 0; i < count; i++)
        {
            Groups.ColumnDefinitions.Add(new ColumnDefinition());
            var stack = new StackPanel();
            Grid.SetColumn(stack, i);
            Groups.Children.Add(stack);
        }
        for (var i = 0; i < groups.Count; i++)
        {
            // Each goes where there is most room. The user's own groups keep their column, so nothing jumps when a tool moves.
            var place = HomeGroups.AreOwn ? i % count : Array.IndexOf(heights, heights.Min());
            var rows = groups[i].Closed ? 0 : Math.Min(groups[i].Tools.Count, MostRows + 1);
            heights[place] += 64 + rows * 54;
            ((StackPanel)Groups.Children[place]).Children.Add(GroupCard(groups[i]));
        }
    }

    private Border GroupCard(HomeGroup group)
    {
        var tools = group.Tools;
        var rows = new StackPanel();
        // While moving tools, all of them have to be in sight.
        var most = HomeGroups.AreOwn || tools.Count == MostRows + 1 ? tools.Count : MostRows;
        foreach (var tool in tools.Take(most))
        {
            var row = Row(tool, framed: false);
            if (HomeGroups.AreOwn) LetDrag((FrameworkElement)row.Children[0], tool, null);
            rows.Children.Add(row);
        }
        if (tools.Count > most)
        {
            var more = new Button { Style = (Style)FindResource("QuietButton"), Content = F($"Show all {tools.Count}"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 4, 0, 2) };
            AutomationProperties.SetName(more, F($"Show all in {group.Title}"));
            more.Click += (_, _) => Types.Children.Cast<RadioButton>().First(c => Equals(c.Tag, KeyOf(group))).IsChecked = true;
            rows.Children.Add(more);
        }
        if (tools.Count == 0) rows.Children.Add(new TextBlock { Text = T("Drag tools here"), Style = (Style)FindResource("Muted"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new(0, 14, 0, 18) });
        var header = new ToggleButton { Style = (Style)Resources["GroupHeader"], DataContext = group, IsChecked = !group.Closed };
        AutomationProperties.SetName(header, group.Title);
        void Apply()
        {
            var open = header.IsChecked == true;
            rows.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            header.ToolTip = open ? T("Collapse") : T("Expand");
        }
        void Toggled(object sender, RoutedEventArgs e)
        {
            Apply();
            group.Closed = header.IsChecked != true;
            ShowFoldButton();
        }
        Apply();
        header.Checked += Toggled;
        header.Unchecked += Toggled;
        var top = new Grid { Children = { header } };
        if (group.Own is { } own)
        {
            LetDrag(header, null, own);
            var menu = GroupMenu(own);
            var more = new Button { Style = (Style)Resources["PinButton"], Content = "\uE712", Margin = new(0, 0, 28, 0), ToolTip = T("Change group"), ContextMenu = menu };
            AutomationProperties.SetName(more, F($"Change {group.Title}"));
            more.Click += (_, _) => (menu.PlacementTarget, menu.Placement, menu.IsOpen) = (more, PlacementMode.Bottom, true);
            header.ContextMenu = menu;
            top.Children.Add(more);
        }
        var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(6), Margin = new Thickness(6, 0, 6, 12), Child = new StackPanel { Children = { top, rows } } };
        shown.Add(new(group, card, rows));
        return card;
    }

    // ---- When there is nothing yet

    /// <summary>What the user had when all tools were part of the app.</summary>
    private static List<ToolItem> Used()
    {
        var titles = AppSettings.Current.RecentTools.Concat(AppSettings.Current.PinnedTools).ToHashSet();
        return [.. ToolStore.Main.Items.Where(i => !i.IsHere && !i.NeedsNewApp && i.Offered!.Tools.Any(t => titles.Contains(t.Title)))];
    }

    private void ShowEmpty()
    {
        var empty = ToolCatalog.Tools.Count == 0;
        Empty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        TypeBar.Visibility = SearchBox.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (!empty) return;
        var used = Used();
        var before = AppSettings.Current.RecentTools.Count > 0;
        EmptyTitle.Text = before ? T("Your tools are now separate") : T("Choose your tools");
        EmptyText.Text = !before ? T("Tooliko comes without tools, so you only download the ones you need.")
            : T("The app is smaller and each tool is updated by itself. Your settings and files are still here.") + (used.Count == 0 ? "" : "\n" + F($"You used: {string.Join(", ", used.Select(i => T(i.About.Title)))}"));
        UsedButton.Visibility = used.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        UsedButton.Content = F($"Download these · {Format.Bytes(ToolStore.Main.DownloadSize(used.Select(i => i.Offered!)))}");
        ChooseButton.Style = (Style)FindResource(used.Count > 0 ? "SecondaryButton" : "PrimaryButton");
        // Without the list, nothing can be offered here.
        if (before && used.Count == 0 && !asked) _ = Ask();
    }

    private bool asked;

    private async Task Ask()
    {
        asked = true;
        try { await ToolStore.Main.CheckAsync(); }
        catch (Exception e) when (UpdateWatch.IsExpected(e)) { } // The library tells what is wrong.
    }

    private void OpenLibrary(object sender, RoutedEventArgs e) => (Window.GetWindow(this) as MainWindow)?.OpenTool(ToolCatalog.Library);

    private void DownloadUsed(object sender, RoutedEventArgs e)
    {
        foreach (var item in Used()) _ = ToolStore.Main.DownloadAsync(item);
        OpenLibrary(sender, e); // That is where the progress is.
    }

    // ---- Collapsing

    private List<ToggleButton> Headers() =>
        [.. Groups.Children.Cast<Panel>().SelectMany(c => c.Children.OfType<Border>()).Select(b => (ToggleButton)((Panel)((Panel)b.Child).Children[0]).Children[0])];

    private void FoldAll(object sender, RoutedEventArgs e)
    {
        var headers = Headers();
        var open = headers.All(h => h.IsChecked != true);
        foreach (var header in headers) header.IsChecked = open;
    }

    private void NameButtons()
    {
        NewGroupButton.Content = names.Buttons ? T("New group") : IconOnly("\uE710");
        NewGroupButton.Tag = names.Buttons ? "\uE710" : null;
        (AutoButton.Content, OwnButton.Content) = names.Ways ? (T("Auto"), T("My groups")) : (null, null);
        ShowFoldButton();
    }

    private TextBlock IconOnly(string icon) => new() { Text = icon, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 13 };

    private void ShowFoldButton()
    {
        var headers = Headers();
        var (text, icon) = headers.Count > 0 && headers.All(h => h.IsChecked != true) ? (T("Expand all"), "\uE70D") : (T("Collapse all"), "\uE70E");
        FoldButton.Content = names.Buttons ? text : IconOnly(icon);
        FoldButton.ToolTip = names.Buttons ? null : text;
        AutomationProperties.SetName(FoldButton, text);
        FoldButton.Visibility = headers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A tool with a button to pin it. Framed when it isn't on the card of a group.</summary>
    private Grid Row(Tool tool, bool framed)
    {
        var open = new Button { Style = (Style)Resources["ToolRow"], ContentTemplate = (DataTemplate)Resources["ToolContent"], Content = data[tool], ToolTip = T(tool.Description) };
        AutomationProperties.SetName(open, T(tool.Title));
        open.Click += (_, _) => Open(tool);
        if (HomeGroups.AreOwn) open.ContextMenu = ToolMenu(tool);
        var pin = new Button { Style = (Style)Resources["PinButton"], DataContext = data[tool], Content = data[tool].IsPinned ? "\uE735" : "\uE734", ToolTip = data[tool].IsPinned ? T("Unpin") : T("Pin to the top") };
        AutomationProperties.SetName(pin, $"{(data[tool].IsPinned ? T("Unpin") : T("Pin"))} {T(tool.Title)}");
        pin.Click += (_, _) =>
        {
            var pinned = AppSettings.Current.PinnedTools;
            if (!pinned.Remove(tool.Title)) pinned.Add(tool.Title);
            AppSettings.Current.SaveSoon();
            data[tool].PinChanged();
            ShowGroups();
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

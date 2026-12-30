using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Tooliko.Core;

namespace Tooliko;

public partial class MainWindow : Window
{
    private readonly Dictionary<Tool, RadioButton> tabs = [];
    private readonly Dictionary<Tool, UserControl> views = [];
    private Tool? current;

    public MainWindow()
    {
        InitializeComponent();
        foreach (var page in ToolCatalog.AppPages)
        {
            var name = new TextBlock();
            Texts.Set(name, TextBlock.TextProperty, () => Texts.T(page.Title));
            var tab = new RadioButton { Tag = page.Icon, Style = (Style)FindResource("NavItem") };
            Texts.Set(tab, AutomationProperties.NameProperty, () => Texts.T(page.Title));
            tab.Content = page == ToolCatalog.Library ? new StackPanel { Orientation = Orientation.Horizontal, Children = { name, ToolUpdateCount() } } : name;
            tab.Checked += (_, _) => OpenTool(page);
            tabs.Add(page, tab);
            Tabs.Children.Add(tab);
        }
        ShowLanguage();
        EnglishButton.Checked += (_, _) => UseLanguage(Texts.English);
        VietnameseButton.Checked += (_, _) => UseLanguage(Texts.Vietnamese);
        Texts.Changed += ShowLanguage; // A backup can change it as well.
        VersionText.Text = $"Tooliko {AppInfo.Version}";
        UpdateWatch.Changed += ShowUpdate;
        ShowUpdate();
        Effects.Follow(this);
        // The picture begins below the usage panel, and the waves stay below the picture's middle.
        Status.SizeChanged += (_, e) => Picture.Margin = new Thickness(0, e.NewSize.Height, 0, 0);
        void FitWaves() => Waves.Height = SidePicture.Exists ? 190 : 300;
        SidePicture.Changed += FitWaves;
        FitWaves();
        Status.Measured += Waves.SetActivity;
        PreviewKeyDown += OpenByShortcut;
        FullScreen.Changed += ShowFullScreen;
        AppSettings.Current.MainWindow?.Restore(this);
        Closing += (_, _) => RememberPlace();
        OpenTool(ToolCatalog.Home);
    }

    /// <summary>How many tools have a newer version.</summary>
    private static Border ToolUpdateCount()
    {
        var count = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        count.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
        var badge = new Border { MinWidth = 20, Height = 20, CornerRadius = new(10), Padding = new(6, 0, 6, 1), Margin = new(10, 0, 0, 0), Child = count };
        badge.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        void Show()
        {
            var updates = ToolStore.Main.Updates.Count;
            count.Text = $"{updates}";
            badge.Visibility = updates > 0 ? Visibility.Visible : Visibility.Collapsed;
            Texts.Set(badge, AutomationProperties.NameProperty, () => updates == 1 ? Texts.T("1 update") : Texts.F($"{updates} updates"));
        }
        ToolStore.Main.Changed += Show;
        Show();
        return badge;
    }

    public void RememberPlace()
    {
        // A video in full screen isn't the place that the user chose.
        if (FullScreen.On || WindowPlace.Of(this) is not { } place || place == AppSettings.Current.MainWindow) return;
        AppSettings.Current.MainWindow = place;
        AppSettings.Current.SaveSoon();
    }

    /// <summary>When the app is started again while it is open.</summary>
    public void ComeForward()
    {
        if (WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(this);
        Activate();
    }

    public void OpenTool(Tool tool)
    {
        if (tool == current) return;
        FullScreen.Set(false);
        current = tool;
        if (tool.Group is not null)
        {
            var recent = AppSettings.Current.RecentTools;
            recent.Remove(tool.Title);
            recent.Insert(0, tool.Title);
            if (recent.Count > 12) recent.RemoveRange(12, recent.Count - 12);
            AppSettings.Current.SaveSoon();
        }
        // Only pages of the app itself have a tab. For everything else, none is selected.
        foreach (var (page, tab) in tabs) tab.IsChecked = page == tool;
        if (!views.TryGetValue(tool, out var view)) views[tool] = view = tool.Create();
        Show(view, tool);
    }

    private void Show(UserControl view, Tool tool)
    {
        var home = tool == ToolCatalog.Home;
        BackButton.Visibility = home ? Visibility.Collapsed : Visibility.Visible;
        Scroller.VerticalScrollBarVisibility = tool.FillsWindow ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        Host.Margin = PageMargin(tool);
        Host.MaxWidth = tool.FillsWindow ? double.PositiveInfinity : tool.PageWidth;
        Host.Content = view;
        Scroller.ScrollToTop();
        if (!Effects.On || tool.IsWebPage)
        {
            Host.BeginAnimation(OpacityProperty, null);
            Host.RenderTransform.BeginAnimation(TranslateTransform.YProperty, null);
            return;
        }

        var duration = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Host.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
        Host.RenderTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(14, 0, duration) { EasingFunction = ease });
    }

    private static Thickness PageMargin(Tool tool) => tool.IsWebPage ? new(14, 4, 14, 10) : new(36, tool == ToolCatalog.Home ? 30 : 10, 36, 4);

    private WindowState stateBefore;

    /// <summary>Only the page stays, without the frame of the window and over the taskbar.</summary>
    private void ShowFullScreen()
    {
        var on = FullScreen.On;
        var others = on ? Visibility.Collapsed : Visibility.Visible;
        Side.Visibility = Waves.Visibility = BottomBar.Visibility = BackButton.Visibility = others;
        Picture.Visibility = !on && SidePicture.Exists ? Visibility.Visible : Visibility.Collapsed;
        SideColumn.Width = new GridLength(on ? 0 : 232);
        PageArea.BorderThickness = on ? new(0) : new(1, 1, 0, 0);
        PageArea.CornerRadius = on ? new(0) : new(12, 0, 0, 0);
        Host.Margin = on ? new(0) : PageMargin(current!);
        if (on)
        {
            stateBefore = WindowState;
            // Windows leaves the taskbar visible unless the frame is gone before the window grows.
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
        }
        else
        {
            WindowState = WindowState.Normal;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = stateBefore;
        }
    }

    private void ShowLanguage() => (Texts.IsVietnamese ? VietnameseButton : EnglishButton).IsChecked = true;

    private static void UseLanguage(string language)
    {
        if (Texts.IsVietnamese == (language == Texts.Vietnamese)) return;
        AppSettings.Current.Language = language;
        AppSettings.Current.SaveSoon();
        Texts.Use(language);
    }

    /// <summary>The red dot says that there is a newer version.</summary>
    private void ShowUpdate()
    {
        UpdateDot.Visibility = UpdateWatch.Found is null ? Visibility.Collapsed : Visibility.Visible;
        Texts.Set(UpdateLabel, TextBlock.TextProperty, () => UpdateWatch.Found is { } found ? Texts.F($"Update to {found.Version}") : Texts.T("Check for updates"));
        Texts.Set(UpdateButton, AutomationProperties.NameProperty, () => UpdateWatch.Found is { } found ? Texts.F($"Update available: {found.Version}") : Texts.T("Check for updates"));
    }

    private void OpenUpdate(object sender, RoutedEventArgs e) => AppUpdateWindow.Open(this);

    private void GoHome(object sender, RoutedEventArgs e) => OpenTool(ToolCatalog.Home);

    /// <summary>Ctrl+1 to Ctrl+9 open tools in the order of the main page, Alt+Home goes there, and Ctrl+K searches.</summary>
    private void OpenByShortcut(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Home) OpenTool(ToolCatalog.Home);
        else if (Keyboard.Modifiers == ModifierKeys.Control && key == Key.K)
        {
            OpenTool(ToolCatalog.Home);
            ((HomeView)views[ToolCatalog.Home]).FocusSearch();
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && key is >= Key.D1 and <= Key.D9 && HomeGroups.InOrder is var tools && key - Key.D1 < tools.Count) OpenTool(tools[key - Key.D1]);
        else return;
        e.Handled = true;
    }
}

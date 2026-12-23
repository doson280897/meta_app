using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MetaApp.Core;

namespace MetaApp;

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
            var tab = new RadioButton { Tag = page.Icon, Style = (Style)FindResource("NavItem") };
            Texts.Set(tab, ContentProperty, () => Texts.T(page.Title));
            tab.Checked += (_, _) => OpenTool(page);
            tabs.Add(page, tab);
            Tabs.Children.Add(tab);
        }
        ShowLanguage();
        EnglishButton.Checked += (_, _) => UseLanguage(Texts.English);
        VietnameseButton.Checked += (_, _) => UseLanguage(Texts.Vietnamese);
        Texts.Changed += ShowLanguage; // A backup can change it as well.
        VersionText.Text = $"Meta App {AppInfo.Version}";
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
        OpenTool(ToolCatalog.Home);
    }

    public void OpenTool(Tool tool)
    {
        if (tool == current) return;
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
        Host.Margin = new Thickness(36, home ? 30 : 10, 36, 4);
        Host.MaxWidth = tool.FillsWindow ? double.PositiveInfinity : tool.PageWidth;
        Host.Content = view;
        Scroller.ScrollToTop();
        if (!Effects.On) return;

        var duration = TimeSpan.FromMilliseconds(220);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Host.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
        Host.RenderTransform.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(14, 0, duration) { EasingFunction = ease });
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
        else if (Keyboard.Modifiers == ModifierKeys.Control && key is >= Key.D1 and <= Key.D9 && key - Key.D1 < ToolCatalog.InOrder.Count)
            OpenTool(ToolCatalog.InOrder[key - Key.D1]);
        else return;
        e.Handled = true;
    }
}

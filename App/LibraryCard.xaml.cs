using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko;

/// <summary>One tool package in the library: its versions with what is new in them, and the button for what can be done with it now.</summary>
public partial class LibraryCard : UserControl
{
    private readonly ToolItem item;
    private const int FewVersions = 3;
    private Action? action;
    private bool showsAll;
    private string shownState = "";

    public LibraryCard(ToolItem item)
    {
        this.item = item;
        InitializeComponent();
        item.PropertyChanged += (_, _) => Show();
        Changed += () =>
        {
            shownState = "";
            Show();
        };
        Show();
    }

    private void Show()
    {
        if (item.Installed is null && item.Offered is null) return; // It is about to leave the page.
        var about = item.About;
        Icon.Text = about.Tools[0].Icon;
        Title.Text = T(about.Title);
        Number.Text = item.IsDevelopment ? T("development version") : (item.CanUpdate || item.CanSwitch) && item.Offered!.Version != about.Version ? $"{about.Version} → {item.Offered.Version}"
            : item.Kept is { } kept ? item.Installed is null ? kept : F($"{kept} · kept") : item.Versions.FirstOrDefault()?.Version == Wanted.Version ? F($"{Wanted.Version} · latest") : Wanted.Version;
        VersionButton.IsHitTestVisible = VersionButton.Focusable = item.Versions.Count > 0 && !item.IsDevelopment && item.Progress is null;
        NumberArrow.Visibility = VersionButton.IsHitTestVisible ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(VersionButton, F($"Version of {T(about.Title)}: {Number.Text}"));
        Line.Text = item.CanReplace ? F($"Now separate tools: {string.Join("  ·  ", item.Successors.Select(i => T(i.About.Title)))}") : about.Tools.Count == 1 ? T(about.Tools[0].Description) : string.Join("  ·  ", about.Tools.Select(t => T(t.Title)));
        var problem = item.Problem?.Invoke() ?? (item.IsTooOld ? T("It needs an update for this version of Tooliko.") : null);
        Problem.Text = problem ?? "";
        Problem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        Bar.Visibility = item.Progress is null ? Visibility.Collapsed : Visibility.Visible;
        Bar.Value = item.Progress ?? 0;

        string Size() => Format.Bytes(ToolStore.Main.DownloadSize(item.Offered!));
        if (item.Progress is { } part) Offer($"{Math.Floor(part * 100):N0}%", "Cancel", "\uE711", item.Cancel);
        else if (item.IsDevelopment) Offer("", null, "", null);
        else if (item.NeedsNewApp && (item.Installed is null || item.Offered!.Number > item.Installed.Number)) Offer(T("Needs a newer Tooliko"), "Update Tooliko", "\uE895", () => AppUpdateWindow.Open(Window.GetWindow(this)!));
        else if (item.CanReplace) Offer(Format.Bytes(ToolStore.Main.DownloadSize(item.Successors.Where(i => i.Installed is null).Select(i => i.Offered!))), "Update", "\uE896", Download, strong: true);
        else if (item.CanSwitch) Offer(Size(), "Switch version", "\uE8AB", Download, strong: true);
        else if (item.CanUpdate) Offer(Size(), "Update", "\uE896", Download, strong: true);
        else if (item.Installed is null) Offer(Size(), "Download", "\uE896", Download);
        else if (item.NeedsRestart) Offer(T("Ready after a restart"), null, "", null);
        else if (item.Module is { } module) Offer(item.Waiting is { } waiting ? F($"{waiting.Version} needs a newer Tooliko") : "", "Open", "\uE8A7", () => Open(module.Tools));
        else Offer("", null, "", null);
        RemoveButton.Visibility = item.Installed is null || item.Progress is not null ? Visibility.Collapsed : Visibility.Visible;
        NewsButton.Visibility = item.IsDevelopment ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(NewsButton, F($"What's new in {T(about.Title)}"));
        AutomationProperties.SetName(RemoveButton, F($"Remove {T(about.Title)}"));
        // This is called for every step of a download, and the versions only change with these.
        var state = $"{Wanted.Version} {item.Installed?.Version} {item.Kept} {item.Progress is null} {item.Versions.Count}";
        if (state == shownState) return;
        shownState = state;
        if (NewsPanel.Visibility == Visibility.Visible) ShowNews();
    }

    private void Offer(string state, string? button, string icon, Action? what, bool strong = false)
    {
        State.Text = state;
        action = what;
        MainButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        if (button is null) return;
        MainButton.Style = (Style)FindResource(strong ? "PrimaryButton" : "SecondaryButton");
        (MainButton.Content, MainButton.Tag) = (T(button), icon);
        AutomationProperties.SetName(MainButton, $"{T(button)} {T(item.About.Title)}");
    }

    /// <summary>Opens the tool, or asks which one when the package has several.</summary>
    private void Open(IReadOnlyList<Tool> tools)
    {
        void Go(Tool tool) => (Window.GetWindow(this) as MainWindow)?.OpenTool(tool);
        if (tools is [var only])
        {
            Go(only);
            return;
        }
        var menu = new ContextMenu { PlacementTarget = MainButton, Placement = PlacementMode.Bottom };
        foreach (var tool in tools)
        {
            var entry = new MenuItem { Header = T(tool.Title), Icon = new TextBlock { Text = tool.Icon, FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 14 } };
            entry.Click += (_, _) => Go(tool);
            menu.Items.Add(entry);
        }
        menu.IsOpen = true;
    }

    private void MainClicked(object sender, RoutedEventArgs e) => action?.Invoke();

    private async void Download() => await ToolStore.Main.DownloadAsync(item);

    private async void Remove(object sender, RoutedEventArgs e)
    {
        var name = T(item.About.Title);
        var owner = Window.GetWindow(this)!;
        if (item.Module?.Busy is { } busy)
        {
            MessageBox.Show(owner, busy, name, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (MessageBox.Show(owner, F($"Remove {name} from this PC? What you made with it and its settings stay, so you can download it again later."), T("Remove tool"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await ToolStore.Main.RemoveAsync(item);
    }

    /// <summary>The version that the user has or would get.</summary>
    private ToolPackage Wanted => item.CanUpdate || item.CanSwitch || item.Installed is null ? item.Offered! : item.About;

    private void ToggleNews(object sender, RoutedEventArgs e)
    {
        NewsPanel.Visibility = NewsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (NewsPanel.Visibility == Visibility.Visible) ShowNews();
    }

    private void ChooseVersion(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = VersionButton, Placement = PlacementMode.Bottom };
        void Add(string text, string about, string? version, bool isEnabled = true)
        {
            var entry = new MenuItem { Header = text, InputGestureText = about, IsEnabled = isEnabled, IsCheckable = true, IsChecked = item.Kept == version };
            entry.Click += (_, _) => Choose(version);
            menu.Items.Add(entry);
        }
        Add(T("Always the latest"), "", null);
        menu.Items.Add(new Separator());
        foreach (var version in item.Versions)
            Add(version.Version, version.Works ? $"{version.Published.ToLocalTime():d}" : version.Api > ToolApi.Newest ? T("Needs a newer Tooliko") : T("Too old for this Tooliko"), version.Version, version.Works);
        menu.IsOpen = true;
    }

    private void Choose(string? version)
    {
        ToolStore.Main.Choose(item, version);
        NewsPanel.Visibility = Visibility.Visible;
        ShowNews();
    }

    /// <summary>What is new in the versions, the newest first. The older ones only when the user wants to see them.</summary>
    private void ShowNews()
    {
        News.Children.Clear();
        List<ToolPackage> all = [.. item.Versions];
        if (item.Installed is { } own && all.All(v => v.Version != own.Version)) all.Add(own);
        var shown = all.Where((v, at) => showsAll || at < FewVersions || v.Version == Wanted.Version || v.Version == item.Installed?.Version).ToList();
        foreach (var version in shown)
        {
            var isWanted = version.Version == Wanted.Version;
            var row = new DockPanel { Margin = new(0, News.Children.Count == 0 ? 0 : 12, 0, 2), MinHeight = 30 };
            if (!isWanted && version.Works && item.Progress is null && item.Versions.Contains(version))
            {
                var choose = new Button { Content = T("Choose this version"), Style = (Style)FindResource("QuietButton") };
                AutomationProperties.SetName(choose, F($"Choose version {version.Version}"));
                // The newest one is what "always the latest" means now.
                choose.Click += (_, _) => Choose(version == item.Versions.FirstOrDefault(v => v.Works) ? null : version.Version);
                DockPanel.SetDock(choose, Dock.Right);
                row.Children.Add(choose);
            }
            var heading = new TextBlock { Style = (Style)FindResource("Body"), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
            heading.Inlines.Add(new Run(F($"What's new in version {version.Version}")) { FontWeight = FontWeights.SemiBold });
            var facts = new Run("   " + string.Join("  ·  ", new[]
            {
                $"{version.Published.ToLocalTime():d}",
                version.Version == item.Versions.FirstOrDefault()?.Version ? T("latest") : "",
                version.Version == item.Installed?.Version ? T("on this PC") : "",
                version.Works ? "" : version.Api > ToolApi.Newest ? T("Needs a newer Tooliko") : T("Too old for this Tooliko"),
            }.Where(f => f.Length > 0))) { FontSize = 12 };
            facts.SetResourceReference(TextElement.ForegroundProperty, "MutedBrush");
            heading.Inlines.Add(facts);
            row.Children.Add(heading);
            News.Children.Add(row);
            var notes = new StackPanel();
            Notes.Show(notes, version.Notes);
            News.Children.Add(notes);
        }
        if (shown.Count == all.Count) return;
        var more = new Button { Content = F($"Show all {all.Count} versions"), Style = (Style)FindResource("QuietButton"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new(-8, 8, 0, 0) };
        more.Click += (_, _) =>
        {
            showsAll = true;
            ShowNews();
        };
        News.Children.Add(more);
    }
}

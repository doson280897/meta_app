using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko;

/// <summary>One tool package in the library, with the button for what can be done with it now.</summary>
public partial class LibraryCard : UserControl
{
    private readonly ToolItem item;
    private Action? action;

    public LibraryCard(ToolItem item)
    {
        this.item = item;
        InitializeComponent();
        item.PropertyChanged += (_, _) => Show();
        Changed += () =>
        {
            Show();
            if (NewsPanel.Visibility == Visibility.Visible) ShowNews();
        };
        Show();
    }

    private ToolPackage ShownNews => item.Offered is { } offered && (item.CanUpdate || item.Installed is null) ? offered : item.About;

    private void Show()
    {
        if (item.Installed is null && item.Offered is null) return; // It is about to leave the page.
        var about = item.About;
        Icon.Text = about.Tools[0].Icon;
        Title.Text = T(about.Title);
        Number.Text = item.IsDevelopment ? T("development version") : item.CanUpdate && item.Offered!.Version != about.Version ? $"{about.Version} → {item.Offered.Version}" : about.Version;
        Line.Text = about.Tools.Count == 1 ? T(about.Tools[0].Description) : string.Join("  ·  ", about.Tools.Select(t => T(t.Title)));
        var problem = item.Problem?.Invoke() ?? (item.IsTooOld ? T("It needs an update for this version of Tooliko.") : null);
        Problem.Text = problem ?? "";
        Problem.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        Bar.Visibility = item.Progress is null ? Visibility.Collapsed : Visibility.Visible;
        Bar.Value = item.Progress ?? 0;

        string Size() => Format.Bytes(ToolStore.Main.DownloadSize(item.Offered!));
        if (item.Progress is { } part) Offer($"{Math.Floor(part * 100):N0}%", "Cancel", "\uE711", item.Cancel);
        else if (item.IsDevelopment) Offer("", null, "", null);
        else if (item.NeedsNewApp && (item.Installed is null || item.Offered!.Number > item.Installed.Number)) Offer(T("Needs a newer Tooliko"), "Update Tooliko", "\uE895", () => AppUpdateWindow.Open(Window.GetWindow(this)!));
        else if (item.CanUpdate) Offer(Size(), "Update", "\uE896", Download, strong: true);
        else if (item.Installed is null) Offer(Size(), "Download", "\uE896", Download);
        else if (item.NeedsRestart) Offer(T("Ready after a restart"), null, "", null);
        else if (item.Module is { } module) Offer("", "Open", "\uE8A7", () => Open(module.Tools));
        else Offer("", null, "", null);
        RemoveButton.Visibility = item.Installed is null || item.Progress is not null ? Visibility.Collapsed : Visibility.Visible;
        NewsButton.Visibility = ShownNews.Notes.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(NewsButton, F($"What's new in {T(about.Title)}"));
        AutomationProperties.SetName(RemoveButton, F($"Remove {T(about.Title)}"));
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

    private void ToggleNews(object sender, RoutedEventArgs e)
    {
        NewsPanel.Visibility = NewsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        if (NewsPanel.Visibility == Visibility.Visible) ShowNews();
    }

    private void ShowNews()
    {
        NewsHeading.Text = F($"What's new in version {ShownNews.Version}");
        Notes.Show(News, ShownNews.Notes);
    }
}

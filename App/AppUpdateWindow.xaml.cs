using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MetaApp.Core;
using static MetaApp.Core.Texts;

namespace MetaApp;

/// <summary>Looks for a newer version, says what is new in it and installs it. The app can be used meanwhile.</summary>
public partial class AppUpdateWindow : Window
{
    private const string Sync = "\uE895", Done = "\uE73E", New = "\uE896", Problem = "\uE7BA";
    private static AppUpdateWindow? shown;

    private readonly CancellationTokenSource closed = new();
    private CancellationTokenSource? loading;
    private NewVersion? version;
    private Task<Pieces.Difference?>? comparing;
    private Func<Task>? next;

    public static void Open(Window owner)
    {
        if (shown is not null)
        {
            shown.Activate();
            return;
        }
        shown = new AppUpdateWindow { Owner = owner };
        shown.Show();
    }

    private AppUpdateWindow()
    {
        InitializeComponent();
        Centered.Keep(this);
        AutomaticSwitch.IsChecked = AppSettings.Current.CheckForUpdates;
        AutomaticSwitch.Checked += (_, _) => UpdateWatch.SetAutomatic(true);
        AutomaticSwitch.Unchecked += (_, _) => UpdateWatch.SetAutomatic(false);
        Texts.Changed += FillNews;
        Loaded += async (_, _) =>
        {
            if (UpdateWatch.Found is { } found) Offer(found);
            else await Check();
        };
        Closed += (_, _) =>
        {
            shown = null;
            Texts.Changed -= FillNews;
            closed.Cancel();
            loading?.Cancel();
        };
    }

    // ---- What the window shows

    private void Show(string symbol, Func<string> heading, Func<string> summary, Func<string> close, Func<string>? button = null, Func<Task>? action = null)
    {
        Symbol.Text = symbol;
        Set(Heading, TextBlock.TextProperty, heading);
        Set(Summary, TextBlock.TextProperty, summary);
        Set(CloseButton, ContentProperty, close);
        if (button is not null) Set(MainButton, ContentProperty, button);
        MainButton.Visibility = button is null ? Visibility.Collapsed : Visibility.Visible;
        MainButton.IsEnabled = button is not null;
        next = action;
        NewsPanel.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Collapsed;
        Turn(symbol == Sync);
    }

    private void Turn(bool on) => ((RotateTransform)Symbol.RenderTransform).BeginAnimation(RotateTransform.AngleProperty,
        on && Effects.On ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.4)) { RepeatBehavior = RepeatBehavior.Forever } : null);

    private async Task Check()
    {
        Show(Sync, () => T("Checking for updates…"), () => T("This takes a moment."), () => T("Close"));
        try
        {
            var found = await UpdateWatch.CheckAsync();
            if (closed.IsCancellationRequested) return;
            if (found is not null) Offer(found);
            else
            {
                var time = DateTime.Now;
                Show(Done, () => T("You have the newest version"), () => F($"Version {AppInfo.Version}  ·  checked at {time:t}"), () => T("Close"), () => T("Check again"), Check);
                // The notes of the version in use, for everyone who missed them.
                (version, comparing) = (UpdateWatch.Latest, null);
                if (version is not null) ShowNews(install: false);
            }
        }
        catch (Exception error) when (UpdateWatch.IsExpected(error))
        {
            Show(Problem, () => T("Couldn't check for updates"), () => error.Message, () => T("Close"), () => T("Try again"), Check);
        }
    }

    private void Offer(NewVersion found, Func<string>? note = null)
    {
        if (version != found) (version, comparing) = (found, null);
        Show(New, () => F($"Version {found.Version} is available"),
            note ?? (() => found.Published is { } day ? F($"You have version {AppInfo.Version}  ·  published on {day.ToString("d", Texts.Culture)}") : F($"Version {AppInfo.Version}")),
            () => T("Later"), () => T("Update now"), () => Install(found));
        ShowNews(install: true);
        _ = ShowSize(found);
    }

    private async Task ShowSize(NewVersion found)
    {
        if (comparing is null)
        {
            Set(Size, TextBlock.TextProperty, () => T("Working out the download size…"));
            comparing = AppUpdate.CompareAsync(found, closed.Token);
        }
        try
        {
            var difference = await comparing;
            var all = Format.Bytes(found.Size);
            Set(Size, TextBlock.TextProperty, difference is null ? () => F($"Download size: {all}")
                : () => F($"Download size: {Format.Bytes(difference.Download)} instead of {all}, because only the changed parts are needed"));
        }
        catch (OperationCanceledException) { } // The window was closed.
    }

    // ---- What's new

    private void ShowNews(bool install)
    {
        var number = version!.Version;
        Set(NewsHeading, TextBlock.TextProperty, () => F($"What's new in version {number}"));
        InstallNotes.Visibility = install ? Visibility.Visible : Visibility.Collapsed;
        NewsPanel.Visibility = Visibility.Visible;
        FillNews();
    }

    /// <summary>Shows the notes from GitHub as plain text. They may have a second part in Vietnamese.</summary>
    private void FillNews()
    {
        News.Children.Clear();
        if (version is null) return;
        var parts = Regex.Split(version.Notes.Replace("\r", ""), @"^#+\s*Tiếng Việt\s*$", RegexOptions.Multiline);
        var notes = parts.Length > 1 && Texts.IsVietnamese ? parts[1] : parts[0];
        foreach (var line in notes.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("**Full Changelog")).Take(60))
        {
            var point = Regex.Match(line, @"^[-*•]\s+");
            var heading = Regex.Match(line, @"^#+\s*");
            var text = Regex.Replace(line[(point.Success ? point.Length : heading.Length)..], @"\[([^\]]*)\]\([^)]*\)", "$1").Replace("`", "");
            var block = new TextBlock { Style = (Style)FindResource("Body"), FontSize = 13, Margin = new Thickness(0, heading.Success ? 6 : 2, 0, 2), LineHeight = 19 };
            if (heading.Success) block.FontWeight = FontWeights.SemiBold;
            // **bold** is the only other mark in use.
            var bold = false;
            foreach (var piece in text.Split("**"))
            {
                block.Inlines.Add(new Run(piece) { FontWeight = bold || heading.Success ? FontWeights.SemiBold : FontWeights.Normal });
                bold = !bold;
            }
            if (!point.Success) News.Children.Add(block);
            else
            {
                var dot = new TextBlock { Text = "•", FontSize = 13, LineHeight = 19, Width = 16, Margin = new Thickness(0, 2, 0, 2) };
                dot.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
                var row = new DockPanel();
                row.Children.Add(dot);
                row.Children.Add(block);
                News.Children.Add(row);
            }
        }
        if (News.Children.Count == 0) News.Children.Add(new TextBlock { Text = T("What's new isn't listed for this version."), Style = (Style)FindResource("Muted") });
    }

    private void OpenPage(object sender, RoutedEventArgs e)
    {
        // Only a web page may be opened from an answer that came over the network.
        if (version is not null && Uri.TryCreate(version.Page, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps) AppInfo.Open(page.AbsoluteUri);
    }

    // ---- Installing

    private async Task Install(NewVersion found)
    {
        if (!AppUpdate.IsPossible)
        {
            Offer(found, () => T("This is a development version. Update it with git."));
            return;
        }
        if (ToolModules.Busy is not null)
        {
            Offer(found, () => ToolModules.Busy ?? "");
            return;
        }
        loading = new();
        Show(Sync, () => F($"Downloading version {found.Version}"), () => T("Your settings and files stay. Meta App restarts by itself."), () => T("Cancel"));
        ProgressPanel.Visibility = Visibility.Visible;
        (Bar.Value, Percent.Text) = (0, "");
        Set(Amount, TextBlock.TextProperty, () => T("Preparing the update…"));
        var progress = new Progress<(long Done, long All)>(step =>
        {
            if (loading is null) return;
            var part = step.All == 0 ? 1 : (double)step.Done / step.All;
            Bar.Value = part;
            Percent.Text = $"{Math.Floor(part * 100):N0}%";
            Set(Amount, TextBlock.TextProperty, () => F($"{Format.Bytes(step.Done)} of {Format.Bytes(step.All)}"));
        });
        try
        {
            var difference = comparing is null ? null : await comparing.WaitAsync(loading.Token);
            await AppUpdate.DownloadAsync(found, difference, progress, loading.Token);
            // Something may have started meanwhile.
            if (ToolModules.Busy is not null) Offer(found, () => ToolModules.Busy ?? "");
            else
            {
                Set(Heading, TextBlock.TextProperty, () => T("Restarting…"));
                CloseButton.IsEnabled = false;
                (Owner as MainWindow)?.RememberPlace();
                AppSettings.Current.FlushSave();
                ToolModules.Save();
                AppUpdate.Install();
                Application.Current.Shutdown();
            }
        }
        catch (OperationCanceledException) when (loading.IsCancellationRequested) { if (!closed.IsCancellationRequested) Offer(found, () => T("The download was stopped.")); }
        catch (Exception error) when (UpdateWatch.IsExpected(error)) { Offer(found, () => F($"Not updated: {error.Message}")); }
        CloseButton.IsEnabled = true;
        loading.Dispose();
        loading = null;
    }

    private async void MainClicked(object sender, RoutedEventArgs e)
    {
        if (next is not { } action) return;
        MainButton.IsEnabled = false;
        await action();
    }

    private void CloseClicked(object sender, RoutedEventArgs e)
    {
        if (loading is not null) loading.Cancel();
        else Close();
    }
}

using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using MetaApp.Core;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Albums;

/// <summary>Shows how far an update of the saved pages is. Closing it only hides it while the update runs.</summary>
public partial class UpdateWindow : Window
{
    private sealed class Line(TextBlock icon, TextBlock status, int size)
    {
        public readonly TextBlock Icon = icon, Status = status;
        public int Done, Size = Math.Max(1, size);
        public bool Ended;
        public AlbumUpdater.CheckResult? Result;
    }

    private readonly Dictionary<SavedPage, Line> lines = [];
    private readonly Action stop;
    private bool finished;

    public UpdateWindow(IEnumerable<SavedPage> pages, Action stop)
    {
        InitializeComponent();
        Centered.Keep(this);
        this.stop = stop;
        foreach (var page in pages) lines[page] = AddLine(page);
        ShowTotals();
    }

    private Line AddLine(SavedPage page)
    {
        var icon = new TextBlock { FontSize = 14, Width = 28, VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(FontFamilyProperty, "IconFont");
        var name = new TextBlock { Text = page.Name, ToolTip = page.Title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var status = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(StyleProperty, "Muted");
        var row = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };
        row.Children.Add(icon);
        row.Children.Add(new StackPanel { Children = { name, status } });
        Lines.Children.Add(row);
        var line = new Line(icon, status, page.Albums.Count);
        Set(line, "\uE823", "MutedBrush", () => T("Waiting")); // Clock
        return line;
    }

    private static void Set(Line line, string icon, string color, Func<string> status)
    {
        line.Icon.Text = icon;
        line.Icon.SetResourceReference(TextBlock.ForegroundProperty, color);
        Texts.Set(line.Status, TextBlock.TextProperty, status);
    }

    public void ShowProgress(SavedPage page, AlbumUpdater.CheckResult result)
    {
        if (!lines.TryGetValue(page, out var line)) return;
        if (line.Result is null) line.Icon.BringIntoView();
        line.Result = result;
        line.Done = result.Done;
        if (result.Albums > 0) line.Size = result.Albums;
        Set(line, "\uE72C", "AccentBrush", () => result.Albums == 0 ? T("Reading the page…")
            : F($"{result.Done:N0} of {AlbumDownloader.Count(result.Albums, "album")} checked") + (Found(result) is { Length: > 0 } found ? $", {found}" : ""));
        ShowTotals();
    }

    /// <summary>One page is ready, stopped or couldn't be read.</summary>
    public void ShowEnd(SavedPage page, AlbumUpdater.CheckResult result, bool stopped, string problem = "")
    {
        if (!lines.TryGetValue(page, out var line)) return;
        line.Result = result;
        line.Ended = true;
        string found() => Found(result);
        if (problem.Length > 0) Set(line, "\uE7BA", "MutedBrush", () => F($"Couldn't check. {problem}"));
        else if (stopped) Set(line, "\uE738", "MutedBrush", () => F($"Stopped after {result.Done:N0} of {AlbumDownloader.Count(line.Size, "album")}") + (found().Length > 0 ? $", {found()}" : ""));
        else if (result.Failed > 0)
            Set(line, "\uE7BA", "MutedBrush", () => F($"{(found().Length > 0 ? found() : T("Nothing new"))}. {AlbumDownloader.Count(result.Failed, "album")} couldn't be checked. {result.Problem}"));
        else Set(line, "\uE73E", "AccentBrush", () => found().Length > 0 ? found() : T("Up to date"));
        if (!stopped) line.Done = line.Size;
        ShowTotals();
    }

    /// <returns>The result in one line.</returns>
    public string Finish(bool stopped)
    {
        finished = true;
        foreach (var line in lines.Values.Where(l => !l.Ended)) Set(line, "\uE738", "MutedBrush", () => T("Not checked"));
        var problems = lines.Values.Any(l => l.Icon.Text == "\uE7BA");
        Texts.Set(Heading, TextBlock.TextProperty, () => stopped ? T("Update stopped") : problems ? T("Update finished with problems") : T("Update finished"));
        string found() => Total();
        Texts.Set(Summary, TextBlock.TextProperty, () => found().Length > 0 ? F($"Found {found()}") : stopped || problems ? T("Nothing new found") : T("Everything is up to date"));
        ShowBar(true);
        Hint.Visibility = StopButton.Visibility = Visibility.Collapsed;
        Texts.Set(HideButton, ContentProperty, () => T("Close"));
        // It was hidden, so nobody needs it any more.
        if (!IsVisible) Close();
        return $"{Heading.Text}. {Summary.Text}.";
    }

    private void ShowTotals()
    {
        double done = lines.Values.Sum(l => l.Done), size = lines.Values.Sum(l => l.Size);
        // Reading a list gives no numbers, so the bar only moves until the first album is checked.
        ShowBar(done > 0);
        Progress.Value = done / Math.Max(1, size);
        Percent.Text = done == 0 ? "" : $"{Math.Floor(Progress.Value * 100):N0}%";
        string found() => Total();
        Texts.Set(Summary, TextBlock.TextProperty, () => F($"{lines.Values.Count(l => l.Ended)} of {AlbumDownloader.Count(lines.Count, "saved page")} ready") + (found().Length > 0 ? $"  ·  {found()}" : ""));
    }

    private void ShowBar(bool counted)
    {
        Progress.Visibility = counted ? Visibility.Visible : Visibility.Hidden;
        Reading.Visibility = counted ? Visibility.Collapsed : Visibility.Visible;
    }

    private string Total() => Found(lines.Values.Sum(l => l.Result?.NewAlbums ?? 0), lines.Values.Sum(l => l.Result?.NewImages ?? 0));

    private static string Found(AlbumUpdater.CheckResult result) => Found(result.NewAlbums, result.NewImages);

    private static string Found(int albums, int images) => string.Join(T(" and "), new[]
    {
        albums > 0 ? AlbumDownloader.Count(albums, "new album") : "",
        images > 0 ? AlbumDownloader.Count(images, "new image") : "",
    }.Where(t => t.Length > 0));

    private void StopClicked(object sender, RoutedEventArgs e)
    {
        StopButton.IsEnabled = false;
        Texts.Set(StopButton, ContentProperty, () => T("Stopping…"));
        stop();
    }

    private void HideClicked(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (finished) return;
        e.Cancel = true;
        Hide();
        Owner?.Activate();
    }
}

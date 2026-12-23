using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MetaApp.Core;
using Microsoft.Win32;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Albums;

// Checking saved pages for new albums and images, by hand and automatically.
public partial class AlbumsView
{
    private void CheckForUpdates(object sender, RoutedEventArgs e)
    {
        if (checking is not null)
        {
            // The start page shows the progress again. It can be stopped there.
            if (current is null && updating is not null)
            {
                updating.Show();
                updating.Activate();
            }
            else checking.Cancel();
            return;
        }
        List<SavedPage> pages = current is not null ? [current.Data]
            : [.. AlbumLibrary.Recent.Select(s => AlbumLibrary.Load(s.Address)).OfType<SavedPage>()];
        _ = Check(pages);
    }

    /// <summary>Checks the whole lists and every album in them.</summary>
    private async Task Check(List<SavedPage> pages)
    {
        if (checking is not null || pages.Count == 0) return;
        checking = new CancellationTokenSource();
        updating?.Close(); // The result of the last check.
        updating = null;
        Notice.Visibility = Visibility.Collapsed;
        // The window shows problems itself.
        void Report(string text)
        {
            if (updating is { IsVisible: true }) Log(text);
            else Tell(text);
        }
        if (current is null)
        {
            var window = new UpdateWindow(pages.Where(p => !p.Removed), () => checking?.Cancel()) { Owner = Window.GetWindow(this) };
            window.Closed += (_, _) => { if (updating == window) updating = null; };
            updating = window;
            window.Show();
        }
        ShowUpdateButton();
        var stopped = false;
        foreach (var page in pages.Where(p => !p.Removed))
        {
            var result = new AlbumUpdater.CheckResult();
            Log(F($"Checking {page.Name} for new albums and images…"));
            try
            {
                await AlbumUpdater.CheckAsync(page, result, () =>
                {
                    updating?.ShowProgress(page, result);
                    ShowCheck(result.Albums == 0 ? F($"Checking {page.Name}: reading the list…")
                    : F($"Checking {page.Name}: {result.Done} of {AlbumDownloader.Count(result.Albums, "album")}")
                        + $", {AlbumDownloader.Count(result.NewAlbums, "new album")}, {AlbumDownloader.Count(result.NewImages, "new image")}");
                }, checking.Token);
            }
            catch (GalleryException e)
            {
                updating?.ShowEnd(page, result, false, e.Message);
                Report(F($"{page.Name}: showing the saved copy. Couldn't check for updates. {e.Message}"));
                continue;
            }
            catch (OperationCanceledException) { stopped = true; }
            updating?.ShowEnd(page, result, stopped);
            foreach (var (title, images) in result.Updated.Take(30)) Log($"{title}: {AlbumDownloader.Count(images, "new image")}.");
            if (result.FirstRead > 0)
                Log(F($"{page.Name}: {AlbumDownloader.Count(result.FirstRead, "album")} read for the first time. The next check can find new images in them."));
            if (result.Failed > 0) Log(F($"{page.Name}: {AlbumDownloader.Count(result.Failed, "album")} couldn't be checked. {result.Problem}"));
            var found = result.NewAlbums + result.NewImages == 0 ? T("no new albums or images")
                : string.Join(T(" and "), new[]
                {
                    result.NewAlbums > 0 ? AlbumDownloader.Count(result.NewAlbums, "new album") : "",
                    result.NewImages > 0 ? F($"{AlbumDownloader.Count(result.NewImages, "new image")} in {AlbumDownloader.Count(result.Updated.Count, "album")}") : "",
                }.Where(t => t.Length > 0));
            if (result.Failed > 0 && current is null) Report(F($"{page.Name}: {AlbumDownloader.Count(result.Failed, "album")} couldn't be checked. {result.Problem}"));
            Log(stopped ? F($"{page.Name}: check stopped after {result.Done} of {AlbumDownloader.Count(result.Albums, "album")}, {found} so far.")
                : $"{page.Name}: {(result.Albums > 0 ? F($"{AlbumDownloader.Count(result.Albums, "album")} checked, ") : "")}{found}.");
            foreach (var open in history.Append(current).OfType<OpenPage>().Where(o => o.Data == page)) open.Failed = false;
            if (current is null || current.Data == page || page.Albums.Any(a => a.Address == current.Data.Requested))
            {
                if (Busy.Visibility != Visibility.Visible) ShowGrid(keepScroll: true);
            }
            if (stopped) break;
        }
        checking.Dispose();
        checking = null;
        if (updating is { } shown)
        {
            var hidden = !shown.IsVisible;
            var summary = shown.Finish(stopped);
            // A problem is already there and says more.
            if (hidden && current is null && Notice.Visibility != Visibility.Visible) Tell(summary);
        }
        ShowUpdateButton();
        if (current is null) ShowStartInfo();
        if (current is not null) _ = KeepLoading(current);
    }

    /// <summary>Looks for additions at the start of a page that wasn't checked for a while.</summary>
    private async Task QuickLook(OpenPage page)
    {
        if (checking is not null) return;
        Log(F($"Looking for changes in {page.Data.Name}…"));
        try
        {
            var before = page.Data.Images.Count;
            var (albums, images) = await AlbumUpdater.RefreshAsync(page.Data, CancellationToken.None);
            if (page.Data.InsideAlbum && !AlbumDownloader.IsWaiting(page.Data.Requested)) AlbumLibrary.NoteAdditions(page.Data);
            page.Failed = false;
            Log($"{page.Data.Name}: " + (page.Data.New.Count > 0 ? $"{Found(page.Data.New)}."
                : images > 0 ? F($"{AlbumDownloader.Count(images, "new file")} found.") : T("up to date.")));
            if (page == current && (albums + images > 0 || page.Data.Images.Count != before)) ShowGrid(keepScroll: true);
            _ = KeepLoading(page);
        }
        catch (GalleryException e)
        {
            Log(F($"{page.Data.Name}: showing the saved copy. Couldn't check for updates. {e.Message}"));
        }
    }

    private void ShowCheck(string text)
    {
        Footer.Text = lastLog = text;
        if (current is null) PageInfo.Text = text;
    }

    private void ShowUpdateButton()
    {
        var show = current is null && updating is not null;
        UpdateIcon.Text = checking is null || show ? "\uE72C" : "\uE71A";
        var name = checking is null ? T("Check for new albums and images") : show ? T("Show update progress") : T("Stop checking");
        UpdateButton.ToolTip = name;
        AutomationProperties.SetName(UpdateButton, name);
    }

    // ---- Automatic updates

    /// <summary>Where the automatic update of one saved page is.</summary>
    private sealed class AutoState
    {
        public DateTime Wait; // Nothing to do before this time.
        public SavedPage? Page; // Kept while the list isn't complete, so it isn't read from disk each time.
        public int Pages, Failures;
        public Func<string> Text = () => T("Waiting to update");
        public bool Busy;
    }

    private readonly Dictionary<Uri, AutoState> autos = [];
    private readonly HashSet<string> busySites = [];
    private bool autoRunning;
    private static TimeSpan UpdateInterval => TimeSpan.FromMinutes(AppSettings.Current.AlbumUpdateMinutes);

    private AutoState AutoOf(Uri address) => autos.TryGetValue(address, out var state) ? state : autos[address] = new AutoState();

    /// <summary>While the app is open, loads the rest of unfinished lists and looks for new albums from time to time.</summary>
    private async Task AutoUpdate()
    {
        if (autoRunning) return;
        autoRunning = true;
        while (AppSettings.Current.CheckAlbumsOnOpen)
        {
            // What the user asked for goes first.
            if (checking is null && !removing && Busy.Visibility != Visibility.Visible)
            {
                foreach (var source in AlbumLibrary.Recent.Where(s => AutoOf(s.Address).Wait <= DateTime.UtcNow).OrderBy(s => AutoOf(s.Address).Wait))
                {
                    // One page at a time from each site.
                    if (busySites.Count < 4 && busySites.Add(source.Address.Host)) _ = AutoStep(source.Address);
                }
            }
            await Task.Delay(300);
        }
        autoRunning = false;
    }

    /// <summary>Looks for new albums if it is time for that, or else loads one more page of the list.</summary>
    private async Task AutoStep(Uri address)
    {
        var auto = AutoOf(address);
        if (auto.Page is { Removed: true }) auto.Page = null;
        var page = auto.Page ??= AlbumLibrary.Load(address);
        try
        {
            if (page is null)
            {
                auto.Wait = DateTime.UtcNow + UpdateInterval;
                return;
            }
            if (DateTime.UtcNow - page.Checked >= UpdateInterval)
            {
                Show(() => T("Checking…"), busy: true);
                var (albums, images) = await AlbumUpdater.RefreshAsync(page, CancellationToken.None);
                if (albums + images > 0 && !page.Removed)
                {
                    Log(F($"{page.Name}: {(albums > 0 ? AlbumDownloader.Count(albums, "new album") : AlbumDownloader.Count(images, "new image"))} found."));
                    if (current?.Data == page && Busy.Visibility != Visibility.Visible) ShowGrid(keepScroll: true);
                }
            }
            else if (Unfinished())
            {
                // An open list loads by itself, if the user wants that.
                if (history.Append(current).Any(o => o?.Data == page))
                {
                    auto.Wait = DateTime.UtcNow.AddSeconds(3);
                    return;
                }
                Show(() => F($"Loading… {AlbumDownloader.Count(page.Albums.Count, "album")}"), busy: true);
                await AlbumUpdater.ReadNextAsync(page, forAlbums: true, CancellationToken.None);
                auto.Pages++;
            }
            auto.Failures = 0;
            if (Unfinished())
            {
                auto.Wait = DateTime.UtcNow.AddSeconds(1); // A short rest is kind to the site.
                (auto.Busy, auto.Text) = (true, () => F($"Loading… {AlbumDownloader.Count(page.Albums.Count, "album")}"));
                return;
            }
            auto.Wait = page.Checked + UpdateInterval;
            var time = page.Checked.ToLocalTime();
            (auto.Busy, auto.Text) = (false, () => F($"Updated {time:t}"));
            auto.Page = null;
        }
        catch (GalleryException e)
        {
            if (e.Temporary && ++auto.Failures < 4)
            {
                auto.Wait = DateTime.UtcNow.AddSeconds(3 * auto.Failures);
                return;
            }
            auto.Failures = 0;
            auto.Wait = DateTime.UtcNow + UpdateInterval;
            (auto.Busy, auto.Text) = (false, () => T("Couldn't update"));
            Log(F($"{page!.Name}: couldn't update, trying again in {AlbumDownloader.Count(AppSettings.Current.AlbumUpdateMinutes, "minute")}. {e.Message}"));
        }
        finally
        {
            busySites.Remove(address.Host);
            Show(auto.Text, auto.Busy);
        }

        bool Unfinished() => page is { InsideAlbum: false, Next: not null, Albums.Count: > 0, Removed: false } && auto.Pages < MostPagesByItself;

        void Show(Func<string> text, bool busy)
        {
            (auto.Text, auto.Busy) = (text, busy);
            if (current is not null) return;
            AlbumLibrary.ShowSources();
            if (checking is null) ShowStartInfo();
        }
    }

    private static string Found(IReadOnlyCollection<Uri> albums) =>
        F($"{AlbumDownloader.Count(albums.Count, "new album")} found, ")
        + (AlbumLibrary.CountNotDownloaded(albums) is var left && left == albums.Count ? T("not downloaded") : F($"{left} not downloaded"));

    /// <summary>Shows a line at the bottom and keeps it in the log.</summary>
    private void Log(string text)
    {
        Footer.Text = lastLog = text;
        LogText.AppendText($"{DateTime.Now:HH:mm:ss}  {text}\n");
        if (LogText.LineCount > 500) LogText.Text = LogText.Text[(LogText.Text.Length / 2)..];
        LogText.ScrollToEnd();
    }
}

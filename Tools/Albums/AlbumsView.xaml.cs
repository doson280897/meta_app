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

public partial class AlbumsView : UserControl
{
    /// <summary>An opened page, with everything needed to return to it.</summary>
    private sealed class OpenPage(SavedPage data)
    {
        public readonly SavedPage Data = data;
        public bool ShowAlbums = data.Images.Count + data.Videos.Count == 0 || (!data.InsideAlbum && data.Albums.Count > data.Images.Count + data.Videos.Count);
        public double Scroll;
        /// <summary>The page of albums on screen, from 0.</summary>
        public int Index;
        public bool Failed;
        /// <summary>The rest of the list is being loaded without scrolling.</summary>
        public bool Loading;
    }

    private static readonly TimeSpan AlbumAge = TimeSpan.FromDays(1), ListAge = TimeSpan.FromMinutes(10);
    private readonly ObservableCollection<TileItem?[]> rows = [];
    private readonly Stack<OpenPage> history = new();
    private OpenPage? current; // Null on the start screen.
    private CancellationTokenSource? opening;
    private bool loadingMore, filling;
    private int columns;
    private const int MostPagesByItself = 500; // Some sites never end.
    private string lastLog = ""; // Empty before the first line.

    public AlbumsView()
    {
        InitializeComponent();
        Grid.ItemsSource = rows;
        Grid.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged)
            {
                PagerInfo.Visibility = e.NewSize.Width < 640 ? Visibility.Collapsed : Visibility.Visible;
                PageSizeLabel.Visibility = Narrow ? Visibility.Collapsed : Visibility.Visible;
                ShowPager();
                if (ColumnsFor(GridWidth) != columns) ShowGrid(keepScroll: true);
            }
            // Fit the covers once the size settles, not at every step of a resize.
            refit.Stop();
            if (ShowsAlbums) refit.Start();
        };
        Address.TextChanged += (_, _) =>
            AddressHint.Visibility = Address.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        AlbumsChoice.Checked += (_, _) => Choose(albums: true);
        ImagesChoice.Checked += (_, _) => Choose(albums: false);
        BuildPager();
        refit.Tick += (_, _) =>
        {
            refit.Stop();
            if (ShowsAlbums && Layout == AlbumLayout.Cards && Math.Abs(CoverShape() - shape) > 0.01) ShowGrid(keepScroll: true);
        };
        AlbumDownloader.Changed += () => ShowDownload();
        AlbumDownloader.Message += Log;
        AlbumDownloader.ListGrew += list =>
        {
            if (current is { ShowAlbums: true } page && page.Data == list) AddNewRows();
        };
        AlbumLibrary.AlbumChanged += _ =>
        {
            if (current is not null) ShowCounts();
        };
        LogLine.Checked += (_, _) => ShowParts();
        LogLine.Unchecked += (_, _) => ShowParts();
        Address.TextChanged += (_, _) => Notice.Visibility = Visibility.Collapsed;
        ShowOptions();
        AppSettings.Replaced += () =>
        {
            ShowOptions();
            ShowGrid();
            _ = AutoUpdate();
        };
        AlbumLibrary.Merged += () =>
        {
            autos.Clear(); // The backup may have replaced the pages.
            if (current is null && Busy.Visibility != Visibility.Visible) ShowStart();
        };
        Changed += ShowLanguage;
        _ = Task.Run(AlbumLibrary.Trim);
        ShowStart();
        _ = AutoUpdate();
    }

    /// <summary>Shows the texts again. Lines that are already in the log stay as they are.</summary>
    private void ShowLanguage()
    {
        ShowSpeeds();
        ShowLayout();
        ShowUpdateButton();
        ShowDownload(log: false);
        if (Message.Visibility == Visibility.Visible) (MessageTitle.Text, MessageText.Text) = message();
        if (current is null)
        {
            PageTitle.Text = T("Recent");
            ShowStartInfo();
        }
        // A message or a page that is just opening shows itself later.
        if (Message.Visibility != Visibility.Visible && Busy.Visibility != Visibility.Visible) ShowGrid(keepScroll: true);
        else if (current is not null) ShowCounts();
    }

    private void ShowOptions()
    {
        CheckOnOpen.IsChecked = AppSettings.Current.CheckAlbumsOnOpen;
        VideosItem.IsChecked = AppSettings.Current.DownloadVideos;
        KeepLoadingItem.IsChecked = AppSettings.Current.KeepLoadingAlbums;
        ShowPageSizes();
        ShowSpeeds();
        ShowLayout();
        ShortNamesItem.IsChecked = AppSettings.Current.ShortAlbumNames;
    }

    // ---- Opening pages

    private void OpenAddress(object sender, RoutedEventArgs e) => _ = OpenTyped();

    private void AddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _ = OpenTyped();
    }

    private Task OpenTyped()
    {
        var text = Address.Text.Trim().Trim('"');
        if (text.Length == 0) return Task.CompletedTask;
        if (!text.Contains("://") && !Path.IsPathFullyQualified(text))
        {
            // Try https first. Some older sites only work with http.
            if (Uri.TryCreate("https://" + text, UriKind.Absolute, out var secure) && Uri.TryCreate("http://" + text, UriKind.Absolute, out var plain))
                return AlbumLibrary.Load(secure) is null && AlbumLibrary.Load(plain) is not null ? Open(plain) : Open(secure, otherwise: plain);
        }
        if (Uri.TryCreate(text, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" or "file")
            return Open(address);
        MessageBox.Show(Window.GetWindow(this)!, T("Copy the full address from your browser and paste it here."),
            T("That isn't a web address"), MessageBoxButton.OK, MessageBoxImage.Information);
        return Task.CompletedTask;
    }

    private void OpenFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = T("Web pages|*.html;*.htm;*.json|All files|*.*") };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = Open(new Uri(dialog.FileName));
    }

    private async Task Open(Uri address, string? title = null, bool insideAlbum = false, Uri? otherwise = null)
    {
        opening?.Cancel();
        opening = new CancellationTokenSource();
        var token = opening.Token;
        if (!insideAlbum) AlbumLibrary.MarkOpened(address);
        if (AlbumLibrary.Load(address) is { } saved)
        {
            Enter(saved);
            // Albums rarely change, so they are checked again only after a day.
            if (DateTime.UtcNow - saved.Checked > (saved.InsideAlbum ? AlbumAge : ListAge) || saved.Version < AlbumUpdater.ReaderVersion) await QuickLook(current!);
            else if (saved.New.Count > 0) Log($"{saved.Name}: {Found(saved.New)}.");
            return;
        }
        Message.Visibility = Visibility.Collapsed;
        Grid.Opacity = 0.35;
        Busy.Visibility = Visibility.Visible;
        try
        {
            var page = await AlbumUpdater.ReadAsync(address, title, insideAlbum, token);
            if (!token.IsCancellationRequested) Enter(page);
        }
        catch (OperationCanceledException) { }
        catch (GalleryException e)
        {
            if (token.IsCancellationRequested) return;
            if (otherwise is not null && e is (NoSecureConnectionException or ConnectionLostException))
            {
                Log(F($"{address.Host} has no working https. Trying http…"));
                await Open(otherwise);
                return;
            }
            // Keep what is on screen and explain below it.
            if (rows.Count > 0) Tell(F($"Couldn't open {address.Host}: {e.Message}"));
            else Log(F($"Couldn't open {address.Host}: {e.Message}"));
            if (rows.Count == 0) ShowMessage("\uE7BA", () => (T("Couldn't open this page"), e.Message));
        }
        finally
        {
            if (!token.IsCancellationRequested) StopWaiting();
        }
    }

    private void StopWaiting()
    {
        Busy.Visibility = Visibility.Collapsed;
        Grid.Opacity = 1;
    }

    private void OpenAlbum(OpenPage list, AlbumLink album)
    {
        if (list.Data.New.Remove(album.Address) | list.Data.NewImages.Remove(album.Address.AbsoluteUri)) AlbumLibrary.Save(list.Data);
        _ = Open(album.Address, album.Title, insideAlbum: true);
    }

    private void Enter(SavedPage page)
    {
        StopWaiting();
        if (current is not null)
        {
            current.Scroll = Scroller?.VerticalOffset ?? 0;
            // Opening the same address again replaces it.
            if (current.Data.Requested != page.Requested) history.Push(current);
        }
        current = new OpenPage(page);
        if (page.Images.Count + page.Videos.Count > 0) AlbumLibrary.UseLocalFiles(page.Requested);
        ShowPage();
        _ = KeepLoading(current);
    }

    private void GoBack(object sender, RoutedEventArgs e)
    {
        opening?.Cancel();
        StopWaiting();
        if (!history.TryPop(out var page))
        {
            ShowStart();
            return;
        }
        current = page;
        ShowPage();
        Grid.UpdateLayout();
        Scroller?.ScrollToVerticalOffset(page.Scroll);
    }

    /// <summary>The running check for updates.</summary>
    private CancellationTokenSource? checking;
    /// <summary>The progress of a check that was started on the start page.</summary>
    private UpdateWindow? updating;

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

    // ---- Showing pages

    private void ShowStart()
    {
        current = null;
        history.Clear();
        Address.Text = "";
        ShowParts();
        PageBar.Visibility = AlbumLibrary.Recent.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = T("Recent");
        PageTitle.ToolTip = null;
        ShowStartInfo();
        foreach (var part in new UIElement[] { BackButton, Choices, DownloadButton }) part.Visibility = Visibility.Collapsed;
        UpdateButton.Visibility = Visibility.Visible;
        ShowUpdateButton();
        ShowGrid();
        if (AlbumLibrary.Recent.Count == 0)
            ShowMessage("\uE8B9", () => (T("Open an album page"),
                T("Pages you open are listed here, so they open quickly next time and can be checked for new albums.")));
        else Message.Visibility = Visibility.Collapsed;
    }

    private void ShowPage()
    {
        var page = current!;
        Message.Visibility = Visibility.Collapsed;
        foreach (var part in new UIElement[] { PageBar, BackButton, UpdateButton }) part.Visibility = Visibility.Visible;
        PageTitle.Text = page.Data.Name;
        PageTitle.ToolTip = page.Data.Title;
        ShowUpdateButton();
        ShowParts();
        OpenedAddress.Text = page.Data.Requested.IsFile ? page.Data.Requested.LocalPath : page.Data.Requested.AbsoluteUri;
        ShowGrid();
        if (page.Data.Albums.Count + page.Data.Images.Count + page.Data.Videos.Count == 0)
            ShowMessage("\uE8B9", () => (T("No albums or images found"),
                T("This page may build its gallery with scripts after loading, or need a login. Try the address of a single album.")));
    }

    /// <summary>The address can be changed and the log is hidden only on the start page.</summary>
    private void ShowParts()
    {
        static Visibility When(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        var start = current is null;
        AddressPanel.Visibility = OpenButton.Visibility = When(start);
        OpenedPanel.Visibility = LogLine.Visibility = When(!start);
        LogPanel.Visibility = When(!start && LogLine.IsChecked == true);
        Notice.Visibility = Visibility.Collapsed;
        OpenFileItem.IsEnabled = start;
        if (LogPanel.Visibility == Visibility.Visible) LogText.ScrollToEnd();
    }

    private void ShowStartInfo() => PageInfo.Text = AlbumDownloader.Count(AlbumLibrary.Recent.Count, "saved page")
        + (!AppSettings.Current.CheckAlbumsOnOpen ? "" : AlbumLibrary.Recent.Count(s => AutoOf(s.Address).Busy) is > 0 and var busy
            ? F($"  ·  updating {busy}") : T("  ·  updated automatically"));

    /// <summary>Something the user must see. The start page has no log, so it is shown below the address.</summary>
    private void Tell(string text)
    {
        Log(text);
        if (current is not null) return;
        Notice.Text = text;
        Notice.Visibility = Visibility.Visible;
    }

    private Func<(string, string)> message = () => ("", "");

    private void ShowMessage(string icon, Func<(string Title, string Text)> texts)
    {
        rows.Clear();
        message = texts;
        MessageIcon.Text = icon;
        (MessageTitle.Text, MessageText.Text) = texts();
        Message.Visibility = Visibility.Visible;
    }

    private void Choose(bool albums)
    {
        if (filling || current is null || current.ShowAlbums == albums) return;
        current.ShowAlbums = albums;
        ShowGrid();
    }

    private bool ShowsAlbums => current is { ShowAlbums: true };
    private readonly DispatcherTimer refit = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private double shape = 1;
    /// <summary>The width of a row, without the room for the scroll bar.</summary>
    private double GridWidth => Math.Max(0, Grid.ActualWidth - 12);
    private bool Narrow => GridWidth < 520;

    /// <summary>The cover height for a width of 1 that lets two rows fit on screen, within good proportions.</summary>
    private double CoverShape()
    {
        const double Around = 26, Text = 96; // What a card adds to the cover's width and height.
        var fit = columns < 1 ? 1 : Math.Min(2, (PerPage + columns - 1) / columns);
        return Math.Clamp((Grid.ActualHeight / fit - Text) / Math.Max(1, GridWidth / Math.Max(1, columns) - Around), 0.78, 1.25);
    }

    private static AlbumLayout Layout => AppSettings.Current.AlbumLayout;

    private void ShowLayouts(object sender, RoutedEventArgs e)
    {
        LayoutMenu.PlacementTarget = LayoutSplit;
        LayoutMenu.Placement = PlacementMode.Bottom;
        LayoutMenu.IsOpen = true;
    }

    private void NextLayout(object sender, RoutedEventArgs e) => SetLayout(After(Layout));

    private static AlbumLayout After(AlbumLayout layout) => (AlbumLayout)(((int)layout + 1) % Enum.GetValues<AlbumLayout>().Length);

    private void LayoutClicked(object sender, RoutedEventArgs e) => SetLayout((AlbumLayout)((MenuItem)sender).Tag);

    private void SetLayout(AlbumLayout layout)
    {
        AppSettings.Current.AlbumLayout = layout;
        AppSettings.Current.SaveSoon();
        ShowLayout();
        ShowGrid();
    }

    private void ShowLayout()
    {
        LayoutIcon.Text = Layout switch { AlbumLayout.Grid => "\uE80A", AlbumLayout.Details => "\uE8FD", _ => "\uECA5" };
        LayoutButton.ToolTip = F($"View: {T(Layout.ToString())}. Press for {T(After(Layout).ToString())}.");
        AutomationProperties.SetName(LayoutButton, F($"View: {T(Layout.ToString())}"));
        foreach (MenuItem item in LayoutMenu.Items) item.IsChecked = (AlbumLayout)item.Tag == Layout;
    }

    /// <summary>Album pages use 5 or 10 columns, so every row of a page is full.</summary>
    private int ColumnsFor(double width) =>
        Layout == AlbumLayout.Details ? 1
        : Layout == AlbumLayout.Grid ? Math.Clamp((int)(width / 125), 2, 14)
        : !ShowsAlbums ? Math.Clamp((int)(width / 190), 1, 10)
        : width < 520 ? 3 : width >= 1300 && PerPage % 10 == 0 ? 10 : 5;

    /// <summary>A saved page as it is now. The card may have been made before an update.</summary>
    private static SavedSource Now(SavedSource source) => AlbumLibrary.Recent.FirstOrDefault(s => s.Address == source.Address) ?? source;

    private IEnumerable<TileItem> Tiles()
    {
        if (current is not { } page)
            return AlbumLibrary.Recent.Select(s => new TileItem(ShortName.Show(s.Title, s.Address), s.Cover, s.Page, true, () => _ = Open(s.Address))
            {
                Detail = s.Address.IsFile ? s.Address.LocalPath : s.Address.Host + s.Address.PathAndQuery.TrimEnd('/'),
                Badge = () => Now(s) is var s2 && AlbumLibrary.CountNotDownloaded(s2.New) is > 0 and var count ? F($"{count} new")
                    : s2.Updated.Count(a => !AlbumLibrary.IsSaved(a)) is > 0 and var updated ? F($"{updated} updated")
                    : s2.Albums > 0 ? AlbumDownloader.Count(s2.Albums, "album") : AlbumDownloader.Count(s2.Images, "image"),
                State = AppSettings.Current.CheckAlbumsOnOpen ? () => AutoOf(s.Address).Text() : null,
                FullTitle = s.Title,
                Layout = Layout,
                Shape = Layout == AlbumLayout.Grid ? 1 : 0.78,
                Pinned = s.Pinned,
                TogglePin = () =>
                {
                    AlbumLibrary.SetPinned(s.Address, !s.Pinned);
                    ShowGrid();
                },
                Remove = () =>
                {
                    if (AlbumLibrary.Load(s.Address) is { } page) ShowStatus(page);
                },
            });
        return page.ShowAlbums
            ? page.Data.Albums.Skip(page.Index * PerPage).Take(PerPage).Select(a => new TileItem(ShortName.Show(a.Title, a.Address), a.Cover, page.Data.Address, true, () => OpenAlbum(page, a))
            {
                Album = a.Address,
                FullTitle = a.Title,
                // The details have room for the whole title as well.
                Detail = Layout == AlbumLayout.Details && ShortName.Show(a.Title, a.Address) != a.Title ? a.Title : "",
                Prepare = () => _ = AlbumUpdater.PrepareAsync(a.Address, a.Title),
                Shape = Layout == AlbumLayout.Grid ? 1 : shape,
                Layout = Layout,
                Info = () => AlbumLibrary.CountFiles(a.Address) is { } files ? AlbumDownloader.Count(files, "file") : "",
                Badge = () => page.Data.New.Contains(a.Address) && AlbumLibrary.FindDownload(a.Address) is null ? T("New")
                    : page.Data.NewImages.TryGetValue(a.Address.AbsoluteUri, out var more) && !AlbumLibrary.IsSaved(a.Address) ? F($"+{more} new") : "",
                State = () => AlbumLibrary.FindDownload(a.Address) is not { } d ? TileItem.NotDownloaded
                    : d.Complete ? TileItem.Downloaded : F($"{d.Saved} of {d.Total} saved"),
            })
            : page.Data.Images.Select((image, i) =>
                new TileItem(image.Title, image.Thumbnail, page.Data.Address, false, () => OpenViewer(page, i))
                {
                    Image = image, Layout = Layout, Shape = Layout == AlbumLayout.Grid ? 1 : 0.78,
                    Info = () => F($"Image {i + 1}"),
                    State = () => AlbumLibrary.LocalFile(image) is null ? TileItem.NotDownloaded : TileItem.Downloaded,
                })
                .Concat(page.Data.Videos.Select(v => new TileItem(v.Title, v.Poster, page.Data.Address, false, () => OpenVideo(v))
                {
                    Badge = () => T("Video"), Layout = Layout, Shape = Layout == AlbumLayout.Grid ? 1 : 0.78,
                    State = () => AlbumLibrary.LocalFile(v) is null ? TileItem.NotDownloaded : TileItem.Downloaded,
                }));
    }

    private void ShowGrid(bool keepScroll = false)
    {
        var scroll = keepScroll ? Scroller?.VerticalOffset ?? 0 : 0;
        if (current is { ShowAlbums: true } list) list.Index = Math.Clamp(list.Index, 0, PageCount(list) - 1);
        ShowPager(); // Before measuring, since it takes some of the height.
        Grid.UpdateLayout();
        columns = ColumnsFor(GridWidth);
        shape = CoverShape();
        rows.Clear();
        AddRows(0);
        if (current is not null) ShowCounts();
        Grid.UpdateLayout();
        Scroller?.ScrollToVerticalOffset(scroll);
        if (current is { ShowAlbums: true } page) _ = LoadAhead(page);
    }

    // ---- Pages of albums

    private static readonly int[] PageSizes = [5, 10, 15, 20, 25, 30, 50, 100];
    private readonly Button[] numbers = new Button[7];
    private Button previous = null!, following = null!;
    private static int PerPage => AppSettings.Current.AlbumsPerPage;
    private static int PageCount(OpenPage page) => Math.Max(1, (page.Data.Albums.Count + PerPage - 1) / PerPage);

    private void BuildPager()
    {
        Button Add(string name, Action action)
        {
            var button = new Button { Style = (Style)Resources["PageButton"] };
            if (name.Length > 0)
            {
                Set(button, AutomationProperties.NameProperty, () => T(name));
                Set(button, ToolTipProperty, () => T(name));
            }
            button.Click += (_, _) => action();
            PageButtons.Children.Add(button);
            return button;
        }
        TextBlock Arrow(string symbol) => new() { Text = symbol, FontSize = 11, FontFamily = (FontFamily)FindResource("IconFont") };
        previous = Add("Previous page", () => _ = GoToPage(current!.Index - 1));
        for (var i = 0; i < numbers.Length; i++)
        {
            Button number = null!;
            number = numbers[i] = Add("", () => _ = GoToPage((int)number.Tag));
        }
        following = Add("Next page", () => _ = GoToPage(current!.Index + 1));
        (previous.Content, following.Content) = (Arrow("\uE76B"), Arrow("\uE76C"));
    }

    private void ShowPageSizes()
    {
        filling = true;
        PageSize.ItemsSource = PageSizes.Append(PerPage).Distinct().Order().ToList();
        PageSize.SelectedItem = PerPage;
        filling = false;
    }

    private void PageSizeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (filling || PageSize.SelectedItem is not int size || size == PerPage) return;
        // Stay at the same albums.
        var first = (current?.Index ?? 0) * PerPage;
        AppSettings.Current.AlbumsPerPage = size;
        AppSettings.Current.SaveSoon();
        if (current is not null) current.Index = first / size;
        ShowGrid();
    }

    /// <summary>Opens a page of albums, loading more from the site when it isn't here yet.</summary>
    private async Task GoToPage(int index)
    {
        if (current is not { ShowAlbums: true } page || index < 0) return;
        if (index >= PageCount(page)) page.Failed = false; // The user asks again, so try again.
        while (index >= PageCount(page) && page.Data.Next is not null && !page.Failed)
        {
            following.IsEnabled = false;
            var before = page.Data.Albums.Count;
            if (page.Loading || loadingMore) await Task.Delay(100);
            else
            {
                await LoadMore(page);
                if (page.Data.Albums.Count == before && page.Data.Next is not null) break;
            }
            if (page != current) return;
        }
        page.Index = index;
        ShowGrid();
    }

    /// <summary>Keeps the next page of albums ready.</summary>
    private async Task LoadAhead(OpenPage page)
    {
        while (page == current && page.ShowAlbums && !page.Loading && !page.Failed && !loadingMore
            && page.Data.Next is not null && page.Data.Albums.Count < (page.Index + 2) * PerPage) await LoadMore(page);
    }

    private void ShowPager()
    {
        if (current is not { ShowAlbums: true, Data.Albums.Count: > 0 } page)
        {
            Pager.Visibility = Visibility.Collapsed;
            return;
        }
        Pager.Visibility = Visibility.Visible;
        var (count, total, at) = (page.Data.Albums.Count, PageCount(page), page.Index);
        var more = page.Data.Next is not null;
        PagerInfo.Text = F($"{at * PerPage + 1}–{Math.Min(count, (at + 1) * PerPage)} of {count:N0}{(more ? "+" : "")}");
        previous.IsEnabled = at > 0;
        following.IsEnabled = at < total - 1 || more;
        // -1 is a gap. The places stay the same, so a button doesn't move away while albums are loading.
        int[] shown = total <= (Narrow ? 5 : numbers.Length) ? [.. Enumerable.Range(0, total)]
            : Narrow ? (at == 0 ? [0, 1, 2, -1, total - 1] : at == total - 1 ? [0, -1, total - 3, total - 2, total - 1] : [0, -1, at, -1, total - 1])
            : at < 4 ? [0, 1, 2, 3, 4, -1, total - 1]
            : at > total - 5 ? [0, -1, total - 5, total - 4, total - 3, total - 2, total - 1]
            : [0, -1, at - 1, at, at + 1, -1, total - 1];
        for (var i = 0; i < numbers.Length; i++)
        {
            var (button, number) = (numbers[i], i < shown.Length ? shown[i] : -2);
            button.Visibility = number == -2 ? Visibility.Collapsed : Visibility.Visible;
            button.Tag = number;
            button.IsEnabled = number >= 0;
            button.Width = total >= 1000 ? 52 : total >= 100 ? 44 : 36;
            button.Content = number < 0 ? "…" : $"{number + 1}";
            AutomationProperties.SetName(button, number < 0 ? T("More pages") : F($"Page {number + 1}{(number == at ? T(", current") : "")}"));
            button.FontWeight = number == at ? FontWeights.SemiBold : FontWeights.Normal;
            if (number == at) button.SetResourceReference(BackgroundProperty, "AccentBrush");
            else button.Background = Brushes.Transparent;
            button.SetResourceReference(ForegroundProperty, number == at ? "OnAccentBrush" : "TextFillColorPrimaryBrush");
        }
    }

    // ---- Rows and counts

    /// <summary>Adds rows for the tiles from a full row onward.</summary>
    private void AddRows(int firstRow)
    {
        foreach (var chunk in Tiles().Skip(firstRow * columns).Chunk(columns))
        {
            var row = new TileItem?[columns];
            chunk.CopyTo(row, 0);
            rows.Add(row);
        }
    }

    private void ShowCounts()
    {
        var page = current!;
        filling = true;
        var more = page.Data.Next is null ? "" : "+";
        AlbumsChoice.Content = F($"{page.Data.Albums.Count}{more} albums");
        var (images, videos) = (page.Data.Images.Count, page.Data.Videos.Count);
        ImagesChoice.Content = videos == 0 ? F($"{images}{more} images")
            : images == 0 ? AlbumDownloader.Count(videos, "video") : F($"{images}{more} images, {AlbumDownloader.Count(videos, "video")}");
        AlbumsChoice.IsChecked = page.ShowAlbums;
        ImagesChoice.IsChecked = !page.ShowAlbums;
        // The choice is only useful when there is something to choose.
        Choices.Visibility = page.Data.Albums.Count > 0 && images + videos > 0 ? Visibility.Visible : Visibility.Collapsed;
        var site = page.Data.Requested.IsFile ? T("This PC") : page.Data.Requested.Host;
        var saved = page.ShowAlbums ? page.Data.Albums.Count(a => AlbumLibrary.IsSaved(a.Address)) : 0;
        PageInfo.Text = page.ShowAlbums
            ? F($"{site}  ·  {page.Data.Albums.Count:N0}{more} albums{(saved > 0 ? F($"  ·  {saved:N0} downloaded") : "")}")
            : $"{site}  ·  {ImagesChoice.Content}";
        filling = false;
        Footer.Text = page.Loading ? F($"Loading albums… {page.Data.Albums.Count} so far") : loadingMore ? T("Loading more…") : lastLog.Length > 0 ? lastLog : T("Ready");
        ShowDownloadButton();
    }

    private ScrollViewer? Scroller => field ??= Find(Grid);

    private static ScrollViewer? Find(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? Find(child)) is { } found) return found;
        }
        return null;
    }

    private async void GridScrolled(object sender, ScrollChangedEventArgs e)
    {
        if (current is { Data.Next: not null, Failed: false, ShowAlbums: false } page // Albums have pages instead.
            && e.VerticalOffset + e.ViewportHeight * 4 >= e.ExtentHeight) await LoadMore(page);
    }

    /// <summary>Reads the next page of the list into the open one.</summary>
    /// <returns>True when images were added.</returns>
    private async Task<bool> LoadMore(OpenPage page)
    {
        if (loadingMore || page.Data.Next is null) return false;
        loadingMore = true;
        if (page == current) ShowCounts();
        var images = page.Data.Images.Count;
        try
        {
            await AlbumUpdater.ReadNextAsync(page.Data, page.ShowAlbums, CancellationToken.None);
        }
        catch (GalleryException e)
        {
            page.Failed = true; // Until the next check for updates.
            Log(F($"{page.Data.Name}: couldn't load more. {e.Message}"));
        }
        loadingMore = false;
        if (page == current) AddNewRows();
        return page.Data.Images.Count > images;
    }

    /// <summary>Loads the rest of a list, page by page, for as long as it is open.</summary>
    private async Task KeepLoading(OpenPage page)
    {
        if (page.Loading || page.Failed || page.Data.InsideAlbum || !page.ShowAlbums || page.Data.Next is null || !AppSettings.Current.KeepLoadingAlbums) return;
        page.Loading = true;
        if (page == current) ShowCounts();
        int failures = 0, pages = 0;
        // It continues while the user looks at an album from the list.
        bool Wanted() => AppSettings.Current.KeepLoadingAlbums && !page.Data.Removed && !page.Failed
            && page.Data.Next is not null && (page == current || history.Contains(page));
        while (Wanted() && pages < MostPagesByItself)
        {
            // A short rest between pages is kind to the site. Pages the user is opening go first.
            await Task.Delay(400);
            if (Busy.Visibility == Visibility.Visible) continue;
            if (!Wanted()) break;
            try
            {
                await AlbumUpdater.ReadNextAsync(page.Data, forAlbums: true, CancellationToken.None);
                pages++;
                failures = 0;
                if (page == current && page.ShowAlbums) AddNewRows();
            }
            catch (GalleryException e)
            {
                if (e.Temporary && ++failures < 4)
                {
                    await Task.Delay(2000 * failures);
                    continue;
                }
                page.Failed = true; // Until the next check for updates.
                Log(F($"{page.Data.Name}: stopped loading after {AlbumDownloader.Count(page.Data.Albums.Count, "album")}. {e.Message}"));
            }
        }
        page.Loading = false;
        if (page.Data.Next is null) Log(F($"{page.Data.Name}: all {AlbumDownloader.Count(page.Data.Albums.Count, "album")} loaded."));
        else if (pages >= MostPagesByItself)
            Log(F($"{page.Data.Name}: paused after {AlbumDownloader.Count(page.Data.Albums.Count, "album")}. Go to the last page to load more."));
        if (current is not null) ShowCounts();
    }

    /// <summary>Shows what was added to the end of the open page.</summary>
    private void AddNewRows()
    {
        if (current is { ShowAlbums: true } page)
        {
            // Only the last page has room for more.
            if (rows.Sum(r => r.Count(t => t is not null)) < Math.Min(PerPage, page.Data.Albums.Count - page.Index * PerPage)) ShowGrid(keepScroll: true);
            else
            {
                ShowCounts();
                ShowPager();
            }
            return;
        }
        if (current is { ShowAlbums: false, Data.Videos.Count: > 0 })
        {
            ShowGrid(keepScroll: true); // Videos come after the images, so they move.
            return;
        }
        if (rows.Count > 0 && rows[^1].Contains(null)) rows.RemoveAt(rows.Count - 1);
        AddRows(rows.Count);
        ShowCounts();
    }

    /// <summary>Plays the downloaded file in the user's player, or the video in the browser.</summary>
    private void OpenVideo(WebVideo video)
    {
        var target = AlbumLibrary.LocalFile(video) ?? video.Sources[0].AbsoluteUri;
        // A page must not be able to start anything else on this PC.
        if (video.Sources[0].IsFile && !GalleryReader.IsVideoFile(video.Sources[0])) return;
        try { AppInfo.Open(target); }
        catch (Win32Exception e) { Log(F($"Couldn't open the video: {e.Message}")); }
    }

    private void OpenViewer(OpenPage page, int index) =>
        new ViewerWindow(page.Data.Images, index, page.Data.Address, () => LoadMore(page)) { Owner = Window.GetWindow(this) }.ShowDialog();

    // ---- Downloading

    /// <summary>The loaded albums, or the open one, that aren't fully saved.</summary>
    private List<(Uri Address, string Title)> ToDownload() =>
        current is not { } page ? []
        : page.ShowAlbums
            ? [.. page.Data.Albums.Where(a => !AlbumLibrary.IsSaved(a.Address)).Select(a => (a.Address, a.Title))]
            : [(page.Data.Requested, page.Data.Title)];

    /// <summary>The open album is saved, so the button opens its folder.</summary>
    private bool opensFolder;

    private void ShowDownloadButton()
    {
        if (current is not { } page) return;
        DownloadButton.Visibility = page.Data.Albums.Count + page.Data.Images.Count + page.Data.Videos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (page.ShowAlbums)
        {
            var count = ToDownload().Count;
            var more = page.Data.Next is not null;
            DownloadButton.IsEnabled = count > 0 || more;
            // The number goes in the tip and the menu, so the button keeps its size while albums load.
            (DownloadButton.Content, DownloadButton.Tag) = more || count > 0 ? (T("Download"), "\uE896") : (T("Downloaded"), "\uE73E");
            DownloadButton.ToolTip = count > 0 ? F($"{AlbumDownloader.Count(count, "album")}{(more ? T(" or more") : "")} to download") : null;
            return;
        }
        var saved = AlbumLibrary.FindDownload(page.Data.Requested);
        DownloadButton.IsEnabled = true;
        DownloadButton.ToolTip = null;
        opensFolder = AlbumLibrary.IsSaved(page.Data.Requested)
            && saved!.Total >= page.Data.Images.Count + (AppSettings.Current.DownloadVideos ? page.Data.Videos.Count : 0);
        (DownloadButton.Content, DownloadButton.Tag) = opensFolder ? (T("Open folder"), "\uE838") : (T("Download"), "\uE896");
    }

    private void Download(object sender, RoutedEventArgs e)
    {
        if (current is not { } page) return;
        if (!page.ShowAlbums && opensFolder)
        {
            OpenFolder(AlbumLibrary.FindDownload(page.Data.Requested)?.Folder ?? AlbumLibrary.DownloadFolder);
            return;
        }
        if (page.ShowAlbums && (page.Data.Next is not null || page.Data.Albums.Count > PerPage))
        {
            var more = page.Data.Next is not null;
            AllNow.Visibility = AllLater.Visibility = more ? Visibility.Visible : Visibility.Collapsed;
            AllLoaded.Visibility = more ? Visibility.Collapsed : Visibility.Visible;
            AllLoaded.Header = F($"Download all {AlbumDownloader.Count(ToDownload().Count, "album")}");
            var here = OnThisPage(page).Count;
            ThisPage.Header = here > 0 ? F($"Download only this page: {AlbumDownloader.Count(here, "album")}") : T("This page is already downloaded");
            ThisPage.IsEnabled = here > 0;
            DownloadButton.ContextMenu!.PlacementTarget = DownloadButton;
            DownloadButton.ContextMenu.Placement = PlacementMode.Bottom;
            DownloadButton.ContextMenu.IsOpen = true;
            return;
        }
        DownloadLoaded(sender, e);
    }

    /// <summary>Checks the open list or album. From the recent pages, checks everything that was downloaded.</summary>
    private void CheckDownloads(object sender, RoutedEventArgs e)
    {
        if (current is { ShowAlbums: true } list) AlbumDownloader.CheckList(list.Data);
        else
        {
            List<(Uri, string)> albums = current is not { } page ? AlbumLibrary.AllDownloads()
                : AlbumLibrary.FindDownload(page.Data.Requested) is null ? [] : [(page.Data.Requested, page.Data.Title)];
            if (albums.Count == 0) Tell(current is null ? T("There are no downloaded albums to check.") : T("This album isn't downloaded yet."));
            else AlbumDownloader.Add(albums, check: true);
        }
    }

    private void ShowSpeeds()
    {
        SpeedItem.Items.Clear();
        foreach (var speed in new[] { 4, 8, 12, 16 })
        {
            var item = new MenuItem { Header = speed == 8 ? T("8 (recommended)") : $"{speed}", IsCheckable = true, IsChecked = AppSettings.Current.DownloadsAtOnce == speed };
            item.Click += (_, _) =>
            {
                AppSettings.Current.DownloadsAtOnce = speed;
                AppSettings.Current.SaveSoon();
                ShowSpeeds();
                if (AlbumDownloader.Running) Log(T("The new number is used from the next download."));
            };
            SpeedItem.Items.Add(item);
        }
    }

    private static List<(Uri Address, string Title)> OnThisPage(OpenPage page) =>
        [.. page.Data.Albums.Skip(page.Index * PerPage).Take(PerPage).Where(a => !AlbumLibrary.IsSaved(a.Address)).Select(a => (a.Address, a.Title))];

    private void DownloadThisPage(object sender, RoutedEventArgs e)
    {
        if (current is { ShowAlbums: true } page) AlbumDownloader.Add(OnThisPage(page));
    }

    private void DownloadLoaded(object sender, RoutedEventArgs e)
    {
        var albums = ToDownload();
        if (current is { ShowAlbums: true } && albums.Count > 1
            && !Confirm(T("Download albums"), F($"Download {albums.Count} albums to this folder?\n{AlbumLibrary.DownloadFolder}"))) return;
        AlbumDownloader.Add(albums);
    }

    private void DownloadWhileLoading(object sender, RoutedEventArgs e) => DownloadAll(readFirst: false);

    private void DownloadAfterLoading(object sender, RoutedEventArgs e) => DownloadAll(readFirst: true);

    private void DownloadAll(bool readFirst)
    {
        if (current is not { } page) return;
        if (Confirm(T("Download all albums"), F($"Load every album of this list and download them to this folder?\n{AlbumLibrary.DownloadFolder}\n\n")
            + F($"A large site can take hours and a lot of disk space.{FreeSpace()} You can stop at any time and continue later.")))
            AlbumDownloader.AddAll(page.Data, readFirst);
    }

    private bool Confirm(string title, string text) =>
        MessageBox.Show(Window.GetWindow(this)!, text, title, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK;

    private static string FreeSpace()
    {
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(AlbumLibrary.DownloadFolder))!);
            return F($" Drive {drive.Name.TrimEnd('\\')} has {drive.AvailableFreeSpace / (1 << 30):N0} GB free.");
        }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return ""; } // A network folder.
    }

    private void ShowDownload(bool log = true)
    {
        DownloadBar.Visibility = AlbumDownloader.Status.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadText.Text = AlbumDownloader.Status;
        DownloadText.ToolTip = AlbumDownloader.Status;
        DownloadProgress.Value = AlbumDownloader.Progress;
        DownloadProgress.Visibility = AlbumDownloader.Running ? Visibility.Visible : Visibility.Collapsed;
        (DownloadBarButton.Content, DownloadBarButton.Tag) = AlbumDownloader.Running ? (T("Stop"), "\uE71A") : (T("Open folder"), "\uE838");
        if (log && !AlbumDownloader.Running && AlbumDownloader.Status.Length > 0) Log(AlbumDownloader.Status);
    }

    private void DownloadBarClicked(object sender, RoutedEventArgs e)
    {
        if (AlbumDownloader.Running) AlbumDownloader.Cancel();
        else OpenFolder(AlbumLibrary.DownloadFolder);
    }

    // ---- More menu

    private void ShowMore(object sender, RoutedEventArgs e)
    {
        MoreButton.ContextMenu!.PlacementTarget = MoreButton;
        MoreButton.ContextMenu.Placement = PlacementMode.Bottom;
        MoreButton.ContextMenu.IsOpen = true;
    }

    private void OpenDownloads(object sender, RoutedEventArgs e) => OpenFolder(AlbumLibrary.DownloadFolder);

    private void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            AppInfo.Open(folder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Log(F($"Couldn't open the folder: {e.Message}"));
        }
    }

    private void ChangeDownloads(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = T("Choose where to save albums") };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        AppSettings.Current.AlbumFolder = dialog.FolderName;
        AppSettings.Current.SaveSoon();
        Log(F($"New albums will be saved in {dialog.FolderName}. Albums you already have stay where they are."));
    }

    private void CheckOnOpenClicked(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.CheckAlbumsOnOpen = CheckOnOpen.IsChecked;
        AppSettings.Current.SaveSoon();
        _ = AutoUpdate();
        if (current is null)
        {
            ShowStartInfo();
            ShowGrid(keepScroll: true);
        }
    }

    private void VideosClicked(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.DownloadVideos = VideosItem.IsChecked;
        AppSettings.Current.SaveSoon();
        ShowDownloadButton();
    }

    private void ShortNamesClicked(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.ShortAlbumNames = ShortNamesItem.IsChecked;
        AppSettings.Current.SaveSoon();
        if (current is not null) PageTitle.Text = current.Data.Name;
        ShowGrid(keepScroll: true);
    }

    private void KeepLoadingClicked(object sender, RoutedEventArgs e)
    {
        AppSettings.Current.KeepLoadingAlbums = KeepLoadingItem.IsChecked;
        AppSettings.Current.SaveSoon();
        if (current is not null) _ = KeepLoading(current);
    }

    private void ShowStatus(object sender, RoutedEventArgs e)
    {
        // For an album, show the list it was opened from.
        if (history.Prepend(current).OfType<OpenPage>().FirstOrDefault(p => !p.Data.InsideAlbum) is { } page) ShowStatus(page.Data);
        else Tell(T("Open a saved page first, or use the button on its card."));
    }

    /// <summary>Shows what is saved for a page, and lets the user check or remove it.</summary>
    private async void ShowStatus(SavedPage page)
    {
        var window = new StatusWindow(page) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
        if (window.Choice == StatusChoice.Check)
        {
            if (checking is null) _ = Check([page]);
            else Tell(T("Another check is running. Stop it first."));
            return;
        }
        if (window.Choice is not (StatusChoice.Remove or StatusChoice.RemoveWithDownloads)) return;
        var withDownloads = window.Choice == StatusChoice.RemoveWithDownloads;
        var downloaded = page.Albums.Select(a => a.Address).Append(page.Requested).Any(a => AlbumLibrary.FindDownload(a) is not null);
        await Remove(F($"Deleting {page.Name}"), (progress, stop) => AlbumLibrary.ForgetAsync(page, withDownloads, progress, stop), result =>
        {
            var moved = result.Albums > 0 ? F($"{AlbumDownloader.Count(result.Albums, "album")} with {AlbumDownloader.Count(result.Files, "file")} moved to the Recycle Bin.") : "";
            var rest = result.Stopped ? T("The page and its other albums are still here.")
                : result.Kept.Count > 0 ? F($"{AlbumDownloader.Count(result.Kept.Count, "folder")} couldn't be deleted, for example {result.Kept[0]}.")
                : withDownloads || !downloaded ? T("The page is removed.") : T("The page is removed. Downloaded albums are still on your disk.");
            return $"{moved} {rest}".Trim();
        });
    }

    /// <summary>Deletes with a window that shows the progress. Until it closes, nothing else runs, so all numbers are right afterwards.</summary>
    private async Task Remove(string heading, Func<IProgress<RemovalStep>, CancellationToken, Task<RemovalResult>> work, Func<RemovalResult, string> summary)
    {
        if (removing) return;
        removing = true; // Automatic updates wait.
        try
        {
            checking?.Cancel();
            while (checking is not null) await Task.Delay(50);
            if (AlbumDownloader.Running)
            {
                Tell(T("A download is running. Stop it before removing a page."));
                return;
            }
            opening?.Cancel();
            StopWaiting();
            ShowStart();
            var window = new RemoveWindow(heading, work, summary) { Owner = Window.GetWindow(this) };
            window.ShowDialog();
            if (window.Result.Albums > 0) AlbumDownloader.ClearStatus(); // Its numbers are no longer right.
            ShowStart();
            var text = $"{heading}: {summary(window.Result)}";
            if (window.Result.Kept.Count > 0) Tell(text);
            else Log(text);
        }
        finally { removing = false; }
    }

    private bool removing;

    private async void ClearSaved(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this)!, T("Remove all recent pages, including pinned ones, and the images saved to show them faster? Downloaded albums stay on your disk."),
            T("Clear recent pages"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        await Remove(T("Clear recent pages"), AlbumLibrary.ClearAsync,
            result => result.Stopped ? T("The recent pages are still here.") : T("All recent pages are removed. Downloaded albums are still on your disk."));
    }
}

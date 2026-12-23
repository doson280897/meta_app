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
}

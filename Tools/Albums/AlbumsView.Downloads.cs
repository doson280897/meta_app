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

// Choosing what to download and showing how far it is.
public partial class AlbumsView
{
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
        DownloadText.Text = AlbumDownloader.Paused ? $"{T("Paused")}  ·  {AlbumDownloader.Status}" : AlbumDownloader.Status;
        DownloadText.ToolTip = DownloadText.Text;
        PauseButton.Visibility = AlbumDownloader.Running ? Visibility.Visible : Visibility.Collapsed;
        (PauseButton.Content, PauseButton.Tag) = AlbumDownloader.Paused ? (T("Resume"), "\uE768") : (T("Pause"), "\uE769");
        DownloadProgress.Value = AlbumDownloader.Progress;
        DownloadProgress.Visibility = AlbumDownloader.Running ? Visibility.Visible : Visibility.Collapsed;
        (DownloadBarButton.Content, DownloadBarButton.Tag) = AlbumDownloader.Running ? (T("Stop"), "\uE71A") : (T("Open folder"), "\uE838");
        if (log && !AlbumDownloader.Running && AlbumDownloader.Status.Length > 0) Log(AlbumDownloader.Status);
    }

    private void PauseDownload(object sender, RoutedEventArgs e) => AlbumDownloader.SetPaused(!AlbumDownloader.Paused);

    private void DownloadBarClicked(object sender, RoutedEventArgs e)
    {
        if (AlbumDownloader.Running) AlbumDownloader.Cancel();
        else OpenFolder(AlbumLibrary.DownloadFolder);
    }
}

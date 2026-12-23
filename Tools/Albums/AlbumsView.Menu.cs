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

// The menu with options, and removing pages.
public partial class AlbumsView
{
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

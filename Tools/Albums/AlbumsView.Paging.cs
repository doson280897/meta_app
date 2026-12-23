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

// Pages of albums, rows and loading more of a list.
public partial class AlbumsView
{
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
}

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

// Showing a page: start screen, layout and tiles.
public partial class AlbumsView
{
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
}

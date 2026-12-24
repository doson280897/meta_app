using System.Windows;
using System.Windows.Controls;
using MetaApp.Core;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Albums;

public enum StatusChoice { None, Check, Remove, RemoveWithDownloads }

/// <summary>Shows what is saved for one page. The caller does what the user chose.</summary>
public partial class StatusWindow : Window
{
    public StatusChoice Choice { get; private set; }

    public StatusWindow(SavedPage page)
    {
        InitializeComponent();
        Centered.Keep(this);
        PageName.Text = page.Name;
        PageName.ToolTip = page.Title;
        Address.Text = page.Requested.IsFile ? page.Requested.LocalPath : page.Requested.AbsoluteUri;
        var albums = page.Albums.Count;
        if (albums > 0) Fact(T("Albums"), $"{albums:N0}{(page.Next is null ? "" : T(" so far, the list isn't fully loaded"))}");
        else Fact(T("Images"), $"{page.Images.Count:N0}");
        var known = Fact(T("Images known"), "…");
        var downloaded = Fact(T("Downloaded"), "…");
        var waiting = AlbumLibrary.CountNotDownloaded(page.New);
        var updated = page.NewImages.Keys.Count(k => !AlbumLibrary.IsSaved(new Uri(k)));
        Fact(T("New"), waiting + updated == 0 ? T("Nothing new") : string.Join(", ", new[]
        {
            waiting > 0 ? AlbumDownloader.Count(waiting, "new album") : "",
            updated > 0 ? F($"{AlbumDownloader.Count(updated, "album")} with new images") : "",
        }.Where(t => t.Length > 0)));
        Fact(T("Last checked"), page.Checked == default ? T("Never") : page.Checked.ToLocalTime().ToString("g"));
        var data = Fact(T("Saved data"), "…");
        if (AlbumDownloader.Running)
        {
            RemoveButton.IsEnabled = false;
            Note.Text = T("A download is running. Stop it to remove this page.");
        }
        Loaded += async (_, _) =>
        {
            var status = await AlbumLibrary.StatusAsync(page);
            known.Text = albums > 0 ? F($"In {status.Read:N0} of {AlbumDownloader.Count(albums, "album")}") : T("Yes");
            downloaded.Text = status.Downloaded == 0 ? T("None")
                : $"{AlbumDownloader.Count(status.Downloaded, "album")}, {AlbumDownloader.Count(status.Files, "file")}"
                    + (status.Complete < status.Downloaded ? F($" ({status.Downloaded - status.Complete} not complete)") : "");
            data.Text = Size(status.DataSize);
            if (status.OwnDownloads == 0) return;
            DeleteFiles.IsEnabled = true;
            DeleteFiles.Content = F($"Also move {AlbumDownloader.Count(status.OwnDownloads, "downloaded album")} ({Size(status.DownloadSize)}) to the Recycle Bin");
        };
    }

    private TextBlock Fact(string name, string value)
    {
        var row = Facts.RowDefinitions.Count;
        Facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBlock { Text = name, Margin = new Thickness(0, 6, 0, 6) };
        label.SetResourceReference(StyleProperty, "Muted");
        var text = new TextBlock { Text = value, FontSize = 13, Margin = new Thickness(0, 6, 0, 6), TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(label, row);
        Grid.SetRow(text, row);
        Grid.SetColumn(text, 1);
        Facts.Children.Add(label);
        Facts.Children.Add(text);
        return text;
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):N1} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):N1} MB",
        _ => $"{Math.Ceiling(bytes / 1024.0):N0} KB",
    };

    private void Check(object sender, RoutedEventArgs e) => Finish(StatusChoice.Check);

    private void Remove(object sender, RoutedEventArgs e) =>
        Finish(DeleteFiles.IsChecked == true ? StatusChoice.RemoveWithDownloads : StatusChoice.Remove);

    private void Finish(StatusChoice choice)
    {
        Choice = choice;
        Close();
    }
}

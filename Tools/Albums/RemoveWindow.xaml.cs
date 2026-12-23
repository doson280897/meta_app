using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Albums;

/// <summary>Deletes and shows how far it is. It is shown as a dialog and stays until the end, so nothing else changes the albums meanwhile.</summary>
public partial class RemoveWindow : Window
{
    private readonly CancellationTokenSource stop = new();
    private bool finished;

    /// <summary>What happened. Set once the window is closed.</summary>
    public RemovalResult Result { get; private set; } = new();

    /// <param name="summary">Says what happened in one line.</param>
    public RemoveWindow(string heading, Func<IProgress<RemovalStep>, CancellationToken, Task<RemovalResult>> work, Func<RemovalResult, string> summary)
    {
        InitializeComponent();
        Heading.Text = heading;
        // The last reports may arrive after the end.
        var progress = new Progress<RemovalStep>(step => { if (!finished) Show(step); });
        Loaded += async (_, _) =>
        {
            try { Result = await work(progress, stop.Token); }
            finally { finished = true; }
            Heading.Text = Result.Stopped ? T("Deleting stopped") : T("Deleting finished");
            Summary.Text = summary(Result);
            if (!Result.Stopped) (Bar.Value, Percent.Text) = (1, "100%");
            Item.Visibility = Hint.Visibility = StopButton.Visibility = Visibility.Collapsed;
            CloseButton.Visibility = Visibility.Visible;
            CloseButton.Focus();
        };
    }

    private void Show(RemovalStep step)
    {
        Bar.Value = step.Part;
        Percent.Text = $"{Math.Floor(step.Part * 100):N0}%";
        Summary.Text = step.Albums > 0
            ? F($"{step.Done:N0} of {AlbumDownloader.Count(step.Albums, "album")} deleted, {AlbumDownloader.Count(step.Files, "file")}")
            : T("Deleting saved lists and previews…");
        Item.Text = step.Name;
    }

    private void StopClicked(object sender, RoutedEventArgs e)
    {
        StopButton.IsEnabled = false;
        StopButton.Content = T("Stopping…");
        stop.Cancel();
    }

    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!finished) e.Cancel = true;
    }
}

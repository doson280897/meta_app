using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using MetaApp.Core;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools;

public partial class HelpView : UserControl
{
    public HelpView()
    {
        InitializeComponent();
        Set(VersionText, TextBlock.TextProperty, () => F($"Version {AppInfo.Version}"));
        ShowUpdate(() => F($"Version {AppInfo.Version}"), () => T("Looks on GitHub for a newer version. Your settings and files stay."), () => T("Check for updates"));
    }

    // ---- Updates

    private NewVersion? found;
    private CancellationTokenSource? loading;

    private void ShowUpdate(Func<string> title, Func<string> text, Func<string> button)
    {
        Set(UpdateTitle, TextBlock.TextProperty, title);
        Set(UpdateText, TextBlock.TextProperty, text);
        Set(UpdateButton, ContentProperty, button);
    }

    private async void UpdateClicked(object sender, RoutedEventArgs e)
    {
        if (loading is not null) loading.Cancel();
        else if (found is null) await Find();
        else await Install(found);
    }

    private async Task Find()
    {
        UpdateButton.IsEnabled = false;
        ShowUpdate(() => T("Checking…"), () => "", () => T("Check for updates"));
        try
        {
            found = await AppUpdate.FindAsync();
            if (found is not { } version) ShowUpdate(() => T("You have the newest version"), () => F($"Version {AppInfo.Version}"), () => T("Check for updates"));
            else Offer(version, () => F($"{version.Size / 1048576.0:N0} MB. The app restarts by itself afterwards."));
        }
        catch (Exception error) when (IsExpected(error)) { ShowUpdate(() => T("Couldn't check for updates"), () => error.Message, () => T("Try again")); }
        UpdateButton.IsEnabled = true;
    }

    private void Offer(NewVersion version, Func<string> text)
    {
        ShowUpdate(() => F($"Version {version.Version} is available"), text, () => T("Update now"));
        NewsButton.Visibility = Visibility.Visible;
    }

    private async Task Install(NewVersion version)
    {
        if (!AppUpdate.IsPossible)
        {
            Offer(version, () => T("This is a development version. Update it with git."));
            return;
        }
        if (IsBusy())
        {
            Offer(version, () => T("Album downloads are running. Stop them first, or wait until they are done."));
            return;
        }
        loading = new();
        UpdateBar.Value = 0;
        UpdateBar.Visibility = Visibility.Visible;
        var progress = new Progress<double>(part =>
        {
            if (loading is null) return;
            UpdateBar.Value = part;
            Set(UpdateText, TextBlock.TextProperty, () => F($"{part * version.Size / 1048576:N0} of {version.Size / 1048576.0:N0} MB"));
        });
        ShowUpdate(() => F($"Downloading version {version.Version}"), () => "", () => T("Cancel"));
        try
        {
            await AppUpdate.DownloadAsync(version, progress, loading.Token);
            // Something may have started meanwhile.
            if (IsBusy()) Offer(version, () => T("Album downloads are running. Stop them first, or wait until they are done."));
            else
            {
                AppSettings.Current.FlushSave();
                Albums.AlbumLibrary.FlushSaves();
                AppUpdate.Install();
                Application.Current.Shutdown();
            }
        }
        catch (OperationCanceledException) { Offer(version, () => T("The download was stopped.")); }
        catch (Exception error) when (IsExpected(error)) { Offer(version, () => F($"Not updated: {error.Message}")); }
        UpdateBar.Visibility = Visibility.Collapsed;
        loading.Dispose();
        loading = null;
    }

    private static bool IsBusy() => Albums.AlbumDownloader.Running;

    private static bool IsExpected(Exception e) => e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception;

    private void ShowNews(object sender, RoutedEventArgs e)
    {
        // Only a web page may be opened from an answer that came over the network.
        if (found is { } version && Uri.TryCreate(version.Page, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps) AppInfo.Open(page.AbsoluteUri);
    }

    // ---- Contact

    private void SendEmail(object sender, RoutedEventArgs e)
    {
        try
        {
            AppInfo.Open($"mailto:{AppInfo.ContactEmail}");
            Set(Status, TextBlock.TextProperty, () => "");
        }
        catch (Win32Exception)
        {
            Set(Status, TextBlock.TextProperty, () => T("Couldn't open an email app. Copy the address instead."));
        }
    }

    private void CopyAddress(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(AppInfo.ContactEmail);
            Set(Status, TextBlock.TextProperty, () => T("Email address copied."));
        }
        catch (ExternalException)
        {
            Set(Status, TextBlock.TextProperty, () => T("Another app is using the clipboard. Try again."));
        }
    }
}

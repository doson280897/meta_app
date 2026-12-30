using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko;

public partial class HelpView : UserControl
{
    public HelpView()
    {
        InitializeComponent();
        Set(VersionText, TextBlock.TextProperty, () => F($"Version {AppInfo.Version}"));
        ShowUpdate();
        UpdateWatch.Changed += ShowUpdate;
        AppSettings.Replaced += ShowUpdate;
    }

    // ---- Updates

    private void ShowUpdate()
    {
        Set(UpdateTitle, TextBlock.TextProperty, () => UpdateWatch.Found is { } found ? F($"Version {found.Version} is available") : T("Software update"));
        Set(UpdateText, TextBlock.TextProperty, () => AppSettings.Current.CheckForUpdates
            ? T("Looks on GitHub every few hours and shows a red dot at the bottom right when there is a newer version.") : T("Only checks when you ask. You can change that in the update window."));
        Set(UpdateButton, ContentProperty, () => UpdateWatch.Found is { } found ? F($"Update to {found.Version}") : T("Check for updates"));
    }

    private void OpenUpdate(object sender, RoutedEventArgs e) => AppUpdateWindow.Open(Window.GetWindow(this)!);

    // ---- About

    private void ShowLicenses(object sender, RoutedEventArgs e) => new LicensesWindow { Owner = Window.GetWindow(this) }.ShowDialog();

    private void OpenPrivacy(object sender, RoutedEventArgs e) =>
        AppInfo.Open($"{AppInfo.SourcePage}/blob/main/PRIVACY.md{(IsVietnamese ? "#quyền-riêng-tư" : "")}");

    private void OpenSource(object sender, RoutedEventArgs e) => AppInfo.Open(AppInfo.SourcePage);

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

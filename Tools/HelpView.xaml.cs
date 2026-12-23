using System.ComponentModel;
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
    }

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

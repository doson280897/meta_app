using System.Windows;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace MetaApp.Web;

/// <summary>A window that a page opened, such as "Sign in with Google". It can answer the page and close itself.</summary>
internal sealed class SmallWindow : Window
{
    private readonly WebView2 browser = new();

    public SmallWindow(Window owner, uint width, uint height)
    {
        (Owner, WindowStartupLocation, ShowInTaskbar) = (owner, WindowStartupLocation.CenterOwner, false);
        (Width, Height) = (Math.Clamp(width, 480, 1100), Math.Clamp(height, 640, 800));
        Content = browser;
        Closed += (_, _) => browser.Dispose();
    }

    /// <summary>Makes the browser with the same account as the page.</summary>
    public async Task<CoreWebView2> OpenAsync(CoreWebView2Environment environment, CoreWebView2ControllerOptions options)
    {
        Show();
        await browser.EnsureCoreWebView2Async(environment, options);
        var page = browser.CoreWebView2;
        page.Settings.AreDevToolsEnabled = page.Settings.IsPasswordAutosaveEnabled = page.Settings.IsGeneralAutofillEnabled = false;
        // The address tells whose page asks for a password.
        void ShowAddress() => Title = WebSite.Secure(page.Source) is { } address ? $"{address.Host}  ·  {page.DocumentTitle}" : page.DocumentTitle;
        page.SourceChanged += (_, _) => ShowAddress();
        page.DocumentTitleChanged += (_, _) => ShowAddress();
        page.NavigationStarting += (_, e) => e.Cancel = e.Uri != "about:blank" && WebSite.Secure(e.Uri) is null;
        page.WindowCloseRequested += (_, _) => Close();
        return page;
    }
}

using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MetaApp.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.YouTube;

/// <summary>
/// YouTube's own web page. The account and the guest have separate storage: the account stays signed in on this PC, and nothing of the guest is kept.
/// A video goes on while another tool is open.
/// </summary>
public partial class YouTubeView : UserControl
{
    private static YouTubeView? current;
    private static CoreWebView2Environment? environment;

    private WebView2? browser;
    private bool guest;

    /// <summary>Whether something can be heard. For the card on the main page.</summary>
    public static bool IsPlaying => current?.browser?.CoreWebView2 is { IsDocumentPlayingAudio: true };

    /// <summary>The browser's processes, which do nearly all of the work.</summary>
    public static IReadOnlyList<int> Processes
    {
        get
        {
            if (current?.browser?.CoreWebView2 is null || environment is null) return [];
            try { return [.. environment.GetProcessInfos().Select(p => p.ProcessId)]; }
            catch (Exception error) when (error is COMException or InvalidOperationException) { return []; } // It just ended.
        }
    }

    public YouTubeView()
    {
        current = this;
        InitializeComponent();
        ShowStart();
        Appearance.Changed += UseTheme;
        FullScreen.Changed += () => Toolbar.Visibility = FullScreen.On ? Visibility.Collapsed : Visibility.Visible;
        // A shortcut can open another tool while a video fills the screen.
        Unloaded += (_, _) =>
        {
            if (!FullScreen.On) return;
            FullScreen.Set(false);
            _ = browser?.CoreWebView2?.ExecuteScriptAsync("document.exitFullscreen()");
        };
    }

    // ---- The choice

    private void ShowStart(Func<string>? problem = null, bool missing = false)
    {
        var known = AppSettings.Current.YouTubeSignedIn;
        Set(AccountText, TextBlock.TextProperty, () => known ? T("Your account") : T("Sign in"));
        if (problem is not null) Set(ProblemText, TextBlock.TextProperty, problem);
        ProblemPanel.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        GetButton.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        StartPage.Visibility = Visibility.Visible;
        BrowserPage.Visibility = Visibility.Collapsed;
    }

    private async void StartAccount(object sender, RoutedEventArgs e) => await Start(asGuest: false);

    private async void StartGuest(object sender, RoutedEventArgs e) => await Start(asGuest: true);

    private async Task Start(bool asGuest)
    {
        if (browser is not null) return;
        guest = asGuest;
        ShowWho();
        BackButton.IsEnabled = ForwardButton.IsEnabled = false;
        StartPage.Visibility = Visibility.Collapsed;
        BrowserPage.Visibility = Visibility.Visible;
        var made = browser = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Transparent };
        try
        {
            CoreWebView2Environment.GetAvailableBrowserVersionString();
            environment ??= await CoreWebView2Environment.CreateAsync(null, Path.Combine(AppInfo.DataFolder, "youtube"), new CoreWebView2EnvironmentOptions { Language = IsVietnamese ? "vi" : "en" });
            if (browser != made) return; // Closed meanwhile.
            var options = environment.CreateCoreWebView2ControllerOptions();
            options.ProfileName = asGuest ? "Guest" : "Account";
            options.IsInPrivateModeEnabled = asGuest;
            Place.Child = made;
            await made.EnsureCoreWebView2Async(environment, options);
            if (browser != made) return;
            Prepare(made.CoreWebView2);
            await CountNetwork(made.CoreWebView2);
            if (browser != made) return;
            made.CoreWebView2.Navigate(asGuest || AppSettings.Current.YouTubeSignedIn ? Sites.Home : Sites.SignIn);
        }
        catch (WebView2RuntimeNotFoundException) { Close(() => T("YouTube needs Microsoft Edge WebView2, a free part of Windows that is missing on this PC."), missing: true); }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or DllNotFoundException)
        {
            if (browser != made) return;
            ErrorLog.Write(error, "YouTube wasn't opened");
            environment = null;
            Close(() => F($"YouTube couldn't be opened. {error.Message}"));
        }
    }

    private void GetRuntime(object sender, RoutedEventArgs e) => AppInfo.Open("https://developer.microsoft.com/microsoft-edge/webview2/consumer/");

    // ---- The browser

    private void Prepare(CoreWebView2 page)
    {
        page.Settings.AreDevToolsEnabled = false;
        page.Settings.IsStatusBarEnabled = false;
        page.Settings.IsPasswordAutosaveEnabled = false;
        page.Settings.IsGeneralAutofillEnabled = false;
        UseTheme();
        page.HistoryChanged += (_, _) => (BackButton.IsEnabled, ForwardButton.IsEnabled) = (page.CanGoBack, page.CanGoForward);
        page.ContainsFullScreenElementChanged += (_, _) => FullScreen.Set(page.ContainsFullScreenElement && IsLoaded);
        page.NavigationStarting += (_, e) =>
        {
            if (e.Uri == "about:blank" || Sites.StaysHere(e.Uri, page.Source)) return;
            e.Cancel = true;
            if (e.IsUserInitiated) OpenOutside(e.Uri);
        };
        page.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (Sites.IsYouTube(e.Uri) && Sites.StaysHere(e.Uri, null)) page.Navigate(e.Uri);
            else if (e.IsUserInitiated) OpenOutside(e.Uri);
        };
        page.NavigationCompleted += async (_, _) =>
        {
            if (guest || !Sites.IsYouTube(page.Source)) return;
            try
            {
                var cookies = await page.CookieManager.GetCookiesAsync(Sites.Home);
                RememberAccount(cookies.Any(c => c.Name is "LOGIN_INFO" or "SAPISID"));
            }
            catch (Exception error) when (error is COMException or InvalidOperationException) { } // Closed meanwhile.
        };
        page.ProcessFailed += (_, e) =>
        {
            // The other kinds start again by themselves.
            if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) environment = null;
            Dispatcher.BeginInvoke(() => Close(() => T("YouTube stopped unexpectedly. Please open it again.")));
        };
    }

    /// <summary>Adds the page's traffic to what the app uses. Windows itself tells it only to administrators.</summary>
    private static async Task CountNetwork(CoreWebView2 page)
    {
        page.GetDevToolsProtocolEventReceiver("Network.dataReceived").DevToolsProtocolEventReceived += (_, e) =>
        {
            using var data = JsonDocument.Parse(e.ParameterObjectAsJson);
            AppUsage.CountNetwork(data.RootElement.GetProperty("encodedDataLength").GetInt64(), 0);
        };
        page.GetDevToolsProtocolEventReceiver("Network.requestWillBeSent").DevToolsProtocolEventReceived += (_, e) =>
        {
            using var data = JsonDocument.Parse(e.ParameterObjectAsJson);
            var request = data.RootElement.GetProperty("request");
            var address = request.GetProperty("url").GetString()!;
            if (!address.StartsWith("http", StringComparison.Ordinal)) return; // Pictures inside the page itself.
            var size = address.Length + request.GetProperty("headers").GetRawText().Length;
            if (request.TryGetProperty("postData", out var body)) size += body.GetString()!.Length;
            AppUsage.CountNetwork(0, size);
        };
        // Without the buffers the browser would keep a copy of what it loads.
        await page.CallDevToolsProtocolMethodAsync("Network.enable", """{"maxTotalBufferSize":0,"maxResourceBufferSize":0}""");
    }

    private static void OpenOutside(string address)
    {
        if (Sites.IsWebPage(address)) AppInfo.Open(address);
    }

    private void RememberAccount(bool signedIn)
    {
        if (AppSettings.Current.YouTubeSignedIn == signedIn) return;
        AppSettings.Current.YouTubeSignedIn = signedIn;
        AppSettings.Current.SaveSoon();
        ShowWho();
    }

    private void ShowWho()
    {
        var (visitor, signedIn) = (guest, AppSettings.Current.YouTubeSignedIn);
        Set(WhoText, TextBlock.TextProperty, () => visitor ? T("Guest") : signedIn ? T("Your account") : T("Not signed in"));
        SignOutButton.Visibility = !visitor && signedIn ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UseTheme()
    {
        if (browser?.CoreWebView2 is { } page) page.Profile.PreferredColorScheme = Appearance.IsDark ? CoreWebView2PreferredColorScheme.Dark : CoreWebView2PreferredColorScheme.Light;
    }

    /// <summary>Ends the browser, which also frees its memory and forgets a guest.</summary>
    private void Close(Func<string>? problem = null, bool missing = false)
    {
        FullScreen.Set(false);
        var old = browser;
        browser = null;
        Place.Child = null;
        old?.Dispose();
        ShowStart(problem, missing);
    }

    private void GoBack(object sender, RoutedEventArgs e) => browser?.CoreWebView2?.GoBack();

    private void GoForward(object sender, RoutedEventArgs e) => browser?.CoreWebView2?.GoForward();

    private void Reload(object sender, RoutedEventArgs e) => browser?.CoreWebView2?.Reload();

    private void GoToStart(object sender, RoutedEventArgs e) => browser?.CoreWebView2?.Navigate(Sites.Home);

    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    private async void SignOut(object sender, RoutedEventArgs e)
    {
        if (browser?.CoreWebView2 is not { } page) return;
        if (MessageBox.Show(Window.GetWindow(this)!, T("Sign out of YouTube on this PC?"), T("Sign out"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try { await page.Profile.ClearBrowsingDataAsync(); }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            Close(() => F($"YouTube couldn't be opened. {error.Message}"));
            return;
        }
        RememberAccount(false);
        Close();
    }
}

using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Tooliko.Core;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using static Tooliko.Core.Texts;

namespace Tooliko.Web;

/// <summary>
/// The page of a web site, after asking who wants to use it. The account and the guest have separate storage:
/// the account stays signed in on this PC, and nothing of the guest is kept. Sound goes on while another tool is open.
/// </summary>
public partial class WebToolView : UserControl
{
    private readonly WebSite site;
    /// <summary>Notices signing in on sites that don't open another page for it.</summary>
    private readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromSeconds(1.5) };
    /// <summary>While a video fills the screen: the next one can have another frame rate.</summary>
    private readonly DispatcherTimer matching = new() { Interval = TimeSpan.FromSeconds(4) };
    private bool measuring;
    private CoreWebView2Environment? environment;
    private WebView2? browser;
    private bool guest;
    /// <summary>Whether the site opens together with this page, without asking.</summary>
    private bool startAgain = true;
    /// <summary>How many times in a row the page offered to sign in although an account is saved.</summary>
    private int offers;
    private readonly List<SmallWindow> windows = [];

    internal bool IsPlaying => browser?.CoreWebView2 is { IsDocumentPlayingAudio: true };

    internal IReadOnlyList<int> Processes => browser?.CoreWebView2 is null || environment is null ? [] : [.. environment.GetProcessInfos().Select(p => p.ProcessId)];

    public WebToolView(WebSite site)
    {
        this.site = site;
        site.View = this;
        InitializeComponent();
        TitleText.Text = site.Name;
        GuestButton.Visibility = site.Guests ? Visibility.Visible : Visibility.Collapsed;
        AccountButton.Margin = site.Guests ? new(0, 0, 6, 0) : default;
        Set(HomeButton, ToolTipProperty, () => F($"{site.Name} home"));
        Set(HomeButton, System.Windows.Automation.AutomationProperties.NameProperty, () => F($"{site.Name} home"));
        Set(CloseButton, ContentProperty, () => F($"Close {site.Name}"));
        Set(OpeningText, TextBlock.TextProperty, () => F($"Opening {site.Name}…"));
        ShowStart();
        Place.SizeChanged += (_, _) => Fit();
        watch.Tick += async (_, _) => await CheckAccount();
        Appearance.Changed += UseTheme;
        FullScreen.Changed += () =>
        {
            Toolbar.Visibility = FullScreen.On ? Visibility.Collapsed : Visibility.Visible;
            if (FullScreen.On && IsLoaded && AppSettings.Current.MatchScreen)
            {
                matching.Start();
                _ = MatchScreen();
            }
            else if (matching.IsEnabled)
            {
                matching.Stop();
                ScreenRate.Restore();
            }
        };
        matching.Tick += async (_, _) => await MatchScreen();
        // A shortcut can open another tool while a video fills the screen.
        Unloaded += (_, _) =>
        {
            if (!FullScreen.On) return;
            FullScreen.Set(false);
            _ = browser?.CoreWebView2?.ExecuteScriptAsync("document.exitFullscreen()");
        };
        // Who has an account doesn't have to choose each time. After closing it with its own button, the choice is there.
        Loaded += (_, _) =>
        {
            if (startAgain && (!site.Guests || site.SignedIn.Get())) _ = Start(asGuest: false);
        };
    }

    // ---- The choice

    private void ShowStart(Func<string>? problem = null, bool missing = false)
    {
        var known = site.SignedIn.Get();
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
        startAgain = false;
        guest = asGuest;
        ShowWho();
        BackButton.IsEnabled = ForwardButton.IsEnabled = false;
        StartPage.Visibility = Visibility.Collapsed;
        BrowserPage.Visibility = Visibility.Visible;
        var made = browser = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.Transparent };
        try
        {
            CoreWebView2Environment.GetAvailableBrowserVersionString();
            environment = await WebStorage.OpenAsync();
            if (browser != made) return; // Closed meanwhile.
            Place.Child = made;
            await made.EnsureCoreWebView2Async(environment, Options(environment));
            if (browser != made) return;
            Prepare(made.CoreWebView2);
            if (site.PageScript is { } own) await made.CoreWebView2.AddScriptToExecuteOnDocumentCreatedAsync(own);
            await CountNetwork(made.CoreWebView2);
            if (browser != made) return;
            made.CoreWebView2.Navigate(asGuest || site.SignedIn.Get() ? site.Home : site.SignInPage);
            if (site.SignInScript is not null) watch.Start();
        }
        catch (WebView2RuntimeNotFoundException) { Close(() => F($"{site.Name} needs Microsoft Edge WebView2, a free part of Windows that is missing on this PC."), missing: true); }
        catch (Exception error) when (error is COMException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or DllNotFoundException)
        {
            if (browser != made) return;
            ErrorLog.Write(error, $"{site.Name} wasn't opened");
            WebStorage.Forget();
            Close(() => F($"{site.Name} couldn't be opened. {error.Message}"));
        }
    }

    private CoreWebView2ControllerOptions Options(CoreWebView2Environment from)
    {
        var options = from.CreateCoreWebView2ControllerOptions();
        options.ProfileName = guest ? "Guest" : "Account";
        options.IsInPrivateModeEnabled = guest;
        return options;
    }

    private void GetRuntime(object sender, RoutedEventArgs e) => AppInfo.Open("https://developer.microsoft.com/microsoft-edge/webview2/consumer/");

    // ---- While another page is open

    /// <summary>The video or music that the user would mean: what can be heard, or what was heard last.</summary>
    private const string FindMedia = """
        const all = [...document.querySelectorAll('video,audio')].filter(m => m.currentSrc && m.currentTime > 0);
        const m = window.metaAppMedia = all.find(m => !m.paused && !m.muted) || (all.includes(window.metaAppMedia) ? window.metaAppMedia : null) || all.find(m => !m.paused) || all[0];
        """;

    private sealed record Media(bool Paused, double At, double Length, string Title, string Artist);

    internal async Task<RunningWork?> WorkAsync()
    {
        if (browser is not { } mine) return null;
        void End()
        {
            Close();
            startAgain = true;
        }
        if (mine.CoreWebView2 is not { } page) return new() { Title = site.Name, Line = F($"Opening {site.Name}…"), Close = End };
        try
        {
            // A page that is busy doesn't answer. Then the next look tells more.
            var answer = await page.ExecuteScriptAsync($$"""
                (() => { {{FindMedia}}
                const d = navigator.mediaSession?.metadata;
                return m ? { Paused: m.paused, At: m.currentTime, Length: isFinite(m.duration) ? m.duration : 0, Title: d?.title || '', Artist: d?.artist || '' } : null })()
                """).WaitAsync(TimeSpan.FromSeconds(2));
            if (browser != mine) return null;
            var media = JsonSerializer.Deserialize<Media>(answer);
            if (media is null)
                return new() { Title = site.Name, Line = guest || site.SignedIn.Get() ? T("Nothing is playing") : T("Not signed in"), Close = End };
            var time = media.Length > 0 ? $"{Format.Clock(media.At)} / {Format.Clock(media.Length)}" : Format.Clock(media.At);
            return new()
            {
                Title = media.Title.Length > 0 ? media.Title : page.DocumentTitle, Line = media.Artist.Length > 0 ? $"{time}  ·  {media.Artist}" : time,
                Progress = media.Length > 0 ? media.At / media.Length : 0, Close = End, Pause = Pause, Paused = media.Paused,
            };
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or TimeoutException or JsonException)
        {
            return browser == mine ? new() { Title = site.Name, Close = End } : null;
        }

        async Task Pause(bool pause)
        {
            try { await page.ExecuteScriptAsync($$"""(() => { {{FindMedia}} m?.{{(pause ? "pause" : "play")}}() })()"""); }
            catch (Exception error) when (error is COMException or InvalidOperationException) { } // Closed meanwhile.
        }
    }

    // ---- Full screen

    /// <summary>Pictures per second of the largest video that plays, or 0. Lost pictures don't change the result.</summary>
    private const string MeasureVideo = """
        new Promise(done => {
            const v = [...document.querySelectorAll('video')].filter(v => !v.paused && v.videoWidth).sort((a, b) => b.clientWidth - a.clientWidth)[0];
            if (!v?.requestVideoFrameCallback) return done(0);
            const end = setTimeout(() => done(0), 3000), steps = [];
            let first, last;
            const look = (_, m) => {
                if (last && m.mediaTime < last.mediaTime) { first = last = null; steps.length = 0; }
                if (last && m.presentedFrames > last.presentedFrames) steps.push((m.mediaTime - last.mediaTime) / (m.presentedFrames - last.presentedFrames));
                first ??= m;
                last = m;
                const time = m.mediaTime - first.mediaTime;
                if (time < 0.7) return v.requestVideoFrameCallback(look);
                clearTimeout(end);
                const step = steps.sort((a, b) => a - b)[steps.length >> 1];
                done(step > 0 ? Math.round(time / step) / time * v.playbackRate : 0);
            };
            v.requestVideoFrameCallback(look);
        })
        """;

    /// <summary>The usual frame rates. Times in a video are rounded, so what was measured is only near one of them.</summary>
    private static readonly double[] UsualRates = [23.976, 24, 25, 29.97, 30, 48, 50, 59.94, 60, 100, 119.88, 120];

    private async Task MatchScreen()
    {
        if (measuring || browser?.CoreWebView2 is not { } page || Window.GetWindow(this) is not { } window) return;
        measuring = true;
        try
        {
            var answer = await page.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression = MeasureVideo, awaitPromise = true, returnByValue = true }));
            using var read = JsonDocument.Parse(answer);
            if (!read.RootElement.GetProperty("result").TryGetProperty("value", out var value) || !value.TryGetDouble(out var pictures) || pictures <= 0) return;
            // Meanwhile the video can have left the full screen.
            if (!FullScreen.On || !matching.IsEnabled) return;
            var usual = UsualRates.MinBy(r => Math.Abs(r - pictures));
            ScreenRate.Match(new System.Windows.Interop.WindowInteropHelper(window).Handle, Math.Abs(usual - pictures) < pictures * 0.03 ? usual : pictures);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or JsonException or KeyNotFoundException) { } // Closed meanwhile.
        finally { measuring = false; }
    }

    // ---- The browser

    private void Prepare(CoreWebView2 page)
    {
        page.Settings.AreDevToolsEnabled = false;
        page.Settings.IsStatusBarEnabled = false;
        page.Settings.IsPasswordAutosaveEnabled = false;
        page.Settings.IsGeneralAutofillEnabled = false;
        UseTheme();
        Fit();
        page.HistoryChanged += (_, _) => (BackButton.IsEnabled, ForwardButton.IsEnabled) = (page.CanGoBack, page.CanGoForward);
        page.ContainsFullScreenElementChanged += (_, _) => FullScreen.Set(page.ContainsFullScreenElement && IsLoaded);
        page.NavigationStarting += (_, e) =>
        {
            if (e.Uri == "about:blank" || site.StaysHere(e.Uri, page.Source)) return;
            e.Cancel = true;
            if (e.IsUserInitiated) OpenOutside(e.Uri);
        };
        page.NewWindowRequested += async (_, e) =>
        {
            e.Handled = true;
            if (site.OwnWindow(e.Uri)) await OpenWindow(e);
            else if (site.IsHere(e.Uri) && site.StaysHere(e.Uri, null)) page.Navigate(e.Uri);
            else if (e.IsUserInitiated) OpenOutside(e.Uri);
        };
        page.NavigationCompleted += async (_, _) => await CheckAccount();
        page.ProcessFailed += (_, e) =>
        {
            // The other kinds start again by themselves.
            if (e.ProcessFailedKind is not (CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)) return;
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) WebStorage.Forget();
            Dispatcher.BeginInvoke(() => Close(() => F($"{site.Name} stopped unexpectedly. Please open it again.")));
        };
    }

    private async Task CheckAccount()
    {
        if (guest || browser?.CoreWebView2 is not { } page || !site.IsHere(page.Source)) return;
        try
        {
            var cookies = await page.CookieManager.GetCookiesAsync(site.Home);
            if (browser?.CoreWebView2 != page) return;
            var signedIn = site.HasAccount(cookies.Where(c => c.Value.Length > 0).Select(c => c.Name).ToHashSet());
            // The page can offer it for a moment while it loads.
            offers = signedIn && site.SignedOutScript is { } look && await page.ExecuteScriptAsync(look) == "true" ? offers + 1 : 0;
            if (browser?.CoreWebView2 != page) return;
            signedIn &= offers < 6;
            RememberAccount(signedIn);
            if (!signedIn && site.SignInScript is { } script && IsLoaded) await page.ExecuteScriptAsync(script);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { } // Closed meanwhile.
    }

    private async Task OpenWindow(CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (environment is null || Window.GetWindow(this) is not { } owner) return;
        var made = browser;
        using var wait = e.GetDeferral();
        var window = new SmallWindow(owner, e.WindowFeatures.HasSize ? e.WindowFeatures.Width : 0, e.WindowFeatures.HasSize ? e.WindowFeatures.Height : 0);
        windows.Add(window);
        window.Closed += (_, _) => windows.Remove(window);
        try
        {
            var page = await window.OpenAsync(environment, Options(environment));
            if (browser == made) e.NewWindow = page;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or ObjectDisposedException) { window.Close(); } // Closed meanwhile.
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

    private void Fit()
    {
        if (site.LeastWidth > 0 && Place.ActualWidth > 0 && browser?.CoreWebView2 is not null) browser.ZoomFactor = Math.Clamp(Place.ActualWidth / site.LeastWidth, 0.6, 1);
    }

    private static void OpenOutside(string address)
    {
        if (WebSite.IsWebPage(address)) AppInfo.Open(address);
    }

    private void RememberAccount(bool signedIn)
    {
        if (site.SignedIn.Get() == signedIn) return;
        site.SignedIn.Set(signedIn);
        AppSettings.Current.SaveSoon();
        ShowWho();
    }

    private void ShowWho()
    {
        var (visitor, signedIn) = (guest, site.SignedIn.Get());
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
        watch.Stop();
        foreach (var window in windows.ToList()) window.Close();
        var old = browser;
        browser = null;
        Place.Child = null;
        old?.Dispose();
        ShowStart(problem, missing);
    }

    private void GoBack(object sender, RoutedEventArgs e) => browser?.CoreWebView2?.GoBack();

    private void GoForward(object sender, RoutedEventArgs e) => browser?.CoreWebView2?.GoForward();

    private void Reload(object sender, RoutedEventArgs e) => browser?.CoreWebView2?.Reload();

    private void GoToStart(object sender, RoutedEventArgs e) => browser?.CoreWebView2?.Navigate(site.Home);

    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    internal void CloseForGood() => Close();

    private async void SignOut(object sender, RoutedEventArgs e)
    {
        if (browser?.CoreWebView2 is not { } page) return;
        if (MessageBox.Show(Window.GetWindow(this)!, F($"Sign out of {site.Name} on this PC?"), T("Sign out"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        try
        {
            // Only this site, because the other tools use the same storage.
            foreach (var cookie in (await page.CookieManager.GetCookiesAsync(null)).Where(c => site.IsAccountCookie(c.Domain.TrimStart('.')))) page.CookieManager.DeleteCookie(cookie);
            var origin = new Uri(site.Home).GetLeftPart(UriPartial.Authority);
            await page.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin", JsonSerializer.Serialize(new { origin, storageTypes = "all" }));
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            Close(() => F($"{site.Name} couldn't be opened. {error.Message}"));
            return;
        }
        RememberAccount(false);
        Close();
    }
}

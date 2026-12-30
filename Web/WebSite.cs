using System.Runtime.InteropServices;
using Tooliko.Core;

namespace Tooliko.Web;

/// <summary>A web site that a tool shows, and what it needs to know about it.</summary>
public sealed class WebSite
{
    public required string Name { get; init; }
    public required string Home { get; init; }
    /// <summary>The page to start with when nobody is signed in.</summary>
    public required string SignInPage { get; init; }
    /// <summary>A script that shows the sign-in form of the site, unless it is open. It runs until somebody is signed in, so the site can't be used without an account.</summary>
    public string? SignInScript { get; init; }
    /// <summary>A script that tells whether the page offers to sign in. Then a saved account isn't valid any more, whatever the cookies say.</summary>
    public string? SignedOutScript { get; init; }
    /// <summary>Runs in every page before the page's own scripts.</summary>
    public string? PageScript { get; init; }
    /// <summary>The width that the site is made for. In a smaller window the page is shown smaller. 0 leaves it as it is.</summary>
    public double LeastWidth { get; init; }
    /// <summary>Whether the site can also be used without an account. Nothing of a guest is kept.</summary>
    public bool Guests { get; init; }
    /// <summary>Whether a page belongs to the site itself.</summary>
    public required Func<string?, bool> IsHere { get; init; }
    /// <summary>Whether a page opens in the app, by its address and the page that leads there. All others open in the user's own browser.</summary>
    public required Func<string?, string?, bool> StaysHere { get; init; }
    /// <summary>Whether a page opens in a small window of its own, such as the sign-in of another company.</summary>
    public Func<string?, bool> OwnWindow { get; init; } = _ => false;
    /// <summary>Whether somebody is signed in, by the names of the cookies.</summary>
    public required Func<IReadOnlySet<string>, bool> HasAccount { get; init; }
    /// <summary>Whether a cookie belongs to the account, by its domain. Signing out removes these.</summary>
    public required Func<string, bool> IsAccountCookie { get; init; }
    /// <summary>Remembers whether somebody is signed in. The account itself is only in the browser's own storage.</summary>
    public required (Func<bool> Get, Action<bool> Set) SignedIn { get; init; }

    internal WebToolView? View { get; set; }

    /// <summary>Whether something can be heard. For the card on the main page.</summary>
    public bool IsPlaying => View?.IsPlaying ?? false;

    /// <summary>The browser's processes, which do nearly all of the work.</summary>
    public IReadOnlyList<int> Processes
    {
        get
        {
            try { return View?.Processes ?? []; }
            catch (Exception error) when (error is COMException or InvalidOperationException) { return []; } // It just ended.
        }
    }

    public Tool ToTool(string description, string icon, string keywords) =>
        new()
        {
            Title = Name, Description = description, Icon = icon, Group = ToolGroup.Social, FillsWindow = true, IsWebPage = true, Keywords = keywords, Create = () => new WebToolView(this),
            Status = () => Task.FromResult(IsPlaying ? Texts.T("Playing now") : ""), Work = () => View?.WorkAsync() ?? Task.FromResult<RunningWork?>(null),
        };

    /// <summary>Closes the web page, because the tool is removed.</summary>
    public void Close() => View?.CloseForGood();

    /// <summary>Reads the address of a secure page. Others don't open here.</summary>
    public static Uri? Secure(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps ? page : null;

    public static bool IsOn(string? address, string domain) =>
        Secure(address) is { } page && (page.Host == domain || page.Host.EndsWith("." + domain, StringComparison.Ordinal));

    /// <summary>A link that may be given to the user's browser.</summary>
    public static bool IsWebPage(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var page) && (page.Scheme == Uri.UriSchemeHttps || page.Scheme == Uri.UriSchemeHttp);
}

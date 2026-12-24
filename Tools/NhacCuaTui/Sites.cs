using MetaApp.Web;

namespace MetaApp.Tools.NhacCuaTui;

/// <summary>Decides which pages open here. Everything else belongs in the user's own browser.</summary>
internal static class Sites
{
    public const string Home = "https://www.nhaccuatui.com/";

    /// <summary>Presses the site's own sign-in button when none of its dialogs is open.</summary>
    public const string SignInScript = """
        if (![...document.querySelectorAll('.el-overlay')].some(o => o.offsetWidth > 0))
            [...document.querySelectorAll('.login-btn')].find(b => b.offsetWidth > 0)?.click();
        """;

    public const string SignedOutScript = "[...document.querySelectorAll('.login-btn')].some(b => b.offsetWidth > 0)";

    /// <summary>Visitors have a token as well, but no number.</summary>
    public static bool HasAccount(IReadOnlySet<string> cookies) => cookies.Contains("jwt_token") && cookies.Contains("userId");

    /// <summary>A Google account that was used to sign in stays, because the other tools may use it.</summary>
    public static bool IsAccountCookie(string domain) => domain == "nhaccuatui.com" || domain.EndsWith(".nhaccuatui.com", StringComparison.Ordinal);

    public static bool IsHere(string? address) => WebSite.IsOn(address, "nhaccuatui.com");

    /// <summary>The sign-in of Google and Facebook, but not their other pages, such as the site's own page on Facebook.</summary>
    public static bool IsSignIn(string? address) => WebSite.Secure(address) is { } page
        && (page.Host == "accounts.google.com" || WebSite.IsOn(address, "facebook.com") && (page.AbsolutePath.Contains("/dialog/") || page.AbsolutePath.StartsWith("/login")));

    /// <summary>Also the site's own pages that open in a new tab, so the music goes on.</summary>
    public static bool OwnWindow(string? address) => IsHere(address) || IsSignIn(address);
}

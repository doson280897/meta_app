using System.Text.RegularExpressions;
using MetaApp.Web;

namespace MetaApp.Tools.YouTube;

/// <summary>Decides which pages open here. Everything else belongs in the user's own browser.</summary>
internal static partial class Sites
{
    public const string Home = "https://www.youtube.com/";
    /// <summary>Google's sign-in page, which goes on to YouTube afterwards.</summary>
    public const string SignIn = "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26app%3Ddesktop%26next%3D%252F";

    [GeneratedRegex(@"^(accounts|consent)\.google(\.[a-z]{2,3}){1,2}$")]
    private static partial Regex GoogleAccount();

    public static bool IsYouTube(string? address) => WebSite.IsOn(address, "youtube.com") || WebSite.Secure(address) is { Host: "youtu.be" };

    public static bool IsSignIn(string? address) => WebSite.Secure(address) is { } page && GoogleAccount().IsMatch(page.Host);

    /// <param name="from">The page that leads there. Accounts of a company or school sign in on a page of their own.</param>
    public static bool StaysHere(string? address, string? from) =>
        IsYouTube(address) && WebSite.Secure(address)!.AbsolutePath != "/redirect" || IsSignIn(address) || IsSignIn(from) && WebSite.Secure(address) is not null;
}

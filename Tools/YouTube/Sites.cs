using System.Text.RegularExpressions;

namespace MetaApp.Tools.YouTube;

/// <summary>Decides which pages open here. Everything else belongs in the user's own browser.</summary>
internal static partial class Sites
{
    public const string Home = "https://www.youtube.com/";
    /// <summary>Google's sign-in page, which goes on to YouTube afterwards.</summary>
    public const string SignIn = "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26app%3Ddesktop%26next%3D%252F";

    [GeneratedRegex(@"^(accounts|consent)\.google(\.[a-z]{2,3}){1,2}$")]
    private static partial Regex GoogleAccount();

    public static bool IsYouTube(string? address) => Read(address) is { } page && (page.Host is "youtube.com" or "youtu.be" || page.Host.EndsWith(".youtube.com", StringComparison.Ordinal));

    public static bool IsSignIn(string? address) => Read(address) is { } page && GoogleAccount().IsMatch(page.Host);

    /// <param name="from">The page that leads there. Accounts of a company or school sign in on a page of their own.</param>
    public static bool StaysHere(string? address, string? from) =>
        IsYouTube(address) && Read(address)!.AbsolutePath != "/redirect" || IsSignIn(address) || IsSignIn(from) && Read(address) is not null;

    /// <summary>A link that may be given to the user's browser.</summary>
    public static bool IsWebPage(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var page) && (page.Scheme == Uri.UriSchemeHttps || page.Scheme == Uri.UriSchemeHttp);

    /// <summary>Only secure pages open here.</summary>
    private static Uri? Read(string? address) => Uri.TryCreate(address, UriKind.Absolute, out var page) && page.Scheme == Uri.UriSchemeHttps ? page : null;
}

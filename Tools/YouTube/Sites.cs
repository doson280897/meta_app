using System.Text.RegularExpressions;
using MetaApp.Web;

namespace MetaApp.Tools.YouTube;

/// <summary>Decides which pages open here. Everything else belongs in the user's own browser.</summary>
internal static partial class Sites
{
    public const string Home = "https://www.youtube.com/";
    /// <summary>Google's sign-in page, which goes on to YouTube afterwards.</summary>
    public const string SignIn = "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fwww.youtube.com%2Fsignin%3Faction_handle_signin%3Dtrue%26app%3Ddesktop%26next%3D%252F";

    /// <summary>
    /// YouTube prefers the video format AV1. Many graphics cards can't play it, so the processor would do all the work.
    /// This offers AV1 only when the graphics card can, and YouTube then sends VP9. The answer comes later, so it is kept for the next page.
    /// </summary>
    public const string PageScript = """
        (() => {
            if (!/(^|\.)youtube\.com$/.test(location.hostname) || !window.MediaSource) return;
            const key = 'metaAppAv1';
            let good = false;
            try { good = localStorage.getItem(key) === '1'; } catch { }
            const isAv1 = type => /av01/i.test(type);
            const supported = MediaSource.isTypeSupported.bind(MediaSource);
            MediaSource.isTypeSupported = type => (good || !isAv1(type)) && supported(type);
            const canPlay = HTMLMediaElement.prototype.canPlayType;
            HTMLMediaElement.prototype.canPlayType = function (type) { return good || !isAv1(type) ? canPlay.call(this, type) : ''; };
            const video = { contentType: 'video/mp4; codecs="av01.0.09M.08"', width: 1920, height: 1080, bitrate: 4000000, framerate: 60 };
            navigator.mediaCapabilities?.decodingInfo({ type: 'media-source', video }).then(able => {
                good = able.supported && able.powerEfficient;
                try { localStorage.setItem(key, good ? '1' : '0'); } catch { }
            }).catch(() => { });
        })();
        """;

    [GeneratedRegex(@"^(accounts|consent)\.google(\.[a-z]{2,3}){1,2}$")]
    private static partial Regex GoogleAccount();

    [GeneratedRegex(@"(^|\.)(youtube\.com|google(\.[a-z]{2,3}){1,2})$")]
    private static partial Regex AccountDomain();

    /// <summary>YouTube uses the Google account, so signing out covers both.</summary>
    public static bool IsAccountCookie(string domain) => AccountDomain().IsMatch(domain);

    public static bool IsYouTube(string? address) => WebSite.IsOn(address, "youtube.com") || WebSite.Secure(address) is { Host: "youtu.be" };

    public static bool IsSignIn(string? address) => WebSite.Secure(address) is { } page && GoogleAccount().IsMatch(page.Host);

    /// <param name="from">The page that leads there. Accounts of a company or school sign in on a page of their own.</param>
    public static bool StaysHere(string? address, string? from) =>
        IsYouTube(address) && WebSite.Secure(address)!.AbsolutePath != "/redirect" || IsSignIn(address) || IsSignIn(from) && WebSite.Secure(address) is not null;
}

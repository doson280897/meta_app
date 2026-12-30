using Tooliko.Core;
using Tooliko.Web;

namespace Tooliko.Tools.YouTube;

public sealed class YouTubeModule : ToolModule
{
    /// <summary>Whether its browser has an account. The account itself is only in the browser's own storage.</summary>
    private sealed class SiteSettings
    {
        public bool YouTubeSignedIn { get; set; }
    }

    private static SiteSettings Settings => AppSettings.Current.Of<SiteSettings>("YouTube");

    private static readonly WebSite Site = new()
    {
        Name = "YouTube", Home = Sites.Home, SignInPage = Sites.SignIn, Guests = true,
        PageScript = Sites.PageScript, IsHere = Sites.IsYouTube, StaysHere = Sites.StaysHere,
        HasAccount = cookies => cookies.Contains("LOGIN_INFO") || cookies.Contains("SAPISID"),
        IsAccountCookie = Sites.IsAccountCookie,
        SignedIn = (() => Settings.YouTubeSignedIn, signedIn => Settings.YouTubeSignedIn = signedIn),
    };

    public override IReadOnlyList<Tool> Tools { get; } = [Site.ToTool("Watch videos with your account", "\uE714", "video music film watch xem phim nhạc nhac")];

    public override IEnumerable<int> Processes => Site.Processes;

    public override void Stop() => Site.Close();

    public override IReadOnlyDictionary<string, string> Vietnamese => YouTube.Vietnamese.Texts;
}

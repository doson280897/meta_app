using MetaApp.Core;
using MetaApp.Web;

namespace MetaApp.Tools.YouTube;

public sealed class YouTubeModule : ToolModule
{
    private static readonly WebSite Site = new()
    {
        Name = "YouTube", Home = Sites.Home, SignInPage = Sites.SignIn, Guests = true,
        PageScript = Sites.PageScript, IsHere = Sites.IsYouTube, StaysHere = Sites.StaysHere,
        HasAccount = cookies => cookies.Contains("LOGIN_INFO") || cookies.Contains("SAPISID"),
        IsAccountCookie = Sites.IsAccountCookie,
        SignedIn = (() => AppSettings.Current.YouTubeSignedIn, signedIn => AppSettings.Current.YouTubeSignedIn = signedIn),
    };

    public override IReadOnlyList<Tool> Tools { get; } = [Site.ToTool("Watch videos with your account or as a guest", "\uE714", "video music film watch xem phim nhạc nhac")];

    public override IEnumerable<int> Processes => Site.Processes;

    public override IReadOnlyDictionary<string, string> Vietnamese => YouTube.Vietnamese.Texts;
}

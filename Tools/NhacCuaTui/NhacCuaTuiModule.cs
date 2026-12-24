using MetaApp.Core;
using MetaApp.Web;

namespace MetaApp.Tools.NhacCuaTui;

public sealed class NhacCuaTuiModule : ToolModule
{
    private static readonly WebSite Site = new()
    {
        Name = "NhacCuaTui", Folder = "nhaccuatui", Home = Sites.Home, SignInPage = Sites.Home, SignInScript = Sites.SignInScript, SignedOutScript = Sites.SignedOutScript, LeastWidth = 1200,
        IsHere = Sites.IsHere, StaysHere = (address, _) => Sites.IsHere(address), OwnWindow = Sites.OwnWindow,
        HasAccount = cookies => cookies.Contains("jwt_token") && cookies.Contains("user"),
        SignedIn = (() => AppSettings.Current.NhacCuaTuiSignedIn, signedIn => AppSettings.Current.NhacCuaTuiSignedIn = signedIn),
    };

    public override IReadOnlyList<Tool> Tools { get; } = [Site.ToTool("Listen to music with your account", "\uE8D6", "music song listen nct nhac cua tui nhạc của tui nghe nhạc bài hát")];

    public override IEnumerable<int> Processes => Site.Processes;

    public override IReadOnlyDictionary<string, string> Vietnamese => NhacCuaTui.Vietnamese.Texts;
}

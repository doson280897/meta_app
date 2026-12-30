using Tooliko.Core;
using Tooliko.Web;

namespace Tooliko.Tools.NhacCuaTui;

public sealed class NhacCuaTuiModule : ToolModule
{
    /// <summary>Whether its browser has an account. The account itself is only in the browser's own storage.</summary>
    private sealed class SiteSettings
    {
        public bool NhacCuaTuiSignedIn { get; set; }
    }

    private static SiteSettings Settings => AppSettings.Current.Of<SiteSettings>("NhacCuaTui");

    private static readonly WebSite Site = new()
    {
        Name = "NhacCuaTui", Home = Sites.Home, SignInPage = Sites.Home, SignInScript = Sites.SignInScript, SignedOutScript = Sites.SignedOutScript, LeastWidth = 1200,
        IsHere = Sites.IsHere, StaysHere = (address, _) => Sites.IsHere(address), OwnWindow = Sites.OwnWindow,
        HasAccount = Sites.HasAccount, IsAccountCookie = Sites.IsAccountCookie,
        SignedIn = (() => Settings.NhacCuaTuiSignedIn, signedIn => Settings.NhacCuaTuiSignedIn = signedIn),
    };

    public override IReadOnlyList<Tool> Tools { get; } = [Site.ToTool("Listen to music with your account", "\uE8D6", "music song listen nct nhac cua tui nhạc của tui nghe nhạc bài hát")];

    public override IEnumerable<int> Processes => Site.Processes;

    public override void Stop() => Site.Close();

    public override IReadOnlyDictionary<string, string> Vietnamese => NhacCuaTui.Vietnamese.Texts;
}

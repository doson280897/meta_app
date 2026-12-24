using System.IO;
using MetaApp.Core;
using Microsoft.Web.WebView2.Core;

namespace MetaApp.Web;

/// <summary>The browser that all web tools share, so an account such as Google's is signed in once for all of them. Use from the UI thread.</summary>
public static class WebStorage
{
    private const string Name = "web";
    private static Task<CoreWebView2Environment>? shared;

    internal static Task<CoreWebView2Environment> OpenAsync()
    {
        if (shared is { IsFaulted: false }) return shared;
        TakeOver(AppInfo.DataFolder);
        return shared = CoreWebView2Environment.CreateAsync(null, Path.Combine(AppInfo.DataFolder, Name), new CoreWebView2EnvironmentOptions { Language = Texts.IsVietnamese ? "vi" : "en" });
    }

    /// <summary>The browser ended, so the next tool starts a new one.</summary>
    internal static void Forget() => shared = null;

    /// <summary>Until version 0.2.5 each tool had its own folder. The one with more cookies has the account, and becomes the shared one.</summary>
    public static void TakeOver(string data)
    {
        if (Directory.Exists(Path.Combine(data, Name))) return;
        var old = new[] { "youtube", "nhaccuatui" }.Select(n => new DirectoryInfo(Path.Combine(data, n))).Where(d => d.Exists)
            .OrderByDescending(d => new FileInfo(Path.Combine(d.FullName, "EBWebView", "WV2Profile_account", "Network", "Cookies")) is { Exists: true } cookies ? cookies.Length : 0).ToList();
        try
        {
            if (old.Count > 0) old[0].MoveTo(Path.Combine(data, Name));
            foreach (var other in old.Skip(1)) other.Delete(recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ErrorLog.Write(e, "The earlier sign-in wasn't taken over"); }
    }
}

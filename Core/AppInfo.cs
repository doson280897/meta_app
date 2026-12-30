using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace Tooliko.Core;

public static class AppInfo
{
    public const string Author = "dos4hc";
    public const string ContactEmail = "doson280897@gmail.com";
    public const string Repository = "doson280897/tooliko";
    public const string SourcePage = "https://github.com/" + Repository;

    public static string Version { get; } =
        // The exe has the version of the app. The DLLs have none, so they stay the same as long as nothing in them changes.
        Assembly.GetEntryAssembly()?
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    /// <summary>The "data" folder beside the exe, or the user profile when that is read-only.</summary>
    public static string DataFolder { get; } = FindDataFolder();

    /// <summary>Opens a folder or link with its default Windows app.</summary>
    public static void Open(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose();

    private static string FindDataFolder()
    {
        var root = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        var beside = Path.Combine(root, "data");
        try
        {
            Directory.CreateDirectory(beside);
            var probe = Path.Combine(beside, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return beside;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var profiles = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            // Until 0.2.18, the app was called MetaApp. Its data stays where it is.
            var profile = Path.Combine(profiles, "MetaApp");
            if (!Directory.Exists(profile)) profile = Path.Combine(profiles, "Tooliko");
            Directory.CreateDirectory(profile);
            return profile;
        }
    }
}

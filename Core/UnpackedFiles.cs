using System.IO;

namespace MetaApp.Core;

/// <summary>
/// .NET unpacks some DLLs of a single exe into the Temp folder, into a new folder for each version, and never removes the old ones.
/// </summary>
internal static class UnpackedFiles
{
    /// <summary>One of the DLLs that are always there, to be sure what a folder is.</summary>
    private const string Known = "wpfgfx_cor3.dll";

    /// <summary>The folder of this version, or null when it isn't one file.</summary>
    private static string? Own => (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") as string ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Select(Path.TrimEndingDirectorySeparator).FirstOrDefault(f => File.Exists(Path.Combine(f, Known)) && Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(f))) == ".net");

    public static void RemoveOld()
    {
        if (Own is { } own) RemoveOld(own, DateTime.UtcNow.AddHours(-1));
    }

    /// <param name="before">Newer folders stay, as another version may be starting just now.</param>
    /// <returns>How many were removed.</returns>
    internal static int RemoveOld(string own, DateTime before)
    {
        var count = 0;
        try
        {
            foreach (var folder in Directory.GetDirectories(Path.GetDirectoryName(own)!))
            {
                if (folder.Equals(own, StringComparison.OrdinalIgnoreCase) || Directory.GetLastWriteTimeUtc(folder) > before || !File.Exists(Path.Combine(folder, Known))) continue;
                try
                {
                    var known = Path.Combine(folder, Known);
                    // Windows doesn't open a DLL for writing while a program uses it. So a version that is still open keeps all of its files.
                    using (File.Open(known, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                    // This one goes last, as it tells next time what the folder is.
                    foreach (var file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(f => f != known)) File.Delete(file);
                    Directory.Delete(folder, recursive: true);
                    count++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return count;
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text;
using Tooliko.Core;

namespace Tooliko.Tools.Pictures;

/// <summary>
/// The engines are programs in the data folder, where other programs can write. So their files are compared with the ones that were downloaded
/// each time before they start. A file that was changed or added stops them.
/// </summary>
internal static class ProgramCheck
{
    /// <summary>What <see cref="PrintOfAsync"/> gives for the ZIP files in <see cref="Studio"/>. Change both together.</summary>
    private static readonly Dictionary<string, string> Known = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sd-server.exe"] = "b276e4d535e5bbd0f306127b57b3a2f1e21d438a5f2df7ce7ec3784105f4dd00",
        ["llama-server.exe"] = "990cfe3294d4c76faa968f729e3581ca47e55da976d676fbb3edb6331295a206",
    };

    /// <exception cref="EngineException">Something is different. The folder gets another name, so the tool offers the download again.</exception>
    public static async Task VerifyAsync(string program, CancellationToken stop)
    {
        var folder = Path.GetDirectoryName(program)!;
        try
        {
            if (Known.TryGetValue(Path.GetFileName(program), out var print) && await PrintOfAsync(folder, stop) == print) return;
            ErrorLog.Write(null, $"files in {folder} were changed, so {Path.GetFileName(program)} wasn't started");
            var aside = folder + ".changed";
            for (var i = 2; Directory.Exists(aside); i++) aside = $"{folder}.changed {i}";
            Directory.Move(folder, aside);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ErrorLog.Write(e, "checking the picture engine"); }
        throw new EngineException(Texts.T("The files of the picture engine were changed, so it wasn't started. Download it again."));
    }

    /// <summary>One checksum for the names and contents of all files in a folder.</summary>
    internal static async Task<string> PrintOfAsync(string folder, CancellationToken stop)
    {
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories);
        var names = files.Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/').ToLowerInvariant()).ToArray();
        Array.Sort(names, files, StringComparer.Ordinal);
        var lines = new string[files.Length];
        await Parallel.ForAsync(0, files.Length, stop, async (i, token) =>
        {
            await using var file = new FileStream(files[i], FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 17, FileOptions.SequentialScan);
            lines[i] = $"{names[i]}:{Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token))}\n";
        });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(lines))));
    }
}

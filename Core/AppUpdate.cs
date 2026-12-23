using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using static MetaApp.Core.Texts;

namespace MetaApp.Core;

public sealed record NewVersion(Version Version, string Page, Uri File, long Size, string Sha256);

/// <summary>Finds newer versions on GitHub and replaces the running exe. Only when the user asks for it.</summary>
public static class AppUpdate
{
    private const string Repository = "doson280897/meta_app", FileName = "MetaApp.exe";
#if UPDATE_TEST
    private static readonly string Address = Environment.GetEnvironmentVariable("METAAPP_UPDATE_TEST")!;
#else
    private const string Address = $"https://api.github.com/repos/{Repository}/releases/latest";
#endif

    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };

    static AppUpdate()
    {
        Client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("MetaApp", AppInfo.Version));
        Client.DefaultRequestHeaders.Accept.Add(new("application/vnd.github+json"));
    }

    private static string Exe => Environment.ProcessPath!;
    private static string Old => Path.ChangeExtension(Exe, ".old.exe");
    private static string Part => Path.ChangeExtension(Exe, ".new.exe");

    /// <summary>A version started from the development folder isn't one file, so it can't be replaced.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("SingleFile", "IL3000", Justification = "Empty is what tells a single file.")]
    public static bool IsPossible => typeof(AppUpdate).Assembly.Location.Length == 0;

    /// <returns>Null when this is the newest version.</returns>
    /// <exception cref="InvalidDataException">The answer can't be used.</exception>
    public static async Task<NewVersion?> FindAsync()
    {
        using var answer = await Client.GetAsync(Address);
        if (answer.StatusCode == HttpStatusCode.NotFound) return null; // Nothing was published yet.
        if (answer.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests) throw new InvalidDataException(T("GitHub allows only some checks per hour. Try again later."));
        answer.EnsureSuccessStatusCode();
        try
        {
            using var json = JsonDocument.Parse(await answer.Content.ReadAsStringAsync());
            var release = json.RootElement;
            if (!System.Version.TryParse(release.GetProperty("tag_name").GetString()!.TrimStart('v'), out var version)
                || !System.Version.TryParse(AppInfo.Version, out var own)) throw new InvalidDataException(T("The version number can't be read."));
            if (version <= own) return null;
            var file = release.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == FileName);
            if (file.ValueKind != JsonValueKind.Object) throw new InvalidDataException(T("The new version has no file to download yet."));
            var digest = file.TryGetProperty("digest", out var value) ? value.GetString() ?? "" : "";
            if (!digest.StartsWith("sha256:")) throw new InvalidDataException(T("The new version has no checksum, so it can't be checked."));
            return new(version, release.GetProperty("html_url").GetString()!, new(file.GetProperty("browser_download_url").GetString()!), file.GetProperty("size").GetInt64(), digest[7..]);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or UriFormatException)
        {
            throw new InvalidDataException(T("The answer from GitHub can't be read."));
        }
    }

    /// <summary>Downloads the new version beside this one and checks that it arrived whole.</summary>
    public static async Task DownloadAsync(NewVersion version, IProgress<double> progress, CancellationToken stop)
    {
        try
        {
            using var answer = await Client.GetAsync(version.File, HttpCompletionOption.ResponseHeadersRead, stop);
            answer.EnsureSuccessStatusCode();
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await answer.Content.ReadAsStreamAsync(stop))
            await using (var target = File.Create(Part))
            {
                var buffer = new byte[1 << 17];
                long done = 0, shown = 0;
                while (true)
                {
                    // A line that is cut off would otherwise wait forever.
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    wait.CancelAfter(TimeSpan.FromSeconds(30));
                    int read;
                    try { read = await source.ReadAsync(buffer, wait.Token); }
                    catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException(T("The connection stopped.")); }
                    if (read == 0) break;
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), stop);
                    if ((done += read) > version.Size) break;
                    if (Environment.TickCount64 - shown < 60) continue;
                    shown = Environment.TickCount64;
                    progress.Report((double)done / version.Size);
                }
                if (done != version.Size) throw new InvalidDataException(T("The download isn't complete."));
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(version.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(T("The downloaded file is damaged."));
        }
        catch
        {
            Delete(Part);
            throw;
        }
    }

    /// <summary>Puts the new version in place of this one and starts it. The caller closes the app afterwards.</summary>
    public static void Install()
    {
        // Windows lets a running exe be renamed, but not replaced.
        File.Move(Exe, Old, overwrite: true);
        try
        {
            File.Move(Part, Exe);
            Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false })?.Dispose();
        }
        catch
        {
            File.Move(Old, Exe, overwrite: true);
            throw;
        }
    }

    /// <summary>Removes the version before, once it has closed.</summary>
    public static async Task CleanUpAsync()
    {
        if (!IsPossible) return;
        Delete(Part);
        for (var i = 0; i < 20 && File.Exists(Old) && !Delete(Old); i++) await Task.Delay(1000);
    }

    private static bool Delete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}

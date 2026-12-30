using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using static Tooliko.Core.Texts;

namespace Tooliko.Core;

/// <param name="Pieces">The list for downloading only what changed. Null when the version has none.</param>
/// <param name="Notes">What's new, as written on GitHub.</param>
public sealed record NewVersion(Version Version, string Page, Uri File, long Size, string Sha256, Uri? Pieces, string Notes, DateTime? Published)
{
    /// <summary>False when this is the version in use.</summary>
    public bool IsNewer => System.Version.TryParse(AppInfo.Version, out var own) && Version > own;
}

/// <summary>Finds newer versions on GitHub and replaces the running exe. Installs only when the user asks for it.</summary>
public static class AppUpdate
{
    private const string FileName = "Tooliko.exe", ListName = "Tooliko.pieces", SignatureName = "Tooliko.sig";
#if UPDATE_TEST
    private static readonly string Address = Environment.GetEnvironmentVariable("TOOLIKO_UPDATE_TEST")!;
#else
    private const string Address = $"https://api.github.com/repos/{AppInfo.Repository}/releases/latest";
#endif

    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(30) };

    static AppUpdate()
    {
        Client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Tooliko", AppInfo.Version));
        Client.DefaultRequestHeaders.Accept.Add(new("application/vnd.github+json"));
    }

    private static string Exe => Environment.ProcessPath!;
    private static string Old => Path.ChangeExtension(Exe, ".old.exe");
    private static string Part => Path.ChangeExtension(Exe, ".new.exe");

    /// <summary>A version started from the development folder isn't one file, so it can't be replaced.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("SingleFile", "IL3000", Justification = "Empty is what tells a single file.")]
    public static bool IsPossible => typeof(AppUpdate).Assembly.Location.Length == 0;

    /// <returns>The newest version, which can be the one in use. Null when nothing newer than a development version was published.</returns>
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
            if (version < own) return null;
            var file = release.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == FileName);
            if (file.ValueKind != JsonValueKind.Object) throw new InvalidDataException(T("The new version has no file to download yet."));
            var digest = file.TryGetProperty("digest", out var value) ? value.GetString() ?? "" : "";
            if (!digest.StartsWith("sha256:")) throw new InvalidDataException(T("The new version has no checksum, so it can't be checked."));
            var size = file.GetProperty("size").GetInt64();
            if (version > own) await CheckSignatureAsync(release, version, size, digest[7..]);
            var list = release.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == ListName);
            return new(version, release.GetProperty("html_url").GetString()!, new(file.GetProperty("browser_download_url").GetString()!), size, digest[7..],
                list.ValueKind == JsonValueKind.Object ? new(list.GetProperty("browser_download_url").GetString()!) : null,
                release.TryGetProperty("body", out var body) ? body.GetString() ?? "" : "",
                release.TryGetProperty("published_at", out var time) && time.TryGetDateTime(out var published) ? published.ToLocalTime() : null);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or UriFormatException)
        {
            throw new InvalidDataException(T("The answer from GitHub can't be read."));
        }
    }

    /// <exception cref="InvalidDataException">The version isn't signed by the developer, so it isn't offered at all.</exception>
    private static async Task CheckSignatureAsync(JsonElement release, Version version, long size, string sha256)
    {
        var file = release.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == SignatureName);
        // The signature is added by hand, some minutes after the version.
        if (file.ValueKind != JsonValueKind.Object) throw new InvalidDataException(F($"Version {version} is on GitHub, but it isn't signed yet. Try again later."));
        var signature = file.GetProperty("size").GetInt64() < 1000 ? await Client.GetStringAsync(new Uri(file.GetProperty("browser_download_url").GetString()!)) : "";
        if (!UpdateSignature.IsValid(version, size, sha256, signature)) throw new InvalidDataException(F($"Version {version} isn't installed, because its signature is wrong. It may not come from {AppInfo.Author}."));
    }

    /// <summary>Finds out which parts of the new version this exe doesn't have.</summary>
    /// <returns>Null when the whole file has to be downloaded.</returns>
    public static async Task<Pieces.Difference?> CompareAsync(NewVersion version, CancellationToken stop)
    {
        if (version.Pieces is null || !IsPossible) return null;
        try
        {
            var list = Pieces.ReadList(await Client.GetByteArrayAsync(version.Pieces, stop), version.Size);
            var difference = await Task.Run(() =>
            {
                using var own = File.OpenRead(Exe);
                return Pieces.Compare(Pieces.Split(own), list);
            }, stop);
            // Many separate parts take longer than one large file.
            return difference.Download < version.Size / 2 ? difference : null;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or UnauthorizedAccessException || e is TaskCanceledException && !stop.IsCancellationRequested) { return null; }
    }

    /// <summary>Makes the new version beside this one, from this one and the parts that changed. Downloads everything if that doesn't work.</summary>
    /// <param name="progress">Bytes so far and in all.</param>
    public static async Task DownloadAsync(NewVersion version, Pieces.Difference? difference, IProgress<(long Done, long All)> progress, CancellationToken stop)
    {
        if (difference is not null)
        {
            try
            {
                await DownloadPartsAsync(version, difference, progress, stop);
                return;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException || e is OperationCanceledException && !stop.IsCancellationRequested) { ErrorLog.Write(e, "a small update didn't work, so the whole file is downloaded"); }
        }
        await DownloadAllAsync(version, progress, stop);
    }

    private static async Task DownloadPartsAsync(NewVersion version, Pieces.Difference difference, IProgress<(long Done, long All)> progress, CancellationToken stop)
    {
        try
        {
            using (var target = File.OpenHandle(Part, FileMode.Create, FileAccess.ReadWrite, FileShare.None, FileOptions.Asynchronous, version.Size))
            {
                await Task.Run(() =>
                {
                    using var own = File.OpenHandle(Exe);
                    var buffer = new byte[1 << 16];
                    foreach (var (piece, from) in difference.Known)
                    {
                        stop.ThrowIfCancellationRequested();
                        var bytes = buffer.AsSpan(0, piece.Length);
                        for (var done = 0; done < bytes.Length;)
                        {
                            var read = RandomAccess.Read(own, bytes[done..], from + done);
                            if (read == 0) throw new InvalidDataException("This exe has changed.");
                            done += read;
                        }
                        RandomAccess.Write(target, bytes, piece.Start);
                    }
                }, stop);
                long loaded = 0, shown = 0;
                // GitHub sends each request on to its storage. Going there directly saves a detour for every part.
                Uri? place = null;
                async Task LoadAsync(Pieces.Missing part, CancellationToken token)
                {
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                    limit.CancelAfter(TimeSpan.FromMinutes(5));
                    using var request = new HttpRequestMessage(HttpMethod.Get, place ?? version.File) { Headers = { Range = new(part.Start, part.Start + part.Length - 1) } };
                    using var answer = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                    answer.EnsureSuccessStatusCode();
                    if (answer.StatusCode != HttpStatusCode.PartialContent || answer.Content.Headers.ContentRange?.From != part.Start) throw new InvalidDataException("The server doesn't send parts of a file.");
                    place = answer.RequestMessage?.RequestUri;
                    await using var source = await answer.Content.ReadAsStreamAsync(limit.Token);
                    var buffer = new byte[1 << 16];
                    long done = 0;
                    while (done < part.Length)
                    {
                        limit.CancelAfter(TimeSpan.FromSeconds(30));
                        var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, part.Length - done)), limit.Token);
                        if (read == 0) throw new InvalidDataException("A part isn't complete.");
                        await RandomAccess.WriteAsync(target, buffer.AsMemory(0, read), part.Start + done, limit.Token);
                        done += read;
                        var now = Interlocked.Add(ref loaded, read);
                        if (Environment.TickCount64 - Interlocked.Read(ref shown) < 60) continue;
                        Interlocked.Exchange(ref shown, Environment.TickCount64);
                        progress.Report((now, difference.Download));
                    }
                }
                if (difference.Missing.Count > 0) await LoadAsync(difference.Missing[0], stop);
                await Parallel.ForEachAsync(difference.Missing.Skip(1), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop }, async (part, token) => await LoadAsync(part, token));
                progress.Report((difference.Download, difference.Download));
            }
            await using var made = File.OpenRead(Part);
            if (made.Length != version.Size || !Convert.ToHexString(await SHA256.HashDataAsync(made, stop)).Equals(version.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The parts don't make the right file.");
        }
        catch
        {
            Delete(Part);
            throw;
        }
    }

    private static async Task DownloadAllAsync(NewVersion version, IProgress<(long Done, long All)> progress, CancellationToken stop)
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
                    progress.Report((done, version.Size));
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
            OneApp.Release();
            Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false })?.Dispose();
        }
        catch
        {
            OneApp.TakeAgain();
            File.Move(Old, Exe, overwrite: true);
            throw;
        }
    }

    /// <summary>Starts the app again, so it uses the new versions of its tools. The caller closes this one afterwards.</summary>
    public static void Restart()
    {
        OneApp.Release();
        try { Process.Start(new ProcessStartInfo(Exe) { UseShellExecute = false })?.Dispose(); }
        catch
        {
            OneApp.TakeAgain();
            throw;
        }
    }

    /// <summary>Removes the version before, once it has closed.</summary>
    public static async Task CleanUpAsync()
    {
        if (!IsPossible) return;
        Delete(Part);
        for (var i = 0; i < 20 && File.Exists(Old) && !Delete(Old); i++) await Task.Delay(1000);
        // By then the app has long started.
        await Task.Delay(TimeSpan.FromSeconds(10));
        await Task.Run(UnpackedFiles.RemoveOld);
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

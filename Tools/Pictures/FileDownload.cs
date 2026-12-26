using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using MetaApp.Core;

namespace MetaApp.Tools.Pictures;

/// <summary>Downloads large files. A stopped download goes on where it was, also after the app was closed.</summary>
internal static class FileDownload
{
    private const int Tries = 6;

    public static string PartOf(string path) => path + ".part";

    /// <summary>How much of a file is already here.</summary>
    public static long Have(WebFile file, string path) =>
        File.Exists(path) ? file.Size : new FileInfo(PartOf(path)) is { Exists: true } part ? Math.Min(part.Length, file.Size) : 0;

    /// <param name="got">Told how many bytes arrived. Called from another thread.</param>
    /// <exception cref="InvalidDataException">The file isn't what was published.</exception>
    public static async Task RunAsync(HttpClient web, WebFile file, string path, Action<long> got, CancellationToken stop)
    {
        if (File.Exists(path)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = PartOf(path);
        for (var failed = 0; ;)
        {
            var before = Have(file, path);
            if (before >= file.Size) break;
            try
            {
                await ReceiveAsync(web, file, part, got, stop);
                break;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !stop.IsCancellationRequested)
            {
                if (e is IOException && IsDiskFull(e)) throw;
                // A connection that brought something may be tried again as often as needed.
                failed = Have(file, path) > before ? 0 : failed + 1;
                if (failed >= Tries) throw;
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(20, 1 << failed)), stop);
            }
        }
        string sha;
        await using (var stream = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.Asynchronous | FileOptions.SequentialScan))
            sha = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, stop));
        if (!sha.Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(part);
            throw new InvalidDataException(Texts.F($"{Path.GetFileName(path)} arrived damaged. Please download it again."));
        }
        File.Move(part, path, overwrite: true);
    }

    private static async Task ReceiveAsync(HttpClient web, WebFile file, string part, Action<long> got, CancellationToken stop)
    {
        var have = new FileInfo(part) is { Exists: true } old ? old.Length : 0;
        using var request = new HttpRequestMessage(HttpMethod.Get, file.Address);
        if (have > 0) request.Headers.Range = new RangeHeaderValue(have, null);
        using var answer = await web.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        answer.EnsureSuccessStatusCode();
        if (have > 0 && answer.StatusCode != HttpStatusCode.PartialContent)
        {
            got(-have); // The server starts from the beginning.
            have = 0;
        }
        await using var source = await answer.Content.ReadAsStreamAsync(stop);
        await using var target = new FileStream(part, have > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 20, FileOptions.Asynchronous);
        var buffer = new byte[1 << 20];
        // A connection that says nothing for this long is dead.
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(stop);
        while (true)
        {
            silence.CancelAfter(TimeSpan.FromSeconds(30));
            var count = await source.ReadAsync(buffer, silence.Token);
            if (count == 0) break;
            if (have + count > file.Size) throw new InvalidDataException(Texts.F($"{file.Name} is larger than expected."));
            await target.WriteAsync(buffer.AsMemory(0, count), stop);
            have += count;
            got(count);
        }
        if (have < file.Size) throw new IOException("The connection ended early.");
    }

    private static bool IsDiskFull(Exception e) => (e.HResult & 0xFFFF) is 0x70 or 0x27;
}

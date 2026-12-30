using System.Net.Http.Headers;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.Albums;

/// <summary>A problem to show to the user as it is.</summary>
/// <param name="temporary">Trying again later may work.</param>
public class GalleryException(string message, bool temporary = false) : Exception(message)
{
    public bool Temporary => temporary;
    /// <summary>How long the site asks to wait.</summary>
    public TimeSpan? Wait { get; init; }
}

/// <summary>The site has no working https, for example because its certificate expired.</summary>
internal sealed class NoSecureConnectionException()
    : GalleryException(T("This site's secure connection doesn't work. Its address may start with http:// instead of https://."));

internal sealed class ConnectionLostException(string message) : GalleryException(message, temporary: true);

/// <summary>An image address led to a web page.</summary>
internal sealed class PageInsteadOfImageException() : GalleryException(T("The site sent a page instead of an image."));

/// <summary>Reads pages and images from the web. Previews are kept on disk.</summary>
public static partial class WebGallery
{
    private const int MaxPageBytes = 20 << 20, MaxImageBytes = 150 << 20, MaxPixels = 8000;
    private static readonly HttpClient Client = CreateClient();
    private static readonly SemaphoreSlim Slots = new(6);
    private static readonly RecentItems<BitmapSource> Thumbnails = new(300);
    private static readonly RecentItems<BitmapSource> SharpPreviews = new(80);
    private static readonly RecentItems<BitmapSource> FullImages = new(4);

    private static HttpClient CreateClient()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var client = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            MaxConnectionsPerServer = 24, // Downloads and viewing each have their own, lower limit.
            ConnectTimeout = TimeSpan.FromSeconds(15),
        }) { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Mozilla/5.0 (Windows NT 10.0; Win64; x64) Tooliko/{Core.AppInfo.Version}");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en,*;q=0.5");
        return client;
    }

    public static async Task<GalleryPage> OpenAsync(Uri address, bool insideAlbum, CancellationToken token)
    {
        if (GalleryReader.IsVideoFile(address))
        {
            var video = new WebVideo(Uri.UnescapeDataString(address.Segments[^1]), [address], null);
            return new GalleryPage(address, video.Title) { Videos = [video] };
        }
        var (bytes, type, charset, final) = await FetchAsync(address, null, MaxPageBytes, token);
        if (type.StartsWith("image/") || (address.IsFile && GalleryReader.IsImageFile(address)))
        {
            var image = new WebImage(Uri.UnescapeDataString(final.Segments[^1]), [final], final);
            return new GalleryPage(final, image.Title) { Images = [image], Main = image };
        }
        return await Task.Run(() => GalleryReader.Read(DecodeText(bytes, charset), final, insideAlbum), token);
    }

    public static async Task<BitmapSource> ThumbnailAsync(Uri image, Uri page, CancellationToken token)
    {
        if (Thumbnails.Get(image) is { } ready) return ready;
        var file = Path.Combine(AlbumLibrary.Previews, AlbumLibrary.Hash(image.AbsoluteUri) + ".jpg");
        var saved = await Task.Run(() =>
        {
            try { return File.Exists(file) ? Decode(File.ReadAllBytes(file), 420) : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or GalleryException) { return null; }
        }, token);
        if (saved is not null)
        {
            Thumbnails.Add(image, saved);
            return saved;
        }
        var picture = await LoadAsync(Thumbnails, image, page, 420, token);
        if (!image.IsFile) _ = Task.Run(() => SavePreview(file, picture), CancellationToken.None);
        return picture;
    }

    private const int SharpWidth = 640;
    /// <summary>Few at once, so the site's own thumbnails and the open image come first.</summary>
    private static readonly SemaphoreSlim SharpSlots = new(3, 3);

    /// <summary>Makes a sharp preview from the full image, for sites whose thumbnails are tiny.</summary>
    public static async Task<BitmapSource> SharpPreviewAsync(WebImage image, Uri page, CancellationToken token)
    {
        var key = new Uri(AlbumLibrary.ImageKey(image));
        if (SharpPreviews.Get(key) is { } ready) return ready;
        await SharpSlots.WaitAsync(token);
        try
        {
            var file = Path.Combine(AlbumLibrary.Previews, AlbumLibrary.CopyName(image) + "-sharp.jpg");
            var picture = await Task.Run(() =>
            {
                try { return File.Exists(file) ? Decode(File.ReadAllBytes(file), SharpWidth) : null; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or GalleryException) { return null; }
            }, token);
            if (picture is null)
            {
                picture = await LoadFullAsync(image, page, SharpWidth, token);
                var made = picture;
                // A smaller result can be the thumbnail itself, used because the full image failed. Try again next time.
                if (made.PixelWidth >= SharpWidth / 2) _ = Task.Run(() => SavePreview(file, made), CancellationToken.None);
            }
            SharpPreviews.Add(key, picture);
            return picture;
        }
        finally
        {
            SharpSlots.Release();
        }
    }

    private static void SavePreview(string file, BitmapSource picture)
    {
        try
        {
            Directory.CreateDirectory(AlbumLibrary.Previews);
            var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
            encoder.Frames.Add(BitmapFrame.Create(picture));
            var temp = $"{file}.{Guid.NewGuid():N}.tmp";
            using (var stream = File.Create(temp)) encoder.Save(stream);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException) { } // Only a saved copy.
    }

    private static readonly Dictionary<string, Task<BitmapSource>> Loading = [];

    /// <summary>Loads the full image. Use from the UI thread. Loading early and then opening it shares one request.</summary>
    public static Task<BitmapSource> FullImageAsync(WebImage image, Uri page, CancellationToken token)
    {
        var key = AlbumLibrary.ImageKey(image);
        if (FullImages.Get(new Uri(key)) is { } ready) return Task.FromResult(ready);
        if (!Loading.TryGetValue(key, out var load)) Loading[key] = load = Load();
        return load.WaitAsync(token);

        async Task<BitmapSource> Load()
        {
            await Task.Yield(); // Let the caller store the task first.
            try
            {
                var bitmap = await LoadFullAsync(image, page, MaxPixels, CancellationToken.None);
                FullImages.Add(new Uri(key), bitmap);
                return bitmap;
            }
            finally
            {
                Loading.Remove(key);
            }
        }
    }

    private static string ViewedFile(WebImage image) =>
        Path.Combine(AlbumLibrary.Viewed, AlbumLibrary.CopyName(image) + ".img");

    private static byte[]? ReadViewed(WebImage image)
    {
        var file = ViewedFile(image);
        try
        {
            if (!File.Exists(file)) return null;
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow); // The oldest are deleted first.
            return File.ReadAllBytes(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static void KeepViewed(WebImage image, byte[] bytes)
    {
        try
        {
            Directory.CreateDirectory(AlbumLibrary.Viewed);
            var file = ViewedFile(image);
            var temp = $"{file}.{Guid.NewGuid():N}.tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Only a saved copy.
    }

    private static async Task<BitmapSource> LoadFullAsync(WebImage image, Uri page, int maxWidth, CancellationToken token)
    {
        if (AlbumLibrary.LocalFile(image) is { } file)
        {
            try { return await Task.Run(() => Decode(File.ReadAllBytes(file), maxWidth), token); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or GalleryException) { } // Use the site.
        }
        try
        {
            var viewed = await Task.Run(() => ReadViewed(image) is { } bytes ? Decode(bytes, maxWidth) : null, token);
            if (viewed is not null) return viewed;
        }
        catch (GalleryException) { } // The saved copy is damaged. Use the site.
        return await FirstWorking(image, page, withThumbnail: true, token, async (source, from) =>
        {
            await Slots.WaitAsync(token);
            try
            {
                var (bytes, type, _, _) = await FetchAsync(source, from, MaxImageBytes, token);
                if (type.StartsWith("text/")) throw new PageInsteadOfImageException();
                var bitmap = await Task.Run(() => Decode(bytes, maxWidth), token);
                // Don't keep a small version that was only used because the full one failed.
                // For an image with its own page, only the certain original or what that page shows is the full one.
                if (!source.IsFile && (image.ViewPage is null ? source != image.Thumbnail || image.Sources[0] == image.Thumbnail : !image.Sources.Contains(source) || source == GalleryReader.Original(image)))
                    _ = Task.Run(() => KeepViewed(image, bytes), CancellationToken.None);
                return bitmap;
            }
            finally
            {
                Slots.Release();
            }
        });
    }

    /// <summary>Gets the image file exactly as the site stores it.</summary>
    /// <returns>Small is true when only the small version could be loaded.</returns>
    public static async Task<(byte[] Bytes, string Extension, bool Small)> OriginalAsync(WebImage image, Uri page, CancellationToken token)
    {
        if (await Task.Run(() => ReadViewed(image), token) is { } viewed && ImageExtension(viewed) is { } known) return (viewed, known, false);
        return await FirstWorking(image, page, withThumbnail: false, token, async (source, from) =>
        {
            var (bytes, type, _, _) = await FetchAsync(source, from, MaxImageBytes, token);
            if (type.StartsWith("text/")) throw new PageInsteadOfImageException();
            return (bytes, ImageExtension(bytes) ?? throw new GalleryException(T("This file isn't an image.")),
                source == image.Thumbnail && (image.ViewPage is not null || image.Sources[0] != image.Thumbnail));
        });
    }

    /// <summary>Whether this is an image whose end is there too.</summary>
    public static bool IsWholeImage(ReadOnlySpan<byte> bytes) => ImageExtension(bytes) is { } type && type switch
    {
        ".jpg" => JpegData(bytes) is > 0 and var start && bytes[start..].LastIndexOf((ReadOnlySpan<byte>)[0xFF, 0xD9]) >= 0,
        ".png" => bytes.LastIndexOf("IEND"u8) > 0,
        ".gif" => bytes[^Math.Min(16, bytes.Length)..].Contains((byte)0x3B),
        ".webp" => 8L + System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]) <= bytes.Length + 1,
        _ => true,
    };

    /// <summary>Finds where the picture itself starts, after notes that can hold a complete small picture.</summary>
    private static int JpegData(ReadOnlySpan<byte> bytes)
    {
        for (var at = 2; at + 4 <= bytes.Length;)
        {
            if (bytes[at] != 0xFF) return -1;
            if (bytes[at + 1] == 0xFF) { at++; continue; } // Padding
            if (bytes[at + 1] == 0xDA) return at + 2;
            at += 2 + (bytes[at + 2] << 8 | bytes[at + 3]);
        }
        return -1;
    }

    /// <summary>Recognizes an image by its first bytes, because names and types from sites are often wrong.</summary>
    private static string? ImageExtension(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 16) return null;
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return ".jpg";
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47])) return ".png";
        if (bytes.StartsWith("GIF8"u8)) return ".gif";
        if (bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) return ".webp";
        if (bytes[4..].StartsWith("ftypavi"u8)) return ".avif";
        if (bytes[4..].StartsWith("ftyphei"u8) || bytes[4..].StartsWith("ftypmif1"u8)) return ".heic";
        if (bytes.StartsWith("II*\0"u8) || bytes.StartsWith("MM\0*"u8)) return ".tif";
        if (bytes.StartsWith("BM"u8)) return ".bmp";
        return null;
    }

    /// <summary>Whether the site sent the reader to its home page or back to the album, because the asked page is gone. The picture there is another one.</summary>
    private static bool IsElsewhere(Uri opened, Uri asked, Uri album)
    {
        static string Place(Uri address) => address.PathAndQuery.TrimEnd('/');
        return Place(opened) != Place(asked) && (Place(opened).Length == 0 || Place(opened) == Place(album));
    }

    /// <summary>Tries each address for the image until one works.</summary>
    /// <param name="withThumbnail">Also accept the small version. Downloads don't, so they never save it by mistake.</param>
    private static async Task<T> FirstWorking<T>(
        WebImage image, Uri page, bool withThumbnail, CancellationToken token, Func<Uri, Uri, Task<T>> load)
    {
        IEnumerable<Uri> sources = image.Sources;
        if (image.ViewPage is { } viewPage)
        {
            if (GalleryReader.Original(image) is { } original)
            {
                try { return await load(original, page); }
                catch (GalleryException e) when (withThumbnail || !e.Temporary) { } // Look on its page.
            }
            try
            {
                var opened = await OpenAsync(viewPage, false, token);
                if (opened.Main is { } main && !IsElsewhere(opened.Address, viewPage, page)) sources = main.Sources.Concat(sources);
                page = viewPage;
            }
            catch (GalleryException e) when (withThumbnail || !e.Temporary) { } // The thumbnail's own addresses may still work.
        }
        GalleryException? problem = null;
        var remaining = new Queue<Uri>((withThumbnail ? sources.Append(image.Thumbnail) : sources).Distinct());
        var openedPage = false;
        while (remaining.TryDequeue(out var source))
        {
            try { return await load(source, page); }
            catch (PageInsteadOfImageException) when (!openedPage)
            {
                // Some sites name a page like the image it shows. Look for the image there, once.
                openedPage = true;
                try
                {
                    var opened = await OpenAsync(source, false, token);
                    if (opened.Main is { } main && !IsElsewhere(opened.Address, source, page))
                        remaining = new Queue<Uri>(main.Sources.Concat(remaining).Where(s => s != source).Distinct());
                }
                catch (GalleryException e) when (withThumbnail || !e.Temporary) { problem ??= e; }
            }
            catch (GalleryException e) when (withThumbnail || !e.Temporary) { problem ??= e; }
        }
        throw problem ?? new GalleryException(Core.Texts.T("This image has no address."));
    }

    private static async Task<BitmapSource> LoadAsync(
        RecentItems<BitmapSource> cache, Uri image, Uri page, int maxWidth, CancellationToken token)
    {
        if (cache.Get(image) is { } ready) return ready;
        await Slots.WaitAsync(token);
        try
        {
            var (bytes, type, _, _) = await FetchAsync(image, page, MaxImageBytes, token);
            if (type.StartsWith("text/")) throw new PageInsteadOfImageException();
            var bitmap = await Task.Run(() => Decode(bytes, maxWidth), token);
            cache.Add(image, bitmap);
            return bitmap;
        }
        finally
        {
            Slots.Release();
        }
    }

    private static readonly TimeSpan Stalled = TimeSpan.FromSeconds(45);

    /// <summary>Saves a video straight to disk, continuing an unfinished file when it is still the same one.</summary>
    /// <param name="resume">What <paramref name="remember"/> was given last time.</param>
    /// <param name="progress">Receives the bytes saved and the full size, or 0 when the site doesn't tell.</param>
    /// <returns>The file extension that matches the contents.</returns>
    public static async Task<string> SaveVideoAsync(WebVideo video, Uri page, string part, string? resume,
        Action<string> remember, Action<long, long> progress, CancellationToken token)
    {
        GalleryException? problem = null;
        foreach (var source in video.Sources)
        {
            for (var failures = 0; ;)
            {
                var before = File.Exists(part) ? new FileInfo(part).Length : 0;
                try
                {
                    await SaveFileAsync(source, page, part, resume, r => remember(resume = r), progress, token);
                    if (VideoExtension(part) is { } extension) return extension;
                    File.Delete(part);
                    throw new GalleryException(T("This file isn't a video."));
                }
                catch (GalleryException e)
                {
                    problem = e;
                    if (!e.Temporary) break; // Try the next size of this video.
                    // Long downloads often lose the connection. Only give up when nothing more arrives.
                    failures = File.Exists(part) && new FileInfo(part).Length > before ? 1 : failures + 1;
                    if (failures > 3) throw;
                    await Task.Delay(1500 * failures, token);
                }
            }
        }
        throw problem ?? new GalleryException(T("This video has no address."));
    }

    private static async Task SaveFileAsync(Uri source, Uri page, string part, string? resume,
        Action<string> remember, Action<long, long> progress, CancellationToken token)
    {
        if (source.IsFile)
        {
            if (!page.IsFile) throw new GalleryException(T("A web page can't open files on this PC."));
            if (!File.Exists(source.LocalPath)) throw new GalleryException(T("This file doesn't exist."));
            await using var from = File.OpenRead(source.LocalPath);
            await using var to = File.Create(part);
            await from.CopyToAsync(to, token);
            return;
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, source);
        if (!page.IsFile) request.Headers.Referrer = page;
        request.Headers.AcceptEncoding.ParseAdd("identity");
        // Continue only with the site's own mark for this exact version of the file.
        var have = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (have > 0 && resume?.Split('\n') is [var address, var mark] && address == source.AbsoluteUri
            && RangeConditionHeaderValue.TryParse(mark, out var condition))
        {
            request.Headers.Range = new RangeHeaderValue(have, null);
            request.Headers.IfRange = condition;
        }
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            stall.CancelAfter(Stalled);
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stall.Token);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                File.Delete(part);
                throw new ConnectionLostException(T("The unfinished file didn't match. Starting again."));
            }
            if (!response.IsSuccessStatusCode) throw new GalleryException(Explain(response.StatusCode),
                temporary: response.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError);
            if (response.Content.Headers.ContentType?.MediaType is { } type && type.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
                throw new GalleryException(T("The site sent a page instead of a video."));
            var continues = response.StatusCode == HttpStatusCode.PartialContent && response.Content.Headers.ContentRange?.From == have;
            if (response.StatusCode == HttpStatusCode.PartialContent && !continues) throw new GalleryException(T("The site sent the wrong part of this video."));
            if (!continues) have = 0;
            var total = response.Content.Headers.ContentLength is { } length ? have + length : 0;
            var version = response.Headers.ETag is { IsWeak: false } tag ? tag.ToString() : response.Content.Headers.LastModified?.ToString("r");
            remember($"{source.AbsoluteUri}\n{version}");
            await using var stream = await response.Content.ReadAsStreamAsync(stall.Token);
            await using var file = new FileStream(part, continues ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read);
            var buffer = new byte[128 << 10];
            while (true)
            {
                stall.CancelAfter(Stalled);
                int read;
                try { read = await stream.ReadAsync(buffer, stall.Token); }
                catch (IOException) { throw new ConnectionLostException(T("The connection to this site was lost.")); }
                if (read == 0) break;
                await file.WriteAsync(buffer.AsMemory(0, read), token); // A full disk stops the whole download.
                progress(have += read, total);
            }
            if (total > 0 && have < total) throw new ConnectionLostException(T("The connection to this site was lost."));
        }
        catch (HttpRequestException e)
        {
            throw e.HttpRequestError == HttpRequestError.SecureConnectionError
                ? new NoSecureConnectionException() : new ConnectionLostException(T("Couldn't connect to this site."));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new GalleryException(T("The site stopped sending this video."), temporary: true);
        }
    }

    private static string? VideoExtension(string path)
    {
        var start = new byte[64];
        using (var file = File.OpenRead(path)) file.ReadAtLeast(start, 64, throwOnEndOfStream: false);
        ReadOnlySpan<byte> b = start;
        if (b[4..].StartsWith("ftypqt"u8)) return ".mov";
        if (b[4..].StartsWith("ftyp3g"u8)) return ".3gp";
        if (b[4..].StartsWith("ftyp"u8)) return ".mp4";
        if (b[4..].StartsWith("moov"u8) || b[4..].StartsWith("mdat"u8) || b[4..].StartsWith("wide"u8)) return ".mov";
        if (b.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3])) return b.IndexOf("webm"u8) >= 0 ? ".webm" : ".mkv";
        if (b.StartsWith("RIFF"u8) && b[8..].StartsWith("AVI "u8)) return ".avi";
        if (b.StartsWith("FLV"u8)) return ".flv";
        if (b.StartsWith("OggS"u8)) return ".ogv";
        if (b.StartsWith((ReadOnlySpan<byte>)[0x30, 0x26, 0xB2, 0x75])) return ".wmv";
        if (b.StartsWith((ReadOnlySpan<byte>)[0, 0, 1, 0xBA]) || b.StartsWith((ReadOnlySpan<byte>)[0, 0, 1, 0xB3])) return ".mpg";
        return null;
    }

    /// <summary>Tries once more when the connection drops, which is common with many images at once.</summary>
    private static async Task<(byte[] Bytes, string Type, string? Charset, Uri Final)> FetchAsync(
        Uri address, Uri? page, int limit, CancellationToken token)
    {
        try
        {
            return await FetchOnceAsync(address, page, limit, token);
        }
        catch (ConnectionLostException)
        {
            await Task.Delay(500, token);
            return await FetchOnceAsync(address, page, limit, token);
        }
    }

    private static async Task<(byte[] Bytes, string Type, string? Charset, Uri Final)> FetchOnceAsync(
        Uri address, Uri? page, int limit, CancellationToken token)
    {
        try
        {
            if (address.IsFile)
            {
                if (page is { IsFile: false }) throw new GalleryException(T("A web page can't open files on this PC."));
                return (await File.ReadAllBytesAsync(address.LocalPath, token), "", null, address);
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            // Browsers send this too. Many image servers require it.
            if (page is { IsFile: false }) request.Headers.Referrer = page;
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode) throw new GalleryException(Explain(response.StatusCode),
                temporary: response.StatusCode is HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError)
                { Wait = response.Headers.RetryAfter?.Delta };
            if (response.Content.Headers.ContentLength > limit) throw new GalleryException(T("This file is too large to open."));
            await using var stream = await response.Content.ReadAsStreamAsync(token);
            // Most sites tell the size first. Then nothing has to be copied again while it grows.
            using var memory = new MemoryStream((int)(response.Content.Headers.ContentLength ?? 0));
            var buffer = new byte[81920];
            for (int read; (read = await stream.ReadAsync(buffer, token)) > 0;)
            {
                memory.Write(buffer, 0, read);
                if (memory.Length > limit) throw new GalleryException(T("This file is too large to open."));
            }
            var type = response.Content.Headers.ContentType;
            var all = memory.Length == memory.Capacity ? memory.GetBuffer() : memory.ToArray();
            // Without a length, a lost connection looks like the end of the file.
            if (response.Content.Headers.ContentLength is null && response.Headers.TransferEncodingChunked != true
                && ImageExtension(all) is not null && !IsWholeImage(all))
                throw new ConnectionLostException(T("The image arrived incomplete."));
            return (all, type?.MediaType?.ToLowerInvariant() ?? "", type?.CharSet?.Trim('"'),
                response.RequestMessage?.RequestUri ?? address);
        }
        catch (HttpRequestException e)
        {
            throw e.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError =>
                    new GalleryException(T("Can't find this site. Check the address and your connection.")),
                HttpRequestError.SecureConnectionError =>
                    new NoSecureConnectionException(),
                _ => new ConnectionLostException(T("Couldn't connect to this site.")),
            };
        }
        catch (HttpIOException)
        {
            throw new ConnectionLostException(T("The connection to this site was lost."));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new GalleryException(T("The site took too long to answer."), temporary: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new GalleryException(F($"Couldn't read it: {e.Message}"));
        }
    }

    private static string Explain(HttpStatusCode code) => code switch
    {
        HttpStatusCode.Unauthorized => T("This page needs a login, which isn't supported."),
        HttpStatusCode.Forbidden => T("The site refused access. It may need a login or allow only web browsers."),
        HttpStatusCode.NotFound or HttpStatusCode.Gone => T("This page doesn't exist."),
        HttpStatusCode.TooManyRequests => T("The site is limiting requests. Wait a little and try again."),
        >= HttpStatusCode.InternalServerError => F($"The site has a problem right now (error {(int)code})."),
        _ => F($"The site answered with error {(int)code}."),
    };

    [GeneratedRegex("""charset\s*=\s*["']?([\w-]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Charset();

    private static string DecodeText(byte[] bytes, string? charset)
    {
        if (charset is null)
        {
            var start = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 2048));
            if (Charset().Match(start) is { Success: true } match) charset = match.Groups[1].Value;
        }
        var encoding = Encoding.UTF8;
        try { if (charset is not null) encoding = Encoding.GetEncoding(charset); }
        catch (ArgumentException) { } // Unknown name: use UTF-8.
        using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static BitmapSource Decode(byte[] bytes, int maxWidth)
    {
        try
        {
            using var stream = new MemoryStream(bytes);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.None).Frames[0];
            var turn = Turn(frame);
            var width = frame.PixelWidth;

            stream.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (width > maxWidth) image.DecodePixelWidth = maxWidth;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            if (turn == 0) return image;
            var turned = new TransformedBitmap(image, new RotateTransform(turn));
            turned.Freeze();
            return turned;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or IOException or ArgumentException
            or OverflowException or System.Runtime.InteropServices.COMException)
        {
            throw new GalleryException(T("Windows can't open this image format, or the file is damaged."));
        }
    }

    /// <summary>Phone photos are often stored sideways with a note on how to turn them.</summary>
    private static int Turn(BitmapFrame frame)
    {
        try
        {
            return (frame.Metadata as BitmapMetadata)?.GetQuery("/app1/ifd/{ushort=274}") switch
            {
                (ushort)3 => 180, (ushort)6 => 90, (ushort)8 => 270, _ => 0,
            };
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or IOException)
        {
            return 0; // This format has no such note.
        }
    }

    /// <summary>Keeps the most recently used items.</summary>
    private sealed class RecentItems<T>(int capacity) where T : class
    {
        private readonly LinkedList<(Uri Key, T Value)> order = new();
        private readonly Dictionary<Uri, LinkedListNode<(Uri Key, T Value)>> nodes = [];

        public T? Get(Uri key)
        {
            lock (nodes)
            {
                if (!nodes.TryGetValue(key, out var node)) return null;
                order.Remove(node);
                order.AddFirst(node);
                return node.Value.Value;
            }
        }

        public void Add(Uri key, T value)
        {
            lock (nodes)
            {
                if (nodes.ContainsKey(key)) return;
                nodes[key] = order.AddFirst((key, value));
                if (nodes.Count <= capacity) return;
                nodes.Remove(order.Last!.Value.Key);
                order.RemoveLast();
            }
        }
    }
}

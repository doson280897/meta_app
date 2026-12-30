using System.Text.Json.Serialization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.Albums;

/// <summary>A page kept in the local database.</summary>
public sealed class SavedPage
{
    /// <summary>The address that was opened. The site may have redirected it to <see cref="Address"/>.</summary>
    public required Uri Requested { get; init; }
    public required Uri Address { get; set; }
    public required string Title { get; set; }
    /// <summary>The title as it is shown.</summary>
    [JsonIgnore] public string Name => ShortName.Show(Title, Requested);
    public bool InsideAlbum { get; init; }
    public List<AlbumLink> Albums { get; init; } = [];
    public List<WebImage> Images { get; init; } = [];
    public List<WebVideo> Videos { get; init; } = [];
    /// <summary>Videos that can't be saved as a file.</summary>
    public HashSet<Uri> OtherVideos { get; init; } = [];
    /// <summary>Albums read before videos were supported have 0 and are read again.</summary>
    public int Version { get; set; }
    /// <summary>Pictures that aren't part of the album. Earlier versions saved them as images.</summary>
    public HashSet<string> Extras { get; init; } = [];
    /// <summary>Albums found by an update that haven't been opened yet.</summary>
    public HashSet<Uri> New { get; init; } = [];
    /// <summary>How many images were added to known albums, by album address.</summary>
    public Dictionary<string, int> NewImages { get; init; } = [];
    public Uri? Next { get; set; }
    public DateTime Checked { get; set; }
    /// <summary>Held while reading from the site, so two readers never add the same albums.</summary>
    [JsonIgnore] public SemaphoreSlim Reading { get; } = new(1, 1);
    /// <summary>The user removed this page, so it must not be saved again.</summary>
    [JsonIgnore] public bool Removed { get; set; }
}

/// <summary>An address the user opened, listed on the tool's start screen.</summary>
public sealed record SavedSource(Uri Address, string Title, Uri? Cover, Uri Page, int Albums)
{
    public int Images { get; init; }
    public bool Pinned { get; init; }
    public DateTime Opened { get; init; }
    /// <summary>Albums found by an update that haven't been opened yet.</summary>
    public List<Uri> New { get; init; } = [];
    /// <summary>Known albums that got more images.</summary>
    public List<Uri> Updated { get; init; } = [];
}

/// <param name="Read">Albums whose images are known.</param>
/// <param name="DataSize">Size of the saved lists that only this page uses.</param>
/// <param name="OwnDownloads">Downloaded albums that no other saved page has.</param>
public sealed record PageStatus(int Read, long DataSize, int Downloaded, int Complete, int Files, int OwnDownloads, long DownloadSize);

/// <summary>What is saved of one album. Stored inside its folder.</summary>
public sealed class AlbumManifest
{
    public required Uri Address { get; init; }
    public required string Title { get; init; }
    /// <summary>File names by image address. Empty until that image is saved.</summary>
    public Dictionary<string, string> Files { get; init; } = [];
    /// <summary>Image numbers by image address. A number never changes once given.</summary>
    public Dictionary<string, int> Numbers { get; init; } = [];
    /// <summary>Size and fingerprint of each saved file, to notice damage later.</summary>
    public Dictionary<string, string> Checks { get; init; } = [];
    /// <summary>Images saved in the small size, because the full one couldn't be loaded.</summary>
    public HashSet<string> Small { get; init; } = [];
    /// <summary>Unfinished videos: what is needed to continue the same file.</summary>
    public Dictionary<string, string> Unfinished { get; init; } = [];
    /// <summary>The album was also searched for videos.</summary>
    public bool Videos { get; set; }
}

public sealed record DownloadedAlbum(string Folder, int Saved, int Total, bool Videos = false)
{
    public bool Complete => Total > 0 && Saved == Total;
}

/// <param name="Part">How much is done, from 0 to 1.</param>
/// <param name="Album">Number of the album being deleted, of <paramref name="Albums"/>. Without albums, only lists and previews are left.</param>
/// <param name="Files">Files that are done, of <paramref name="AllFiles"/>.</param>
public readonly record struct RemovalStep(double Part, int Album = 0, int Albums = 0, int Files = 0, int AllFiles = 0, string Name = "");

public sealed class RemovalResult
{
    /// <summary>Downloaded albums, and the files in them, that were moved to the Recycle Bin.</summary>
    public int Albums, Files;
    /// <summary>The user stopped it, so the rest is still there.</summary>
    public bool Stopped;
    /// <summary>Folders that couldn't be deleted.</summary>
    public List<string> Kept { get; } = [];
}

/// <summary>The local database: opened pages, previews and downloaded albums. Use from the UI thread.</summary>
public static partial class AlbumLibrary
{
    private const string ManifestName = ".album.json";
    private const long PreviewLimit = 500L << 20, ViewedLimit = 2L << 30;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private static readonly string Root = Path.Combine(AppInfo.DataFolder, "albums");
    private static readonly string Pages = Path.Combine(Root, "pages");
    private static readonly string SourcesFile = Path.Combine(Root, "saved.json");
    private static readonly string DownloadsFile = Path.Combine(Root, "downloads.json");
    private static readonly Dictionary<string, DownloadedAlbum> Downloads = Read<Dictionary<string, DownloadedAlbum>>(DownloadsFile) ?? [];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> LocalFiles = new();

    public static string Previews { get; } = Path.Combine(Root, "previews");
    /// <summary>Full images that were viewed, exactly as the site sent them.</summary>
    public static string Viewed { get; } = Path.Combine(Root, "viewed");
    private static readonly List<SavedSource> Sources = Read<List<SavedSource>>(SourcesFile) ?? [];
    /// <summary>Pinned addresses first, then the most recently opened.</summary>
    public static IReadOnlyList<SavedSource> Recent =>
        [.. Sources.OrderByDescending(s => s.Pinned).ThenByDescending(s => s.Opened)];
    public static string DownloadFolder =>
        AlbumSettings.Current.AlbumFolder is { Length: > 0 } chosen ? chosen : Path.Combine(AppInfo.DataFolder, "downloads");

    /// <summary>Raised when an album's download state changes.</summary>
    public static event Action<Uri>? AlbumChanged;
    /// <summary>Raised when the text on the cards of saved pages may have changed.</summary>
    public static event Action? SourcesChanged;
    public static void ShowSources() => SourcesChanged?.Invoke();

    /// <summary>One line for the main page.</summary>
    public static string Summary()
    {
        if (Sources.Count == 0) return T("Paste an address to start");
        var added = Sources.SelectMany(s => s.New).Distinct().Count(a => !Downloads.ContainsKey(a.AbsoluteUri));
        return AlbumDownloader.Count(Sources.Count, "saved page") + (added > 0 ? $"  ·  {AlbumDownloader.Count(added, "new album")}"
            : Sources.Sum(s => s.Albums) is > 0 and var albums ? $"  ·  {AlbumDownloader.Count(albums, "album")}" : "");
    }

    // ---- Pages

    private static readonly Dictionary<string, WeakReference<SavedPage>> Open = [];

    /// <summary>Gives the page from the database. While a page is in use, everyone shares one copy. Use from the UI thread.</summary>
    public static SavedPage? Load(Uri requested)
    {
        if (InUse(requested) is { } page) return page;
        page = Read<SavedPage>(PageFile(requested));
        if (page is { InsideAlbum: true, Version: 0 }) return null;
        if (page is not null) Open[requested.AbsoluteUri] = new(page);
        return page;
    }

    private static SavedPage? InUse(Uri requested) =>
        Open.TryGetValue(requested.AbsoluteUri, out var reference) && reference.TryGetTarget(out var page) ? page : null;

    public static void Save(SavedPage page)
    {
        unsaved.Remove(page);
        if (page.Removed) return;
        Open[page.Requested.AbsoluteUri] = new(page);
        Write(PageFile(page.Requested), page);
        if (page.InsideAlbum) return;
        UpdateSource(page);
        Write(SourcesFile, Sources);
    }

    private static readonly HashSet<SavedPage> unsaved = [];
    private static System.Windows.Threading.DispatcherTimer? saveTimer;

    /// <summary>Saves within a few seconds. A long list grows page by page, and writing all of it each time is slow.
    /// After a crash, the last few pages are read from the site again.</summary>
    public static void SaveSoon(SavedPage page)
    {
        if (page.Removed) return;
        Open[page.Requested.AbsoluteUri] = new(page);
        if (!page.InsideAlbum) UpdateSource(page);
        unsaved.Add(page);
        if (saveTimer is null)
        {
            saveTimer = new() { Interval = TimeSpan.FromSeconds(8) };
            saveTimer.Tick += (_, _) => FlushSaves();
        }
        if (!saveTimer.IsEnabled) saveTimer.Start();
    }

    /// <summary>Writes everything that is still waiting.</summary>
    public static void FlushSaves()
    {
        saveTimer?.Stop();
        foreach (var page in unsaved.ToList()) Save(page);
    }

    private static void UpdateSource(SavedPage page)
    {
        var at = Sources.FindIndex(s => s.Address == page.Requested);
        var source = new SavedSource(page.Requested, page.Title,
            page.Albums.FirstOrDefault()?.Cover ?? page.Images.FirstOrDefault()?.Thumbnail, page.Address, page.Albums.Count)
        {
            Images = page.Images.Count, New = [.. page.New], Updated = [.. page.NewImages.Keys.Select(k => new Uri(k))],
            Pinned = at >= 0 && Sources[at].Pinned, Opened = at >= 0 ? Sources[at].Opened : DateTime.UtcNow,
        };
        if (at >= 0) Sources[at] = source;
        else Sources.Add(source);
    }

    public static void MarkOpened(Uri requested) => Change(requested, s => s with { Opened = DateTime.UtcNow });

    public static void SetPinned(Uri requested, bool pinned) => Change(requested, s => s with { Pinned = pinned });

    private static void Change(Uri requested, Func<SavedSource, SavedSource> change)
    {
        var at = Sources.FindIndex(s => s.Address == requested);
        if (at < 0) return;
        Sources[at] = change(Sources[at]);
        Write(SourcesFile, Sources);
    }

    public static int CountNotDownloaded(IEnumerable<Uri> albums) => albums.Count(a => FindDownload(a) is null);

    /// <summary>The page and its albums, without those that another saved page also uses.</summary>
    private static async Task<List<Uri>> OwnAlbums(SavedPage page)
    {
        var others = Sources.Where(s => s.Address != page.Requested).Select(s => s.Address).ToList();
        List<Uri> albums = [page.Requested, .. page.Albums.Select(a => a.Address)];
        var shared = await Task.Run(() => others.Concat(others.SelectMany(o => Read<SavedPage>(PageFile(o))?.Albums.Select(a => a.Address) ?? [])).ToHashSet());
        return [.. albums.Distinct().Where(a => !shared.Contains(a))];
    }

    public static async Task<PageStatus> StatusAsync(SavedPage page)
    {
        var own = await OwnAlbums(page);
        var albums = page.Albums.Count > 0 ? page.Albums.Select(a => a.Address).ToList() : [page.Requested];
        var downloads = albums.Select(FindDownload).OfType<DownloadedAlbum>().ToList();
        var ownFolders = own.Select(FindDownload).OfType<DownloadedAlbum>().Select(d => d.Folder).ToList();
        return await Task.Run(() => new PageStatus(
            albums.Count(a => File.Exists(PageFile(a))),
            own.Sum(a => new FileInfo(PageFile(a)) is { Exists: true } file ? file.Length : 0),
            downloads.Count, downloads.Count(d => d.Complete), downloads.Sum(d => d.Saved),
            ownFolders.Count, ownFolders.Sum(FolderSize)));
    }

    private static long FolderSize(string folder)
    {
        try { return new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Removes a page, the lists of its albums and their saved previews. When it is stopped, the page stays with the albums that are left.</summary>
    /// <param name="withDownloads">First move the downloaded albums to the Recycle Bin.</param>
    public static async Task<RemovalResult> ForgetAsync(SavedPage page, bool withDownloads, IProgress<RemovalStep> progress, CancellationToken stop)
    {
        var result = new RemovalResult();
        var own = await OwnAlbums(page);
        var folders = withDownloads ? own.Select(a => (Album: a, Download: FindDownload(a))).Where(f => f.Download is not null).ToList() : [];
        // The files take most of the time. The lists are one small step for each album.
        var files = folders.Sum(f => f.Download!.Saved);
        double size = files + folders.Count + own.Count;
        int number = 0, passed = 0;
        foreach (var (album, download) in folders)
        {
            if (stop.IsCancellationRequested) break;
            var folder = download!.Folder;
            number++;
            void Show(double part) => progress.Report(new((passed + number - 1 + part * (download.Saved + 1)) / size, number, folders.Count, passed + (int)(part * download.Saved), files, Path.GetFileName(folder)));
            Show(0);
            // Only a folder this app made for exactly this album.
            if (await Task.Run(() => Read<AlbumManifest>(Path.Combine(folder, ManifestName))?.Address == album) && await RecycleBin.MoveAsync(folder, Show))
            {
                Downloads.Remove(album.AbsoluteUri);
                result.Albums++;
                result.Files += download.Saved;
            }
            else result.Kept.Add(folder);
            passed += download.Saved;
        }
        if (result.Albums > 0) Write(DownloadsFile, Downloads);
        if (stop.IsCancellationRequested)
        {
            result.Stopped = true;
            return result;
        }

        own = await OwnAlbums(page); // The list may have grown.
        Sources.RemoveAll(s => s.Address == page.Requested);
        Write(SourcesFile, Sources);
        page.Removed = true;
        foreach (var album in own)
        {
            if (InUse(album) is { } open) open.Removed = true;
            Open.Remove(album.AbsoluteUri);
        }
        var covers = page.Albums.Select(a => a.Cover).OfType<Uri>().ToList();
        // This part is quick and isn't stopped half way.
        await Task.Run(() =>
        {
            foreach (var cover in covers) DeletePreview(cover);
            var shown = Environment.TickCount64;
            for (var i = 0; i < own.Count; i++)
            {
                foreach (var image in Read<SavedPage>(PageFile(own[i]))?.Images ?? [])
                {
                    DeletePreview(image.Thumbnail);
                    TryDelete(Path.Combine(Previews, CopyName(image) + "-sharp.jpg"));
                    TryDelete(Path.Combine(Viewed, CopyName(image) + ".img"));
                }
                TryDelete(PageFile(own[i]));
                if (Environment.TickCount64 - shown < 60) continue;
                shown = Environment.TickCount64;
                progress.Report(new(Math.Min(1, (files + folders.Count + i + 1) / size)));
            }
        });
        return result;
    }

    private static void DeletePreview(Uri image) => TryDelete(Path.Combine(Previews, Hash(image.AbsoluteUri) + ".jpg"));

    /// <summary>Removes previews, viewed images and saved pages. Downloaded albums stay. When it is stopped, the pages stay.</summary>
    public static async Task<RemovalResult> ClearAsync(IProgress<RemovalStep> progress, CancellationToken stop)
    {
        var stopped = await Task.Run(() =>
        {
            var files = new[] { Previews, Viewed }.Where(Directory.Exists).SelectMany(Directory.GetFiles).ToList();
            var shown = 0L;
            for (var i = 0; i < files.Count; i++)
            {
                if (stop.IsCancellationRequested) return true;
                TryDelete(files[i]);
                if (Environment.TickCount64 - shown < 60) continue;
                shown = Environment.TickCount64;
                progress.Report(new((double)i / files.Count));
            }
            return stop.IsCancellationRequested;
        });
        if (stopped) return new() { Stopped = true };
        unsaved.Clear();
        Sources.Clear();
        foreach (var reference in Open.Values)
            if (reference.TryGetTarget(out var page)) page.Removed = true;
        Open.Clear();
        await Task.Run(() =>
        {
            foreach (var folder in new[] { Pages, Previews, Viewed })
            {
                try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            TryDelete(SourcesFile);
        });
        return new();
    }

    private static string PageFile(Uri address) => Path.Combine(Pages, Hash(address.AbsoluteUri) + ".json");

    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];

    // ---- Downloads

    public static DownloadedAlbum? FindDownload(Uri album) =>
        Downloads.TryGetValue(album.AbsoluteUri, out var found) && Directory.Exists(found.Folder) ? found : null;

    /// <summary>How many images and videos an album has, or null when it wasn't read yet.</summary>
    public static int? CountFiles(Uri album) =>
        FindDownload(album) is { Total: > 0 } found ? found.Total : Load(album) is { } page ? page.Images.Count + page.Videos.Count : null;

    /// <summary>Every album with a folder on this PC.</summary>
    public static List<(Uri Address, string Title)> AllDownloads() =>
        [.. Downloads.Where(d => Directory.Exists(d.Value.Folder)).Select(d => (new Uri(d.Key), Path.GetFileName(d.Value.Folder)))];

    /// <summary>Whether nothing is left to download, including videos when they are wanted.</summary>
    public static bool IsSaved(Uri album) => FindDownload(album) is { } found && IsComplete(found);

    private static bool IsComplete(DownloadedAlbum album) => album.Complete && (album.Videos || !AlbumSettings.Current.DownloadVideos);

    /// <summary>For how many of these albums <see cref="IsSaved"/> is true. A list can have thousands, so this looks into the folder
    /// of the site once instead of asking Windows for each album.</summary>
    public static int CountSaved(IEnumerable<AlbumLink> albums)
    {
        var folders = albums.Select(a => Downloads.GetValueOrDefault(a.Address.AbsoluteUri)).OfType<DownloadedAlbum>().Where(IsComplete).Select(d => d.Folder).ToList();
        // A few of many are quicker to ask for.
        if (folders.Count < Downloads.Count / 20) return folders.Count(Directory.Exists);
        return folders.GroupBy(Path.GetDirectoryName, StringComparer.OrdinalIgnoreCase).Sum(site =>
        {
            try
            {
                var there = Directory.EnumerateDirectories(site.Key ?? "").Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
                return site.Count(f => there.Contains(Path.GetFileName(f)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return site.Count(Directory.Exists); }
        });
    }

    /// <summary>Gives the album's folder and contents list, creating them the first time.</summary>
    public static (string Folder, AlbumManifest Manifest) OpenAlbum(Uri album, string title)
    {
        if (FindDownload(album) is { } known && Read<AlbumManifest>(Path.Combine(known.Folder, ManifestName)) is { } existing)
            return (known.Folder, existing);

        var site = Path.Combine(DownloadFolder, SafeName(album.IsFile ? "Local files" : album.Host));
        var folder = "";
        // The last name is the one for a new folder. The others may have been used before, when names were shown differently.
        foreach (var name in new[] { SafeName(title), SafeName(ShortName.From(title, album)), SafeName(ShortName.Show(title, album)) })
        {
            folder = Path.Combine(site, name);
            for (var i = 2; Directory.Exists(folder); i++)
            {
                // Reuse this album's folder after the database was lost. Never mix two albums with one name.
                if (Read<AlbumManifest>(Path.Combine(folder, ManifestName)) is { } manifest && manifest.Address == album)
                    return (folder, manifest);
                folder = Path.Combine(site, $"{name} ({i})");
            }
        }
        Directory.CreateDirectory(folder);
        return (folder, new AlbumManifest { Address = album, Title = title });
    }

    public static void SaveAlbum(string folder, AlbumManifest manifest)
    {
        var file = Path.Combine(folder, ManifestName);
        Write(file, manifest, required: true);
        File.SetAttributes(file, FileAttributes.Hidden);
        Downloads[manifest.Address.AbsoluteUri] = new DownloadedAlbum(folder, manifest.Files.Count, manifest.Numbers.Count, manifest.Videos);
        Write(DownloadsFile, Downloads);
        AlbumChanged?.Invoke(manifest.Address);
    }

    /// <summary>Counts images that were added to a downloaded album, so it shows as not complete and can be downloaded again.</summary>
    public static void NoteAdditions(SavedPage page)
    {
        if (FindDownload(page.Requested) is not { } found || Read<AlbumManifest>(Path.Combine(found.Folder, ManifestName)) is not { } manifest) return;
        var keys = page.Images.Select(ImageKey).Concat(manifest.Videos ? page.Videos.Select(VideoKey) : []);
        var number = manifest.Numbers.Count == 0 ? 0 : manifest.Numbers.Values.Max();
        var before = manifest.Numbers.Count;
        foreach (var key in keys)
            if (!manifest.Numbers.ContainsKey(key)) manifest.Numbers[key] = ++number;
        if (manifest.Numbers.Count == before) return;
        try { SaveAlbum(found.Folder, manifest); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // The next download looks again.
    }

    /// <summary>Takes pictures that aren't part of the album out of its folder, into the Recycle Bin.</summary>
    /// <returns>How many files were moved.</returns>
    public static async Task<int> RemoveExtrasAsync(SavedPage page, string folder, AlbumManifest manifest)
    {
        var wanted = page.Images.Select(ImageKey).ToHashSet();
        return await RemoveAsync(folder, manifest, manifest.Numbers.Keys.Where(k => page.Extras.Contains(k) && !wanted.Contains(k)), withNumber: true);
    }

    /// <summary>Takes out a picture that was saved for three or more different images. The site gave it in place of the real ones.</summary>
    /// <returns>The images that are missing now.</returns>
    public static async Task<List<string>> RemoveStandInsAsync(string folder, AlbumManifest manifest)
    {
        // Several addresses can share one file, which is no copy.
        List<string> wrong = [.. manifest.Checks.Where(c => manifest.Files.ContainsKey(c.Key)).GroupBy(c => c.Value)
            .Where(g => g.Select(c => manifest.Files[c.Key]).Distinct().Count() >= 3).SelectMany(g => g.Select(c => c.Key))];
        await RemoveAsync(folder, manifest, wrong, withNumber: false);
        return [.. wrong.Where(k => !manifest.Files.ContainsKey(k))];
    }

    private static async Task<int> RemoveAsync(string folder, AlbumManifest manifest, IEnumerable<string> keys, bool withNumber)
    {
        var moved = 0;
        foreach (var key in keys.ToList())
        {
            if (manifest.Files.TryGetValue(key, out var name) && Path.Combine(folder, name) is var file && File.Exists(file))
            {
                try
                {
                    await Task.Run(() => Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin));
                    moved++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException) { continue; }
            }
            manifest.Files.Remove(key);
            if (withNumber) manifest.Numbers.Remove(key);
            manifest.Checks.Remove(key);
            manifest.Small.Remove(key);
        }
        return moved;
    }

    public static string VideoKey(WebVideo video) => video.Sources[0].AbsoluteUri;

    public static string? LocalFile(WebVideo video) =>
        LocalFiles.TryGetValue(VideoKey(video), out var path) && File.Exists(path) ? path : null;

    public static string ImageKey(WebImage image) => (image.ViewPage ?? image.Sources[0]).AbsoluteUri;

    /// <summary>The name for saved copies. Images with their own page got a new one, because earlier versions could save a wrong picture for them.</summary>
    public static string CopyName(WebImage image) => Hash(ImageKey(image) + (image.ViewPage is null ? "" : "#2"));

    /// <summary>Lets the viewer use this album's downloaded files instead of the network.</summary>
    public static void UseLocalFiles(Uri album)
    {
        if (FindDownload(album) is not { } found
            || Read<AlbumManifest>(Path.Combine(found.Folder, ManifestName)) is not { } manifest) return;
        foreach (var (key, name) in manifest.Files) LocalFiles[key] = Path.Combine(found.Folder, name);
    }

    public static string? LocalFile(WebImage image) =>
        LocalFiles.TryGetValue(ImageKey(image), out var path) && File.Exists(path) ? path : null;

    [GeneratedRegex(@"[\\/:*?""<>|\x00-\x1F]+")]
    private static partial Regex Forbidden();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"^(con|prn|aux|nul|com\d|lpt\d)(\..*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Reserved();

    /// <summary>Turns a title into a folder name Windows accepts.</summary>
    public static string SafeName(string title)
    {
        var name = Spaces().Replace(Forbidden().Replace(title, " "), " ").Trim(' ', '.', '…');
        if (name.Length > 100) name = name[..(char.IsHighSurrogate(name[99]) ? 99 : 100)].Trim(' ', '.');
        return name.Length == 0 ? "Album" : Reserved().IsMatch(name) ? "_" + name : name;
    }

    // ---- Backup

    /// <summary>Raised when a backup added or changed pages.</summary>
    public static event Action? Merged;

    /// <summary>The database without pictures: names inside the backup, and contents.</summary>
    public static SortedDictionary<string, byte[]> BackupFiles()
    {
        FlushSaves();
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        if (!Directory.Exists(Pages)) return files;
        foreach (var file in new[] { SourcesFile, DownloadsFile }.Where(File.Exists).Concat(Directory.EnumerateFiles(Pages, "*.json")))
        {
            try { files["albums/" + Path.GetRelativePath(Root, file).Replace('\\', '/')] = File.ReadAllBytes(file); }
            catch (FileNotFoundException) { } // Removed meanwhile.
        }
        return files;
    }

    /// <summary>Adds what a backup has and this PC doesn't. Nothing here is removed.</summary>
    /// <returns>How many pages were added or updated.</returns>
    public static async Task<int> MergeAsync(Dictionary<string, byte[]> backup, CancellationToken token)
    {
        FlushSaves();
        var inUse = Open.Where(o => o.Value.TryGetTarget(out _)).Select(o => PageFile(new Uri(o.Key))).ToHashSet();
        var changed = await Task.Run(() =>
        {
            var count = 0;
            foreach (var (name, bytes) in backup.Where(f => f.Key.StartsWith("albums/pages/")))
            {
                token.ThrowIfCancellationRequested();
                if (Parse<SavedPage>(bytes) is not { } theirs) continue;
                // The name is worked out here, so a backup can't write anywhere else.
                var file = PageFile(theirs.Requested);
                if (inUse.Contains(file)) continue;
                if (Read<SavedPage>(file) is { } ours && (Size(ours), ours.Checked).CompareTo((Size(theirs), theirs.Checked)) >= 0) continue;
                Write(file, theirs);
                count++;
            }
            return count;
        }, token);
        foreach (var theirs in Parse<List<SavedSource>>(backup.GetValueOrDefault("albums/saved.json")) ?? [])
        {
            var at = Sources.FindIndex(s => s.Address == theirs.Address);
            if (at < 0) Sources.Add(theirs);
            else if (theirs.Opened > Sources[at].Opened) Sources[at] = theirs;
        }
        foreach (var (album, theirs) in Parse<Dictionary<string, DownloadedAlbum>>(backup.GetValueOrDefault("albums/downloads.json")) ?? [])
            if (!Downloads.TryGetValue(album, out var ours) || !Directory.Exists(ours.Folder)) Downloads[album] = theirs;
        Write(SourcesFile, Sources);
        Write(DownloadsFile, Downloads);
        Merged?.Invoke();
        return changed;

        static int Size(SavedPage page) => page.Albums.Count + page.Images.Count + page.Videos.Count;
    }

    private static T? Parse<T>(byte[]? bytes) where T : class
    {
        try { return bytes is null ? null : JsonSerializer.Deserialize<T>(bytes, Json); }
        catch (JsonException) { return null; }
    }

    // ---- Files

    /// <summary>Deletes the oldest previews and viewed images when they take too much space.</summary>
    public static void Trim()
    {
        Trim(Previews, PreviewLimit);
        Trim(Viewed, ViewedLimit);
    }

    private static void Trim(string folder, long limit)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            var files = new DirectoryInfo(folder).GetFiles().OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            long total = 0;
            foreach (var file in files)
                if ((total += file.Length) > limit) file.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static T? Read<T>(string file) where T : class
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllBytes(file), Json) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    /// <param name="required">Report a failure. Otherwise the app just works without that saved copy.</param>
    private static void Write<T>(string file, T value, bool required = false)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, Json));
            for (var tries = 0; ; tries++)
            {
                try
                {
                    File.Move(temp, file, overwrite: true);
                    break;
                }
                // A backup may be reading this file right now.
                catch (Exception e) when (tries < 5 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(20); }
            }
        }
        catch (Exception e) when (!required && (e is IOException or UnauthorizedAccessException)) { }
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.Albums;

/// <summary>Limits how many images load at once from one site. Slows down when the site is busy. Use from the UI thread.</summary>
internal sealed class SiteLane(int limit)
{
    private readonly int most = limit;
    private readonly Queue<TaskCompletionSource> waiting = new();
    private int allowed = limit, inUse, good;
    private long slowedAt = -10_000, pausedUntil;

    public async Task Enter(CancellationToken token)
    {
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        waiting.Enqueue(turn);
        LetIn();
        await turn.Task.WaitAsync(token);
    }

    public void Leave()
    {
        inUse--;
        LetIn();
    }

    public void Worked()
    {
        if (allowed >= most || ++good < allowed * 2) return;
        good = 0;
        allowed++;
        LetIn();
    }

    /// <returns>The new limit, or 0 when it didn't change.</returns>
    public int SlowDown(TimeSpan pause)
    {
        good = 0;
        var now = Environment.TickCount64;
        pausedUntil = Math.Max(pausedUntil, now + (long)pause.TotalMilliseconds);
        _ = LetInLater(pause);
        // Images that were already on their way fail together. That counts once.
        if (now - slowedAt < 2000 || allowed <= 1) return 0;
        slowedAt = now;
        return allowed = Math.Max(1, allowed / 2);
    }

    private async Task LetInLater(TimeSpan pause)
    {
        await Task.Delay(pause + TimeSpan.FromMilliseconds(20));
        LetIn();
    }

    private void LetIn()
    {
        if (Environment.TickCount64 < pausedUntil) return;
        while (inUse < allowed && waiting.TryDequeue(out var turn))
        {
            inUse++;
            turn.SetResult();
        }
    }
}

/// <summary>Saves several albums to disk at the same time. Use from the UI thread.</summary>
public static partial class AlbumDownloader
{
    private const int MostPages = 2000, MostTries = 4;
    private const string VideoPart = ".video.part";

    private sealed record Job(Uri Address, string Title, bool Check)
    {
        public string Name => ShortName.Show(Title, Address);
        public int Saved, Total;
        /// <summary>Set while a video is loading.</summary>
        public string Video = "";
    }
    private enum ListMode { DownloadWhileReading, ReadFirst, Check }
    private sealed record Result(bool Complete, string Problem = "");

    /// <summary>Albums whose turn comes later, by their address. There can be thousands, and each of them is looked up often.</summary>
    private static readonly OrderedDictionary<Uri, Job> Waiting = [];
    private static readonly List<Job> Active = [];
    /// <summary>Lists to read to the end, so all their albums are downloaded or checked.</summary>
    private static readonly Queue<(SavedPage List, ListMode Mode)> Lists = new();
    private static readonly Dictionary<string, SiteLane> Lanes = [];
    private static readonly Queue<(long Time, int Bytes)> Arrived = new();
    private static SemaphoreSlim videoSlots = new(2);
    private static CancellationTokenSource? running;
    private static int finished, checkedAlbums, checkedFiles, repaired, smallImages;
    /// <summary>Albums that aren't complete, with the reason.</summary>
    private static readonly Dictionary<Uri, (Job Job, string Problem)> Incomplete = [];
    /// <summary>How far reading a list is, shown with the current download.</summary>
    private static string listStatus = "";

    public static event Action? Changed;
    /// <summary>More of a list was read.</summary>
    public static event Action<SavedPage>? ListGrew;
    /// <summary>Something for the log.</summary>
    public static event Action<string>? Message;

    public static bool Running => running is not null;
    /// <summary>Set while downloads are paused. Ends when they go on.</summary>
    private static TaskCompletionSource? paused;
    /// <summary>Interrupts long videos when downloads are paused. They continue from the same place.</summary>
    private static CancellationTokenSource pausing = new();
    public static bool Paused => paused is not null;

    /// <summary>Holds downloads, or lets them go on. Images that are already on their way still arrive.</summary>
    public static void SetPaused(bool pause)
    {
        if (pause == Paused || pause && !Running) return;
        if (pause)
        {
            paused = new(TaskCreationOptions.RunContinuationsAsynchronously);
            pausing.Cancel();
        }
        else
        {
            pausing = new();
            var waiting = paused!;
            paused = null;
            waiting.SetResult();
        }
        ShowProgress();
        Changed?.Invoke();
    }

    private static async Task WhilePaused(CancellationToken token)
    {
        while (paused is { } wait) await wait.Task.WaitAsync(token);
    }
    /// <summary>What to show to the user. Empty before the first download.</summary>
    public static string Status { get; private set; } = "";
    /// <summary>Progress of all albums together, from 0 to 100.</summary>
    public static double Progress { get; private set; }

    /// <summary>Takes the result of the last download away, for example because its albums were deleted.</summary>
    public static void ClearStatus()
    {
        if (Running) return;
        (Status, Progress) = ("", 0);
        Changed?.Invoke();
    }

    private static int AlbumsAtOnce => Math.Clamp((AlbumSettings.Current.DownloadsAtOnce + 2) / 3, 1, 5);

    public static bool IsWaiting(Uri album) => Waiting.ContainsKey(album) || Active.Any(a => a.Address == album);

    /// <param name="check">Also compare the files on disk with what was downloaded, and replace damaged ones.</param>
    public static void Add(IEnumerable<(Uri Address, string Title)> albums, bool check = false)
    {
        foreach (var (address, title) in albums)
            if (!IsWaiting(address)) Waiting.Add(address, new(address, title, check));
        SetPaused(false); // Who asks for more wants it to go on.
        if (running is null && Waiting.Count > 0) _ = Run();
        else ShowProgress();
    }

    /// <summary>Reads the rest of a list and downloads every album that isn't saved yet.</summary>
    /// <param name="readFirst">Read the whole list before the first download, instead of doing both at the same time.</param>
    public static void AddAll(SavedPage list, bool readFirst) => AddList(list, readFirst ? ListMode.ReadFirst : ListMode.DownloadWhileReading);

    /// <summary>Reads a whole list again to find albums that were missed, and checks the downloaded ones.</summary>
    public static void CheckList(SavedPage list) => AddList(list, ListMode.Check);

    private static void AddList(SavedPage list, ListMode mode)
    {
        if (Lists.All(l => l.List != list)) Lists.Enqueue((list, mode));
        SetPaused(false);
        if (running is null) _ = Run();
    }

    public static void Cancel()
    {
        Lists.Clear();
        Waiting.Clear();
        running?.Cancel();
    }

    /// <summary>How long to wait after a problem.</summary>
    internal static TimeSpan Pause(GalleryException problem, int tries) =>
        problem.Wait is { } asked && asked > TimeSpan.Zero ? TimeSpan.FromSeconds(Math.Min(60, asked.TotalSeconds + 0.2)) : TimeSpan.FromSeconds(1.5 * tries);

    private static async Task Run()
    {
        running = new CancellationTokenSource();
        var token = running.Token;
        finished = checkedAlbums = checkedFiles = repaired = smallImages = 0;
        Incomplete.Clear();
        Lanes.Clear();
        Arrived.Clear();
        videoSlots = new(2);
        var listProblem = "";
        var again = false;
        Task<string>? reading = null;
        var saving = new List<Task>();
        try
        {
            while (true)
            {
                if (reading is null && Lists.TryDequeue(out var next))
                {
                    reading = ReadList(next.List, next.Mode, token);
                    if (next.Mode == ListMode.ReadFirst) await reading;
                }
                if (reading is { IsCompleted: true })
                {
                    listProblem = $"{listProblem} {await reading}".Trim();
                    reading = null;
                    continue;
                }
                while (!Paused && saving.Count < AlbumsAtOnce && Waiting.Count > 0)
                {
                    var first = Waiting.GetAt(0).Value;
                    Waiting.RemoveAt(0);
                    Active.Add(first);
                    saving.Add(SaveJob(first, token));
                }
                ShowProgress();
                if (saving.Count == 0 && reading is null && !Paused)
                {
                    if (again || Incomplete.Count == 0) break;
                    // One more round for albums with missing files. A busy site often works a little later.
                    again = true;
                    Message?.Invoke(F($"Trying {Count(Incomplete.Count, "album")} with missing files again…"));
                    await Task.Delay(3000, token);
                    foreach (var (job, _) in Incomplete.Values)
                        if (!IsWaiting(job.Address)) Waiting.Add(job.Address, new(job.Address, job.Title, false));
                    continue;
                }
                // The short wait also notices albums that were added meanwhile.
                await Task.WhenAny([.. saving, .. reading is null ? Array.Empty<Task>() : [reading], Task.Delay(200, token)]);
                token.ThrowIfCancellationRequested();
                foreach (var done in saving.Where(t => t.IsCompleted).ToList())
                {
                    saving.Remove(done);
                    await done; // Passes on a full disk.
                }
            }
            foreach (var (job, problem) in Incomplete.Values) Message?.Invoke(F($"{job.Name}: not complete. {problem}"));
            Status = string.Join(" ", new[]
            {
                finished > 0 ? F($"{Count(finished, "album")} downloaded and complete.") : "",
                checkedAlbums > 0 ? F($"{Count(checkedAlbums, "album")} checked: {Count(checkedFiles, "file")} correct")
                    + (repaired > 0 ? F($", {repaired} missing or damaged") : "") + "." : "",
                smallImages > 0 ? F($"{Count(smallImages, "image")} only in the small size, because the site doesn't give the full one.") : "",
                Incomplete.Count > 0 ? F($"{Count(Incomplete.Count, "album")} not complete. See the log, and download again to get the rest.") : "",
                listProblem,
            }.Where(t => t.Length > 0));
            if (Status.Length == 0) Status = T("Every album is already downloaded.");
        }
        catch (OperationCanceledException)
        {
            Status = T("Download stopped. It continues from here next time.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = F($"Download stopped: {e.Message}");
        }
        // After Stop or a full disk, other albums and the list may still be busy.
        running.Cancel();
        foreach (var task in reading is null ? saving : [.. saving, reading])
        {
            try { await task; }
            catch (Exception e) when (e is OperationCanceledException or IOException or UnauthorizedAccessException) { }
        }
        listStatus = "";
        Lists.Clear();
        Waiting.Clear();
        Active.Clear();
        running.Dispose();
        running = null;
        SetPaused(false);
        Progress = 0;
        Changed?.Invoke();
    }

    private static async Task SaveJob(Job job, CancellationToken token)
    {
        try
        {
            Result result;
            try { result = await SaveAlbum(job, token); }
            catch (GalleryException e) { result = new(false, e.Message); }
            if (!result.Complete) Incomplete[job.Address] = (job, result.Problem);
            else
            {
                Incomplete.Remove(job.Address);
                if (job.Check) checkedAlbums++;
                else finished++;
            }
        }
        finally
        {
            Active.Remove(job);
        }
    }

    /// <summary>Reads a list to its end. Albums are saved in the database and queued as they are found.</summary>
    /// <returns>What went wrong, or nothing.</returns>
    private static async Task<string> ReadList(SavedPage list, ListMode mode, CancellationToken token)
    {
        var problem = "";
        int failures = 0, queued = 0;
        var seen = new HashSet<Uri>();
        Message?.Invoke($"{list.Name}: {(mode == ListMode.Check ? T("comparing with the site") : T("loading all albums"))}…");
        if (mode == ListMode.Check)
        {
            listStatus = F($"Reading {list.Name} again");
            ShowProgress();
            var had = list.Next is null;
            try
            {
                var (added, _) = await AlbumUpdater.RefreshAsync(list, token, full: true);
                Message?.Invoke(F($"{list.Name}: {Count(list.Albums.Count, "album")} in the list, ")
                    + (added == 0 ? T("none missed.") : F($"{added} {(had ? T("new or missed") : T("more"))} found, not downloaded yet.")));
            }
            catch (GalleryException e)
            {
                problem = F($"{list.Name}: couldn't compare the whole list. {e.Message}");
                Message?.Invoke(problem);
            }
            listStatus = "";
            ListGrew?.Invoke(list);
            foreach (var album in list.Albums.Where(a => AlbumLibrary.FindDownload(a.Address) is not null && !IsWaiting(a.Address)))
            {
                Waiting.Add(album.Address, new(album.Address, album.Title, true));
                queued++;
            }
            if (queued == 0 && problem.Length == 0) return T("The list is up to date. None of its albums are downloaded, so there are no files to check.");
            return problem;
        }
        ShowFound();
        while (list.Next is not null)
        {
            await WhilePaused(token);
            try
            {
                if (!await AlbumUpdater.ReadNextAsync(list, forAlbums: true, token)) break;
                failures = 0;
                ShowFound();
            }
            catch (GalleryException e)
            {
                if (e.Temporary && ++failures < 4)
                {
                    await Task.Delay(2000 * failures, token);
                    continue;
                }
                problem = F($"{list.Name}: couldn't load the whole list. Press Download again to continue. {e.Message}");
                Message?.Invoke(problem);
                break;
            }
        }
        token.ThrowIfCancellationRequested();
        ShowFound();
        listStatus = "";
        if (problem.Length == 0) Message?.Invoke(F($"{list.Name}: all {Count(list.Albums.Count, "album")} loaded, {queued} to download."));
        return problem;

        void ShowFound()
        {
            foreach (var album in list.Albums)
            {
                if (!seen.Add(album.Address) || AlbumLibrary.IsSaved(album.Address)) continue;
                queued++;
                if (!IsWaiting(album.Address)) Waiting.Add(album.Address, new(album.Address, album.Title, false));
            }
            ListGrew?.Invoke(list);
            listStatus = F($"Loading the list: {Count(list.Albums.Count, "album")} found");
            ShowProgress();
        }
    }

    [GeneratedRegex(@"[\[(（【]\s*(\d{1,4})\s*(?:P|photos?|pics?|pictures?|images?|张|張|枚|ảnh|hình)(?![a-z])", RegexOptions.IgnoreCase)]
    private static partial Regex PromisedCount();

    /// <summary>Size and SHA-256 of a file.</summary>
    private static string Fingerprint(string path)
    {
        using var file = File.OpenRead(path);
        return $"{file.Length}:{Convert.ToHexString(SHA256.HashData(file))}";
    }

    /// <summary>Forgets files that are missing or not as they were saved, so they are downloaded again.</summary>
    private static async Task CheckFiles(Job job, string folder, AlbumManifest manifest, CancellationToken token)
    {
        foreach (var (key, name) in manifest.Files.ToList())
        {
            var path = Path.Combine(folder, name);
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
            {
                manifest.Files.Remove(key);
                if (job.Check) repaired++;
                continue;
            }
            if (!job.Check) continue;
            if (manifest.Small.Contains(key))
            {
                manifest.Files.Remove(key); // The full size may be there by now.
                continue;
            }
            try
            {
                var isImage = !GalleryReader.IsVideoFile(new Uri(path));
                var (print, good) = await Task.Run(() => (Fingerprint(path),
                    manifest.Checks.ContainsKey(key) || !isImage || WebGallery.IsWholeImage(File.ReadAllBytes(path))), token);
                // Albums from earlier versions have no fingerprint yet.
                if (good && manifest.Checks.TryAdd(key, print) || manifest.Checks.GetValueOrDefault(key) == print)
                {
                    checkedFiles++;
                    continue;
                }
                // It may have been edited on purpose, so keep it under another name.
                var aside = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} (changed){Path.GetExtension(name)}");
                for (var i = 2; File.Exists(aside); i++)
                    aside = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} (changed {i}){Path.GetExtension(name)}");
                File.Move(path, aside);
                manifest.Files.Remove(key);
                manifest.Checks.Remove(key);
                repaired++;
                Message?.Invoke(F($"{job.Name}: {name} was damaged or changed. It is downloaded again, and the old one is kept as {Path.GetFileName(aside)}."));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Message?.Invoke(F($"{job.Name}: couldn't check {name}. {e.Message}"));
            }
        }
    }

    private static async Task<Result> SaveAlbum(Job job, CancellationToken token)
    {
        var (address, title) = (job.Address, job.Title);
        var page = AlbumLibrary.Load(address);
        if (page is null || page.Images.Count + page.Videos.Count == 0)
            page = await AlbumUpdater.PatientlyAsync(() => AlbumUpdater.ReadAsync(address, title, true, token), token);
        // Read every page again, because images can be added to the last one.
        else await AlbumUpdater.RefreshAsync(page, token, full: true);
        for (var i = 0; i < MostPages && page.Next is not null; i++)
        {
            await WhilePaused(token);
            if (!await AlbumUpdater.PatientlyAsync(() => AlbumUpdater.ReadNextAsync(page, forAlbums: false, token), token)) break;
        }
        var withVideos = AlbumSettings.Current.DownloadVideos;
        List<WebVideo> videos = withVideos ? [.. page.Videos] : [];
        if (withVideos && page.OtherVideos.Count > 0)
            Message?.Invoke(F($"{job.Name}: {Count(page.OtherVideos.Count, "video")} can't be saved, because the site streams them or uses another site's player."));
        if (page.Images.Count + videos.Count == 0)
            throw new GalleryException(page.Videos.Count > 0 ? T("Only videos here, and downloading videos is turned off.") : T("No images or video files found."));
        if (PromisedCount().Match(page.Title) is { Success: true } promise && int.Parse(promise.Groups[1].Value) is var promised
            && promised > page.Images.Count && promised is not (240 or 360 or 480 or 720 or 1080 or 1440 or 2160))
            Message?.Invoke(F($"{job.Name}: the title promises {promised} images, but the site shows {page.Images.Count}."));

        // No waiting between finding the folder and saving its list, so two albums can't take the same one.
        var (folder, manifest) = AlbumLibrary.OpenAlbum(address, title);
        var number = manifest.Numbers.Count == 0 ? 0 : manifest.Numbers.Values.Max();
        foreach (var image in page.Images)
            if (!manifest.Numbers.ContainsKey(AlbumLibrary.ImageKey(image))) manifest.Numbers[AlbumLibrary.ImageKey(image)] = ++number;
        foreach (var video in page.Videos)
        {
            var key = AlbumLibrary.VideoKey(video);
            if (withVideos && !manifest.Numbers.ContainsKey(key)) manifest.Numbers[key] = ++number;
            if (!withVideos && !manifest.Files.ContainsKey(key)) manifest.Numbers.Remove(key);
        }
        manifest.Videos = withVideos;
        AlbumLibrary.SaveAlbum(folder, manifest);
        if (await AlbumLibrary.RemoveExtrasAsync(page, folder, manifest) is > 0 and var extras)
            Message?.Invoke(F($"{job.Name}: {Count(extras, "picture")} that {(extras == 1 ? "isn't" : "aren't")} part of the album moved to the Recycle Bin."));
        if (await AlbumLibrary.RemoveStandInsAsync(folder, manifest) is { Count: > 0 } wrong)
        {
            repaired += wrong.Count;
            AlbumLibrary.SaveAlbum(folder, manifest);
            Message?.Invoke(F($"{job.Name}: {Count(wrong.Count, "file")} had the same picture instead of the real ones. They moved to the Recycle Bin and are downloaded again."));
        }
        await CheckFiles(job, folder, manifest, token);

        var missing = new Queue<WebImage>(page.Images.Where(m => !manifest.Files.ContainsKey(AlbumLibrary.ImageKey(m))));
        var tries = new Dictionary<string, int>();
        var problems = new Dictionary<int, string>();
        int unsaved = 0, small = 0, same = 0;
        var known = manifest.Checks.Where(c => manifest.Files.ContainsKey(c.Key)).GroupBy(c => c.Value).ToDictionary(g => g.Key, g => g.First().Key);
        void Counted()
        {
            (job.Saved, job.Total) = (manifest.Files.Count, manifest.Numbers.Count);
            ShowProgress();
        }
        async Task Worker()
        {
            while (true)
            {
                await WhilePaused(token);
                if (token.IsCancellationRequested || !missing.TryDequeue(out var image)) break;
                var key = AlbumLibrary.ImageKey(image);
                var host = image.Sources[0].Host;
                if (!Lanes.TryGetValue(host, out var lane)) Lanes[host] = lane = new SiteLane(AlbumSettings.Current.DownloadsAtOnce);
                await lane.Enter(token);
                try
                {
                    await WhilePaused(token); // The turn may have come later.
                    var (bytes, extension, isSmall) = await WebGallery.OriginalAsync(image, page.Address, token);
                    lane.Worked();
                    var print = await Task.Run(() => $"{bytes.LongLength}:{Convert.ToHexString(SHA256.HashData(bytes))}", token);
                    var name = $"{manifest.Numbers[key]:000}{extension}";
                    if (known.TryGetValue(print, out var twin) && twin != key && manifest.Files.TryGetValue(twin, out var twinName))
                    {
                        // The same file under an address that only differs after the "?" is the same image, not a new one.
                        if (new Uri(twin).GetLeftPart(UriPartial.Path) == new Uri(key).GetLeftPart(UriPartial.Path)) name = twinName;
                        else same++;
                    }
                    else known[print] = key;
                    if (name != twinNameOf(twin))
                    {
                        var part = Path.Combine(folder, name + ".part");
                        await File.WriteAllBytesAsync(part, bytes, token);
                        File.Move(part, Path.Combine(folder, name), overwrite: true);
                    }
                    (manifest.Files[key], manifest.Checks[key]) = (name, print);
                    problems.Remove(manifest.Numbers[key]);
                    if (isSmall) small++;
                    if (isSmall) manifest.Small.Add(key);
                    else manifest.Small.Remove(key);
                    Arrived.Enqueue((Environment.TickCount64, bytes.Length));
                    if (++unsaved >= 25)
                    {
                        unsaved = 0;
                        AlbumLibrary.SaveAlbum(folder, manifest); // So little is lost when the PC turns off.
                    }
                    Counted();
                }
                catch (GalleryException e)
                {
                    problems[manifest.Numbers[key]] = e.Message;
                    if (!e.Temporary) continue;
                    var count = tries[key] = tries.GetValueOrDefault(key) + 1;
                    if (lane.SlowDown(Pause(e, count)) is > 0 and var limit)
                        Message?.Invoke(F($"{host} is busy. Continuing with {Count(limit, "image")} at a time."));
                    if (count < MostTries) missing.Enqueue(image);
                }
                finally
                {
                    lane.Leave();
                }
            }

            string? twinNameOf(string? twin) => twin is null ? null : manifest.Files.GetValueOrDefault(twin);
        }
        async Task SaveVideo(WebVideo video)
        {
            var key = AlbumLibrary.VideoKey(video);
            var part = Path.Combine(folder, $"{manifest.Numbers[key]:000}{VideoPart}");
            var shown = 0L;
            await videoSlots.WaitAsync(token);
            try
            {
                while (true)
                {
                    await WhilePaused(token);
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(token, pausing.Token);
                    try
                    {
                        await Save(stop.Token);
                        break;
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested) { } // Paused. The part on disk stays.
                }
                Counted();
            }
            catch (GalleryException e)
            {
                problems[manifest.Numbers[key]] = e.Message;
            }
            finally
            {
                job.Video = "";
                videoSlots.Release();
            }

            async Task Save(CancellationToken token)
            {
                var extension = await WebGallery.SaveVideoAsync(video, page.Address, part, manifest.Unfinished.GetValueOrDefault(key),
                    mark =>
                    {
                        manifest.Unfinished[key] = mark;
                        AlbumLibrary.SaveAlbum(folder, manifest); // So it can continue even after the PC loses power.
                    },
                    (done, total) =>
                    {
                        if (Environment.TickCount64 - shown < 250) return;
                        shown = Environment.TickCount64;
                        job.Video = $"video {manifest.Numbers[key]}, {Megabytes(done)}" + (total > 0 ? F($" of {Megabytes(total)}") : "");
                        ShowProgress();
                    }, token);
                var name = $"{manifest.Numbers[key]:000}{extension}";
                var path = Path.Combine(folder, name);
                File.Move(part, path, overwrite: true);
                manifest.Checks[key] = await Task.Run(() => Fingerprint(path)); // Quick, and the file is already in its place.
                manifest.Files[key] = name;
                manifest.Unfinished.Remove(key);
            }
        }
        Counted();
        try
        {
            await Task.WhenAll(Enumerable.Range(0, AlbumSettings.Current.DownloadsAtOnce).Select(_ => Worker()));
            token.ThrowIfCancellationRequested();
            // Better a missing image that is reported than a wrong one.
            foreach (var key in await AlbumLibrary.RemoveStandInsAsync(folder, manifest))
            {
                same = 0;
                problems[manifest.Numbers[key]] = T("The site sent the same picture for different images.");
            }
            foreach (var video in videos.Where(v => !manifest.Files.ContainsKey(AlbumLibrary.VideoKey(v))).ToList()) await SaveVideo(video);
        }
        finally
        {
            // Unfinished videos stay, because they can continue.
            foreach (var part in Directory.GetFiles(folder, "*.part"))
                if (!part.EndsWith(VideoPart)) File.Delete(part);
            AlbumLibrary.SaveAlbum(folder, manifest);
            AlbumLibrary.UseLocalFiles(address);
        }
        smallImages += small;
        if (small > 0) Message?.Invoke(F($"{job.Name}: {Count(small, "image")} saved in the small size, because the site doesn't give the full one."));
        if (same > 0) Message?.Invoke(F($"{job.Name}: {Count(same, "image")} the same as another one. The site may show a stand-in for missing images."));
        // The files on disk decide, not only the list.
        var gone = manifest.Files.Where(f => !File.Exists(Path.Combine(folder, f.Value))).ToList();
        if (page.Next is not null) return new(false, T("The album has too many pages."));
        var lost = manifest.Numbers.Where(n => !manifest.Files.ContainsKey(n.Key)).Select(n => n.Value).Concat(gone.Select(f => manifest.Numbers[f.Key])).Order().ToList();
        return lost.Count == 0 ? new(true)
            : new(false, F($"Missing: {string.Join(", ", lost.Take(12))}{(lost.Count > 12 ? "…" : "")}. {problems.Values.FirstOrDefault()}").Trim());
    }

    private static void ShowProgress()
    {
        if (running is null) return;
        var now = Environment.TickCount64;
        while (Arrived.TryPeek(out var old) && now - old.Time > 4000) Arrived.Dequeue();
        var speed = Arrived.Sum(a => (long)a.Bytes) / 4.0 / 1048576;
        var known = Active.Where(a => a.Total > 0).ToList();
        var text = Active.Count == 0 ? (listStatus.Length > 0 ? listStatus : T("Starting…"))
            : known.Count == 0 ? F($"Reading {(Active.Count == 1 ? Active[0].Name : Count(Active.Count, "album"))}…")
            : F($"{(known.All(a => a.Check) ? T("Checking") : T("Downloading"))} {(Active.Count == 1 ? Active[0].Name : Count(Active.Count, "album"))}: ")
                + F($"{known.Sum(a => a.Saved)} of {Count(known.Sum(a => a.Total), "file")}");
        if (Active.Count > 0)
        {
            if (Active.FirstOrDefault(a => a.Video.Length > 0) is { } busy) text += $", {busy.Video}";
            if (Waiting.Count > 0) text += F($", {Count(Waiting.Count, "album")} waiting");
            if (speed >= 0.05) text += $"  ·  {speed:N1} MB/s";
            if (listStatus.Length > 0) text += $"  ·  {listStatus}";
        }
        var done = finished + checkedAlbums + Incomplete.Keys.Count(i => !IsWaiting(i));
        var all = done + Active.Count + Waiting.Count;
        Status = text;
        Progress = all == 0 ? 0 : 100 * (done + known.Sum(a => (double)a.Saved / a.Total)) / all;
        Changed?.Invoke();
    }

    private static string Megabytes(long bytes) => $"{bytes / 1048576.0:N0} MB";

    public static string Count(int number, string thing) => IsVietnamese ? $"{number} {T(thing)}" : $"{number} {thing}{(number == 1 ? "" : "s")}";
}

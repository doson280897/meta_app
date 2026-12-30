using System.ComponentModel;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using static Tooliko.Core.Texts;

namespace Tooliko.Core;

/// <summary>A tool package: what is offered, what is on this PC and what is in use. Use from the UI thread.</summary>
public sealed class ToolItem : INotifyPropertyChanged
{
    internal ToolItem(string id) => Id = id;

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Id { get; }
    /// <summary>Every version in the list, the newest first. Empty when it isn't offered any more.</summary>
    public IReadOnlyList<ToolPackage> Versions { get; internal set; } = [];
    /// <summary>The version that the user wants to keep. Null for always the newest.</summary>
    public string? Kept => AppSettings.Current.KeptVersions.GetValueOrDefault(Id) is { } kept && Versions.Any(v => v.Version == kept) ? kept : null;
    /// <summary>The version that the user wants: the kept one, or the newest that works with this app. Null when there is none any more.</summary>
    public ToolPackage? Offered => Kept is { } kept ? Versions.First(v => v.Version == kept) : Versions.FirstOrDefault(v => v.Works) ?? Versions.FirstOrDefault();
    /// <summary>A newer version that has to wait for an update of the app.</summary>
    public ToolPackage? Waiting => Kept is null && Versions.FirstOrDefault() is { Api: > ToolApi.Newest } newest && newest != Offered ? newest : null;
    /// <summary>The version on this PC.</summary>
    public ToolPackage? Installed { get; internal set; }
    /// <summary>The version whose DLL this run of the app has loaded. .NET can't exchange it for another one, that takes a restart.</summary>
    public ToolPackage? Loaded { get; internal set; }
    /// <summary>The tools on the main page. Null when they aren't there.</summary>
    public ToolModule? Module { get; internal set; }
    internal ToolModule? LoadedModule;
    /// <summary>From the development folder instead of a download.</summary>
    public bool IsDevelopment { get; internal set; }

    /// <summary>For showing it. The version on this PC comes first.</summary>
    public ToolPackage About => Installed ?? Offered!;
    public bool IsHere => Installed is not null || IsDevelopment;
    /// <summary>The wanted version was made for a newer app.</summary>
    public bool NeedsNewApp => Offered is { Api: > ToolApi.Newest };
    /// <summary>The version on this PC was made for an older app.</summary>
    public bool IsTooOld => Installed is { Api: < ToolApi.Oldest };
    public bool CanUpdate => Installed is not null && Offered is not null && Offered.Works && (Kept is null && Offered.Number > Installed.Number || IsDamaged);
    /// <summary>The user wants to keep another version than the one on this PC.</summary>
    public bool CanSwitch => Installed is not null && Kept is not null && Offered!.Works && Offered.Version != Installed.Version;
    /// <summary>The packages that took over its tools.</summary>
    public IReadOnlyList<ToolItem> Successors { get; internal set; } = [];
    /// <summary>Its tools are now offered as other packages, which are downloaded instead of an update.</summary>
    public bool CanReplace => Installed is not null && Successors.Count > 0;
    /// <summary>Another version is ready, but the one from before or an older library is still in use.</summary>
    public bool NeedsRestart => Installed is not null && (Loaded is null ? HasNewerLibrary : Installed.Version != Loaded.Version);
    internal bool HasNewerLibrary;
    /// <summary>It is on this PC, but can't be used.</summary>
    public bool IsDamaged { get; internal set; }
    /// <summary>What went wrong last, or null.</summary>
    public Func<string>? Problem { get; internal set; }

    /// <summary>From 0 to 1 while it is being downloaded, otherwise null.</summary>
    public double? Progress { get; internal set; }
    internal CancellationTokenSource? Loading;
    public void Cancel() => Loading?.Cancel();

    internal void Tell() => PropertyChanged?.Invoke(this, new(null));
}

/// <summary>
/// The tools. The app has none in itself: each is a package that is downloaded from GitHub when the user wants it, into a folder for each version
/// in data\tools. A copy of the signed list is kept with it, so each DLL can be checked before it is loaded. On GitHub, each version has a release of its own,
/// and the list of them is in the newest release of the app. Use from the UI thread.
/// </summary>
public sealed class ToolStore
{
    private const string ListName = "tools.list", UsedName = "version.txt", PartEnd = ".part", GoneEnd = ".gone";
#if UPDATE_TEST
    private static readonly string Address = Environment.GetEnvironmentVariable("TOOLIKO_TOOLS_TEST")!;
#else
    private const string Address = $"{AppInfo.SourcePage}/releases/";
#endif

    public static ToolStore Main { get; } = new(Path.Combine(AppInfo.DataFolder, "tools"), new(Address), UpdateSignature.Keys);

    private readonly string folder;
    private readonly Uri address, listAddress;
    private readonly IReadOnlyList<string> keys;
    private readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 8 << 20 };
    private readonly Dictionary<string, ToolItem> items = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What this run of the app has loaded besides the DLLs of the tools themselves, by file name.</summary>
    private readonly Dictionary<string, ListedFile> libraries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ToolPackage, TaskCompletionSource> fetching = [];
    private (ToolList List, byte[] File)? known;

    internal ToolStore(string folder, Uri address, IReadOnlyList<string> keys)
    {
        (this.folder, this.address, this.keys) = (folder, address, keys);
        listAddress = new(address, "latest/download/" + ListName);
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Tooliko", AppInfo.Version));
    }

    /// <summary>All packages, in the order of the list.</summary>
    public IReadOnlyList<ToolItem> Items { get; private set; } = [];
    /// <summary>Raised when something was added, removed, updated or found.</summary>
    public event Action? Changed;
    /// <summary>When the last answer from GitHub came.</summary>
    public DateTime? Checked { get; private set; }

    public bool IsDownloading => items.Values.Any(i => i.Loading is not null);
    public bool NeedsRestart => items.Values.Any(i => i.NeedsRestart);
    public IReadOnlyList<ToolItem> Updates => [.. Items.Where(i => i.CanUpdate || i.CanReplace)];

    private string FolderOf(string id) => Path.Combine(folder, id);
    private string FolderOf(ToolPackage package) => Path.Combine(folder, package.Id, package.Version);

    // ---- Starting

    /// <summary>Loads the tools on this PC.</summary>
    public void Load()
    {
        AssemblyLoadContext.Default.Resolving += Resolve;
        try { if (File.ReadAllBytes(Path.Combine(folder, ListName)) is var file) known = (ToolList.Read(file, keys), file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { } // It comes with the next check.
        try
        {
            foreach (var place in Directory.Exists(folder) ? Directory.GetDirectories(folder) : []) Find(Path.GetFileName(place));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ErrorLog.Write(e, "the folder with the tools can't be read"); }
        // The app was closed while it exchanged a package for newer ones. The old one still has all of its tools, so it goes on with that.
        foreach (var item in items.Values.Where(i => i.Installed?.Replaces is { } old && items.GetValueOrDefault(old) is { Installed: not null, IsDamaged: false }).ToList()) item.Installed = null;
        // Only now, because a tool uses the newest library that any of them has.
        foreach (var item in items.Values.Where(i => i is { Installed: not null, IsDamaged: false }).ToList()) Start(item);
        Sort();
    }

    /// <summary>Uses tools straight from their projects, without packages.</summary>
    public void Use(params ToolModule[] modules)
    {
        foreach (var module in modules)
        {
            var id = module.GetType().Name.Replace("Module", "");
            var item = Item(id);
            (item.Module, item.LoadedModule, item.IsDevelopment) = (module, module, true);
            if (item.Versions.Count == 0) item.Versions = [Describe(module, id, "0.0.0", [], "", DateTime.Now)];
        }
        ToolModules.Add(modules);
        Sort();
    }

    /// <summary>The entry of a package in the list.</summary>
    public static ToolPackage Describe(ToolModule module, string id, string version, IReadOnlyList<ListedFile> files, string notes, DateTime published)
    {
        List<ListedTool> tools = [.. module.Tools.Select(t => new ListedTool(t.Title, t.Description, t.Icon, t.Group?.Title ?? ""))];
        var texts = tools.SelectMany(t => new[] { t.Title, t.Description, t.Group }).Append(module.Title).Distinct().Where(module.Vietnamese.ContainsKey).ToDictionary(t => t, t => module.Vietnamese[t]);
        return new(id, version, ToolApi.Newest, module.Title, tools, texts, files, notes, published, module.Replaces);
    }

    private ToolItem Item(string id) => items.TryGetValue(id, out var item) ? item : items[id] = new(id);

    /// <summary>Finds the version of a package that was downloaded last. If that one isn't complete, another one that is.</summary>
    private void Find(string id)
    {
        var used = "";
        try { used = File.ReadAllText(Path.Combine(FolderOf(id), UsedName)).Trim(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Then it is the newest. Version 0.3.0 didn't write it.
        foreach (var place in Directory.GetDirectories(FolderOf(id)).Where(p => Version.TryParse(Path.GetFileName(p), out _))
            .OrderByDescending(p => Path.GetFileName(p) == used).ThenByDescending(p => Version.Parse(Path.GetFileName(p))))
        {
            var item = Item(id);
            try
            {
                var package = ToolList.Read(File.ReadAllBytes(Path.Combine(place, ListName)), keys).Packages.FirstOrDefault(p => p.Id == id && p.Version == Path.GetFileName(place))
                    ?? throw new InvalidDataException("The list doesn't have this version.");
                item.Installed ??= package;
                if (package.Files.FirstOrDefault(f => new FileInfo(Path.Combine(place, f.Name)) is var file && (!file.Exists || file.Length != f.Size)) is { } missing) throw new InvalidDataException($"{missing.Name} is missing or was changed.");
                (item.Installed, item.IsDamaged, item.Problem) = (package, false, null);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                ErrorLog.Write(e, $"{id} {Path.GetFileName(place)} can't be used");
                (item.IsDamaged, item.Problem) = (true, () => T("Its files are damaged. Please download it again."));
            }
        }
    }

    /// <summary>Loads the DLL and shows its tools. A problem is kept, so the other tools still work.</summary>
    private void Start(ToolItem item)
    {
        var package = item.Installed!;
        (item.IsDamaged, item.Problem, item.HasNewerLibrary) = (false, null, false);
        if (item.IsTooOld || package.Api > ToolApi.Newest) return;
        if (item.Loaded is not null)
        {
            // It was removed and came back. The DLL is still there, unless it is another version.
            if (item.NeedsRestart) return;
            item.Module = item.LoadedModule;
        }
        else
        {
            // .NET can't exchange a library that another tool uses now.
            if (item.HasNewerLibrary = package.Files.Any(f => libraries.TryGetValue(f.Name, out var own) && own.Number < f.Number && own.Sha256 != f.Sha256)) return;
            try
            {
                var main = LoadChecked(package, package.Files.First(f => f.Name == package.MainFile));
                item.Loaded = package;
                item.LoadedModule = item.Module = (ToolModule)Activator.CreateInstance(main.GetType($"Tooliko.Tools.{package.Id}.{package.Id}Module", throwOnError: true)!)!;
                if (item.Module.Tools.Count == 0) throw new InvalidDataException("It has no tools.");
            }
            catch (Exception e) // Whatever a tool does wrong must not stop the app.
            {
                ErrorLog.Write(e, $"{package.Id} {package.Version} can't be started");
                (item.Module, item.IsDamaged, item.Problem) = (null, true, () => T("It couldn't be started. Please download it again."));
                return;
            }
        }
        if (item.Module is not null) ToolModules.Add(item.Module);
    }

    /// <summary>
    /// .NET asks here for the DLLs that a tool needs besides its own. It has each only once, so when several tools bring the same one, all of them get the newest.
    /// The program in Pack checks that every version of a tool works with it.
    /// </summary>
    private Assembly? Resolve(AssemblyLoadContext context, AssemblyName name)
    {
        var (package, file) = items.Values.Select(i => i.Loaded ?? i.Installed).OfType<ToolPackage>().Where(p => p.Works)
            .SelectMany(p => p.Files.Where(f => f.Name.Equals(name.Name + ".dll", StringComparison.OrdinalIgnoreCase)).Select(f => (p, f))).OrderByDescending(f => f.f.Number).FirstOrDefault();
        if (file is null) return null;
        var library = LoadChecked(package, file);
        libraries[file.Name] = file;
        return library;
    }

    /// <summary>Loads a DLL when it is exactly the one from the signed list.</summary>
    private Assembly LoadChecked(ToolPackage package, ListedFile file)
    {
        var path = Path.Combine(FolderOf(package), file.Name);
        // While it is open here, nobody can change it between the check and the loading.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!Convert.ToHexString(SHA256.HashData(stream)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"{file.Name} was changed.");
        return AssemblyLoadContext.Default.LoadFromAssemblyPath(path);
    }

    // ---- The list

    /// <summary>Asks GitHub which tools and versions there are.</summary>
    /// <exception cref="InvalidDataException">The answer can't be used.</exception>
    public async Task CheckAsync()
    {
        byte[] file;
        try { file = await client.GetByteArrayAsync(listAddress); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound) { throw new InvalidDataException(T("The list of tools isn't there at the moment. Try again later.")); }
        var list = await Task.Run(() => ToolList.Read(file, keys));
        Checked = DateTime.Now;
        // An older list would hide updates.
        if (known is null || list.Made >= known.Value.List.Made)
        {
            known = (list, file);
            try
            {
                Directory.CreateDirectory(folder);
                var temp = Path.Combine(folder, ListName + ".tmp");
                await File.WriteAllBytesAsync(temp, file);
                File.Move(temp, Path.Combine(folder, ListName), overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // It is only for the next start.
        }
        Sort();
    }

    private void Sort()
    {
        IReadOnlyList<ToolPackage> offered = known?.List.Packages ?? [];
        foreach (var versions in offered.GroupBy(p => p.Id))
        {
            Item(versions.Key).Versions = [.. versions.OrderByDescending(p => p.Number)];
            foreach (var package in Item(versions.Key).Versions) Texts.Add(package.Vietnamese);
        }
        var order = offered.Select(p => p.Id).Distinct().ToList();
        foreach (var item in items.Values)
        {
            if (item.Installed is { } own) Texts.Add(own.Vietnamese);
            if (!item.IsDevelopment && !order.Contains(item.Id)) item.Versions = [];
        }
        foreach (var item in items.Values) item.Successors = [.. items.Values.Where(i => i.Offered is { Works: true } next && next.Replaces == item.Id)];
        // What replaces a package on this PC comes with the update of that one.
        Items = [.. items.Values.Where(i => i.Installed is not null || i.Offered is { } offer && (offer.Replaces is not { } old || items.GetValueOrDefault(old)?.Installed is null)).OrderBy(i => order.IndexOf(i.Id) is >= 0 and var at ? at : int.MaxValue).ThenBy(i => i.Id)];
        Tell();
    }

    private void Tell()
    {
        foreach (var item in items.Values) item.Tell();
        Changed?.Invoke();
    }

    /// <summary>Keeps a version of a tool, or follows the newest one again. Nothing is downloaded yet.</summary>
    /// <param name="version">Null for always the newest.</param>
    public void Choose(ToolItem item, string? version)
    {
        if (item.Loading is not null || item.IsDevelopment) return;
        if (version is null) AppSettings.Current.KeptVersions.Remove(item.Id);
        else AppSettings.Current.KeptVersions[item.Id] = version;
        AppSettings.Current.SaveSoon();
        if (!item.IsDamaged) item.Problem = null;
        Tell();
    }

    // ---- Downloading

    /// <summary>How much a download needs. Files that are already here don't count.</summary>
    public long DownloadSize(params IEnumerable<ToolPackage> packages) => packages.SelectMany(p => p.Files).DistinctBy(f => (f.Name, f.Sha256)).Where(f => Same(f) is null).Sum(f => f.LoadSize);

    /// <summary>The tools that a backup has something for, but that aren't on this PC.</summary>
    /// <param name="ids">The packages it was made with. Some of them may have been replaced since.</param>
    public IReadOnlyList<ToolItem> Missing(IReadOnlyList<string> ids) => [.. Items.Where(i => i.Module is null && (ids.Contains(i.Id) || i.Offered?.Replaces is { } old && ids.Contains(old)))];

    /// <summary>A file with the same contents, from the version before or another tool.</summary>
    private string? Same(ListedFile file) => items.Values.SelectMany(i => new[] { i.Installed, i.Loaded }).OfType<ToolPackage>()
        .Where(p => p.Files.Any(f => f.Name == file.Name && f.Sha256 == file.Sha256)).Select(p => Path.Combine(FolderOf(p), file.Name)).FirstOrDefault(File.Exists);

    /// <summary>Gets the version that the user wants. It is used at once, or after a restart when another version is in use. A problem is told by the item.</summary>
    public async Task DownloadAsync(ToolItem item)
    {
        if (item.CanReplace)
        {
            await ReplaceAsync(item);
            return;
        }
        if (item.Offered is not { } package || known is not { } from || item.Loading is not null || !package.Works || item.IsDevelopment) return;
        using var stop = item.Loading = new();
        (item.Progress, item.Problem) = (0, null);
        Tell();
        try
        {
            await FetchAsync(item, package, from.File, ProgressOf(item), stop.Token);
            Start(item);
            if (item.Module is { } module) await Backup.RestoreWaitingAsync(item.Id, module);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e) when (UpdateWatch.IsExpected(e))
        {
            ErrorLog.Write(e, $"{package.Id} {package.Version} wasn't downloaded");
            item.Problem = () => F($"Not downloaded: {UpdateWatch.Describe(e)}");
        }
        (item.Loading, item.Progress) = (null, null);
        Sort();
    }

    private static Progress<double> ProgressOf(ToolItem item, Func<double, double>? whole = null) => new(part =>
    {
        if (item.Loading is null) return;
        item.Progress = whole is null ? part : whole(part);
        item.Tell();
    });

    /// <summary>
    /// Exchanges an older package for the ones that took over its tools. It stays in use until they are complete, and when something goes wrong.
    /// </summary>
    private async Task ReplaceAsync(ToolItem old)
    {
        if (known is not { } from || old.Loading is not null || old.Successors.Any(i => i.Loading is not null)) return;
        using var stop = old.Loading = new();
        (old.Progress, old.Problem) = (0, null);
        Tell();
        List<ToolItem> added = [];
        var done = false;
        try
        {
            var missing = old.Successors.Where(i => i.Installed is null).ToList();
            foreach (var item in missing)
            {
                await FetchAsync(item, item.Offered!, from.File, ProgressOf(old, part => (added.Count + part) / missing.Count), stop.Token);
                added.Add(item);
            }
            var next = old.Successors;
            await TakeAwayAsync(old);
            done = true;
            foreach (var item in next.Where(i => i.Module is null))
            {
                Start(item);
                if (item.Module is { } module) await Backup.RestoreWaitingAsync(item.Id, module);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception e) when (UpdateWatch.IsExpected(e))
        {
            ErrorLog.Write(e, $"{old.Id} wasn't exchanged for {string.Join(", ", old.Successors.Select(i => i.Id))}");
            old.Problem = () => F($"Not downloaded: {UpdateWatch.Describe(e)}");
        }
        if (!done)
        {
            // Otherwise the same tools would be there twice after the next start.
            foreach (var item in added)
            {
                Delete(FolderOf(item.Id));
                item.Installed = null;
            }
        }
        (old.Loading, old.Progress) = (null, null);
        Sort();
    }

    private async Task FetchAsync(ToolItem item, ToolPackage package, byte[] list, IProgress<double> progress, CancellationToken stop)
    {
        // Another tool gets a library now that this one needs too, so it only has to come once.
        while (fetching.FirstOrDefault(f => f.Key.Files.Any(o => Same(o) is null && package.Files.Any(own => own.Name == o.Name && own.Sha256 == o.Sha256))).Value is { } other) await other.Task.WaitAsync(stop);
        var same = package.Files.ToDictionary(f => f.Name, Same);
        var done = fetching[package] = new();
        try
        {
            await Task.Run(() => FetchAsync(package, same, list, progress, stop), CancellationToken.None);
            item.Installed = package;
        }
        finally
        {
            fetching.Remove(package);
            done.SetResult();
        }
    }

    private async Task FetchAsync(ToolPackage package, Dictionary<string, string?> same, byte[] list, IProgress<double> progress, CancellationToken stop)
    {
        var target = FolderOf(package);
        var part = target + PartEnd;
        try
        {
            if (Directory.Exists(part)) Directory.Delete(part, recursive: true);
            Directory.CreateDirectory(part);
            long done = 0, shown = 0;
            var all = Math.Max(1, package.Files.Where(f => same[f.Name] is null).Sum(f => f.LoadSize));
            void Count(long bytes)
            {
                var now = Interlocked.Add(ref done, bytes);
                if (Environment.TickCount64 - Interlocked.Read(ref shown) < 60) return;
                Interlocked.Exchange(ref shown, Environment.TickCount64);
                progress.Report(Math.Clamp((double)now / all, 0, 1));
            }
            await Parallel.ForEachAsync(package.Files, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = stop }, async (file, token) =>
            {
                var to = Path.Combine(part, file.Name);
                if (same[file.Name] is { } here)
                {
                    File.Copy(here, to);
                    await using var copy = File.OpenRead(to);
                    if (Convert.ToHexString(await SHA256.HashDataAsync(copy, token)).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) return;
                }
                for (var attempt = 1; ; attempt++)
                {
                    long counted = 0;
                    try
                    {
                        await FetchAsync(new Uri(address, $"download/{package.Tag}/{file.Load}"), file, to, bytes => { counted += bytes; Count(bytes); }, token);
                        return;
                    }
                    catch (Exception e) when (attempt < 3 && !token.IsCancellationRequested && e is HttpRequestException { StatusCode: not HttpStatusCode.NotFound } or IOException or OperationCanceledException)
                    {
                        Count(-counted);
                        await Task.Delay(TimeSpan.FromSeconds(attempt), token);
                    }
                }
            });
            await File.WriteAllBytesAsync(Path.Combine(part, ListName), list, stop);
            if (Directory.Exists(target)) MoveAway(target);
            // A virus scanner can hold new files for a moment.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    Directory.Move(part, target);
                    break;
                }
                catch (Exception e) when (attempt < 20 && e is IOException or UnauthorizedAccessException) { await Task.Delay(250, stop); }
            }
            // The one from before may still be in use, and it can be a newer one.
            await File.WriteAllTextAsync(Path.Combine(FolderOf(package.Id), UsedName), package.Version, stop);
        }
        catch
        {
            Delete(part);
            throw;
        }
    }

    private async Task FetchAsync(Uri from, ListedFile file, string to, Action<long> count, CancellationToken stop)
    {
        // A line that is cut off would otherwise wait forever.
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(stop);
        wait.CancelAfter(TimeSpan.FromSeconds(30));
        using var answer = await client.GetAsync(from, HttpCompletionOption.ResponseHeadersRead, wait.Token);
        answer.EnsureSuccessStatusCode();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var source = new Counted(await answer.Content.ReadAsStreamAsync(wait.Token), count);
        await using var packed = new BrotliStream(source, CompressionMode.Decompress);
        await using var target = File.Create(to);
        var buffer = new byte[1 << 16];
        long size = 0;
        try
        {
            for (int read; (read = await packed.ReadAsync(buffer, wait.Token)) > 0;)
            {
                wait.CancelAfter(TimeSpan.FromSeconds(30));
                // Never more than announced, whatever the server sends.
                if ((size += read) > file.Size) break;
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), wait.Token);
            }
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { throw new IOException(T("The connection stopped.")); }
        catch (InvalidOperationException) { throw new InvalidDataException(T("The downloaded file is damaged.")); } // Not what was packed.
        if (size != file.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(T("The downloaded file is damaged."));
    }

    /// <summary>Tells how many bytes came over the network, before they are unpacked.</summary>
    private sealed class Counted(Stream inner, Action<long> count) : Stream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken stop = default)
        {
            var read = await inner.ReadAsync(buffer, stop);
            count(read);
            return read;
        }
        public override int Read(byte[] buffer, int offset, int length)
        {
            var read = inner.Read(buffer, offset, length);
            count(read);
            return read;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }

    // ---- Removing

    /// <summary>Takes the tools off the main page and deletes their files. What the user made with them stays.</summary>
    public async Task RemoveAsync(ToolItem item)
    {
        if (item.Installed is null || item.Loading is not null) return;
        try { await TakeAwayAsync(item); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { item.Problem = () => F($"Not removed: {e.Message}"); }
        Sort();
    }

    private async Task TakeAwayAsync(ToolItem item)
    {
        foreach (var place in Directory.Exists(FolderOf(item.Id)) ? Directory.GetDirectories(FolderOf(item.Id)).Where(p => Version.TryParse(Path.GetFileName(p), out _)).ToList() : []) MoveAway(place);
        if (item.Module is { } module)
        {
            try
            {
                module.Save();
                foreach (var tool in module.Tools.Where(t => t.Work is not null)) (await tool.Work!())?.Close();
                module.Stop();
            }
            catch (Exception e) { ErrorLog.Write(e, $"{item.Id} didn't close"); }
            item.Module = null;
            ToolModules.Remove(module);
        }
        (item.Installed, item.IsDamaged, item.Problem, item.HasNewerLibrary) = (null, false, null, false);
        AppSettings.Current.KeptVersions.Remove(item.Id);
        AppSettings.Current.SaveSoon();
    }

    /// <summary>Windows doesn't delete a DLL that is in use, but it can be renamed. The rest is done at the next start.</summary>
    private static void MoveAway(string place)
    {
        var gone = $"{place}{GoneEnd}{DateTime.Now.Ticks:x}";
        Directory.Move(place, gone);
        Delete(gone);
    }

    private static void Delete(string place)
    {
        try { if (Directory.Exists(place)) Directory.Delete(place, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Deletes other versions and what a download or removal left behind.</summary>
    public Task CleanUpAsync()
    {
        var inUse = items.Values.Where(i => i.Installed is not null).ToDictionary(i => i.Id, i => (Installed: i.Installed!.Version, Loaded: i.Loaded?.Version), StringComparer.OrdinalIgnoreCase);
        var busy = items.Values.Where(i => i.Loading is not null).Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Task.Run(() =>
        {
            try
            {
                foreach (var place in Directory.Exists(folder) ? Directory.GetDirectories(folder) : [])
                {
                    var id = Path.GetFileName(place);
                    if (busy.Contains(id)) continue;
                    foreach (var version in Directory.GetDirectories(place))
                    {
                        var name = Path.GetFileName(version);
                        var old = Version.TryParse(name, out _) ? inUse.TryGetValue(id, out var own) && name != own.Installed && name != own.Loaded : name.EndsWith(PartEnd) || name.Contains(GoneEnd);
                        if (old) Delete(version);
                    }
                    if (Directory.EnumerateDirectories(place).Any()) continue;
                    File.Delete(Path.Combine(place, UsedName));
                    if (!Directory.EnumerateFiles(place).Any()) Directory.Delete(place);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        });
    }
}

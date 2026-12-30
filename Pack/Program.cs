using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Reflection.Metadata;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Tooliko.Core;
using Tooliko.Pack;

// Used by build-tools.bat and by GitHub:
//   make  BUILD OUT [LIST]   makes OUT\tools.json with every version of every tool, and a folder with the files and notes of each version that is new.
//                            LIST is the published list, whose versions stay as they are.
//   check APP TOOLS...       tells whether the tool DLLs in the folders TOOLS find everything they use in the app DLLs in the folder APP,
//                            and in the newest of the libraries that they share.
//   fetch LIST TO            downloads the tool DLLs of all versions in a published list, for checking them.
try
{
    switch (args)
    {
        case ["make", var build, var to]: Make(build, to, null); break;
        case ["make", var build, var to, var old]: Make(build, to, old); break;
        case ["check", var app, .. { Length: > 0 } tools]: Links.Check(app, tools); break;
        case ["fetch", var list, var to]: await FetchAsync(list, to); break;
        default: throw new InvalidOperationException("Use it with make, check or fetch. See Pack/Program.cs.");
    }
    return 0;
}
catch (Exception e) when (e is InvalidOperationException or IOException or InvalidDataException or System.Net.Http.HttpRequestException)
{
    Console.Error.WriteLine($"error: {e.Message}");
    return 1;
}

static string HashOf(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

static void Make(string build, string to, string? oldList)
{
    // These come with the app.
    static bool IsPartOfApp(string name) => name is "Tooliko.Core" or "Tooliko.Web" || name.StartsWith("Microsoft.Web.WebView2");
    var projects = Path.GetFullPath("Tools");
    var before = oldList is null ? [] : ToolList.Read(File.ReadAllBytes(oldList)).Packages;
    using var client = NewClient();
    Directory.CreateDirectory(to);
    AssemblyLoadContext.Default.Resolving += (context, name) =>
        Directory.GetFiles(build, name.Name + ".dll", SearchOption.AllDirectories).FirstOrDefault() is { } file ? context.LoadFromAssemblyPath(Path.GetFullPath(file)) : null;

    // The smallest size takes a minute for a new library. For trying something out, that isn't needed.
    var level = Environment.GetEnvironmentVariable("TOOLIKO_QUICK_PACK") is null ? CompressionLevel.SmallestSize : CompressionLevel.Fastest;

    Packed Compress(string file)
    {
        var bytes = File.ReadAllBytes(file);
        var hash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        using var packed = new MemoryStream();
        using (var stream = new BrotliStream(packed, level, leaveOpen: true)) stream.Write(bytes);
        return new(new(Path.GetFileName(file), bytes.Length, hash, $"{Path.GetFileNameWithoutExtension(file)}.{hash[..16]}.br", packed.Length, VersionOf(file).ToString()), packed.ToArray());
    }

    // The app loads a library once for all tools. So one that is published stays the same file until it has really changed, also when it is built differently now.
    // That also saves time: packing the largest one takes a minute.
    Packed Library(string file)
    {
        var name = Path.GetFileName(file);
        var temp = Directory.CreateTempSubdirectory("tooliko-pack").FullName;
        try
        {
            foreach (var (tag, listed) in before.OrderByDescending(p => p.Published).SelectMany(p => p.Files.Where(f => f.Name == name && f.Name != p.MainFile).Select(f => (p.Tag, f))).DistinctBy(f => f.f.Sha256))
            {
                if (Fetch(client, tag, listed) is not { } found) continue;
                var place = Path.Combine(temp, name);
                File.WriteAllBytes(place, found.Content);
                var (here, there) = (VersionOf(file), VersionOf(place));
                var same = IdentityOf(file) == IdentityOf(place);
                if (IsOwn(name))
                {
                    if (here < there) throw new InvalidOperationException($"{name} {there} is already published, so {here} is too low.");
                    if (here > there) break;
                    if (!same) Console.WriteLine($"::notice::{name} {here} is published and is built differently now. If its code has changed, raise its version.");
                }
                else if (!same) continue;
                return new(listed with { Version = there.ToString() }, found.Packed);
            }
        }
        finally { Directory.Delete(temp, recursive: true); }
        return Compress(file);
    }
    ConcurrentDictionary<string, Lazy<Packed>> libraries = [];

    List<ToolPackage> packages = [];
    var added = 0;
    foreach (var project in Directory.GetFiles(projects, "Tooliko.*.csproj", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        var id = Path.GetFileNameWithoutExtension(project)["Tooliko.".Length..];
        var version = Regex.Match(File.ReadAllText(project), @"<Version>\s*(\d+\.\d+\.\d+)\s*</Version>") is { Success: true } found ? found.Groups[1].Value : throw new InvalidOperationException($"{id} has no version like 1.2.3 in its project.");
        var folder = Path.GetFullPath(Path.Combine(build, "Tooliko." + id, "release_win-x64"));
        var main = Path.Combine(folder, $"Tooliko.{id}.dll");
        var all = before.Where(p => p.Id == id).OrderByDescending(p => p.Number).ToList();
        var published = all.FirstOrDefault();
        if (published is not null && Version.Parse(version) < published.Number) throw new InvalidOperationException($"{id} {published.Version} is already published, so {version} is too low.");
        if (published is not null && published.Version == version)
        {
            // What people already have doesn't change.
            packages.AddRange(all);
            var same = HashOf(main) == published.Files.First(f => f.Name == published.MainFile).Sha256;
            Console.WriteLine($"{id} {version}: published before{(same ? "" : ". ::notice::It is built differently now. If its code has changed, raise its version.")}");
            foreach (var file in published.Files.Where(f => f.Name != published.MainFile && IsOwn(f.Name)))
                if (VersionOf(Path.Combine(folder, file.Name)) is var now && now > file.Number) Console.WriteLine($"::notice::{id} {version} was published with {file.Name} {file.Number}, and there is {now} now. Raise its version to bring that one.");
            continue;
        }

        // The DLL and everything that it uses, directly or not.
        List<string> needed = [];
        void Add(string file)
        {
            if (needed.Contains(file)) return;
            needed.Add(file);
            using var reader = new PEReader(File.OpenRead(file));
            var data = reader.GetMetadataReader();
            foreach (var name in data.AssemblyReferences.Select(r => data.GetString(data.GetAssemblyReference(r).Name)))
                if (!IsPartOfApp(name) && Path.Combine(folder, name + ".dll") is var other && File.Exists(other)) Add(other);
        }
        Add(main);

        // Each version has all of its files in its own release, so it stays complete whatever happens to the others.
        var files = Directory.CreateDirectory(Path.Combine(to, $"{id}-v{version}")).FullName;
        var entries = needed.AsParallel().AsOrdered().Select(file =>
        {
            var ready = file == main ? Compress(file) : libraries.GetOrAdd(Path.GetFileName(file), _ => new(() => Library(file))).Value;
            File.WriteAllBytes(Path.Combine(files, ready.File.Load), ready.Content);
            return ready.File;
        }).ToList();

        var log = Path.Combine(Path.GetDirectoryName(project)!, "CHANGELOG.md");
        var text = File.Exists(log) ? File.ReadAllText(log).Replace("\r", "") : "";
        var notes = Regex.Match(text, $@"^## {Regex.Escape(version)}[ ]*$(.*?)(?=^## |\z)", RegexOptions.Multiline | RegexOptions.Singleline).Groups[1].Value.Trim();
        if (notes.Length == 0) throw new InvalidOperationException($"Say what is new in {id} {version} in {Path.GetRelativePath(".", log)}.");
        var type = AssemblyLoadContext.Default.LoadFromAssemblyPath(main).GetType($"Tooliko.Tools.{id}.{id}Module") ?? throw new InvalidOperationException($"{id} has no {id}Module.");
        var package = ToolStore.Describe((ToolModule)Activator.CreateInstance(type)!, id, version, entries, notes, DateTime.UtcNow);
        if (package.Tag != Path.GetFileName(files)) throw new InvalidOperationException($"The files of {package.Tag} are in the wrong folder.");
        File.WriteAllText(Path.Combine(files, "notes.md"), notes);
        packages.AddRange([package, .. all]);
        added++;
        Console.WriteLine($"{id} {version}: new, {entries.Count} files, {Format.Bytes(package.Size)}, download {Format.Bytes(entries.Sum(f => f.LoadSize))}");
    }

    // When tools bring different versions of a library, the app takes the newest. It has to be able to tell which one that is.
    foreach (var file in packages.SelectMany(p => p.Files.Select(f => (p.Tag, File: f))).GroupBy(f => (f.File.Name, f.File.Number)).Where(g => g.Key.Number > new Version() && g.Select(f => f.File.Sha256).Distinct().Count() > 1))
        throw new InvalidOperationException($"{string.Join(" and ", file.Select(f => f.Tag))} have different files as {file.Key.Name} {file.Key.Number}.");
    var list = new ToolList(DateTime.UtcNow, packages).ToBytes();
    if (ToolList.Parse(list).Packages.Count != packages.Count) throw new InvalidOperationException("The app wouldn't accept every package in this list.");
    File.WriteAllBytes(Path.Combine(to, "tools.json"), list);
    Console.WriteLine($"{added} new, {packages.Count} versions in all");
}

static System.Net.Http.HttpClient NewClient()
{
    var client = new System.Net.Http.HttpClient();
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Tooliko-Pack");
    return client;
}

// Made here, and not by others.
static bool IsOwn(string name) => name.StartsWith("Tooliko.");

static Version VersionOf(string file) => FileVersionInfo.GetVersionInfo(file) is var v ? new(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart) : new();

// The compiler gives each different code its own number. It stays the same when the code is prepared for a faster start, which depends on the version of .NET.
static Guid IdentityOf(string file)
{
    using var reader = new PEReader(File.OpenRead(file));
    var data = reader.GetMetadataReader();
    return data.GetGuid(data.GetModuleDefinition().Mvid);
}

static (byte[] Packed, byte[] Content)? Fetch(System.Net.Http.HttpClient client, string tag, ListedFile file)
{
    try
    {
        var packed = client.GetByteArrayAsync($"{AppInfo.SourcePage}/releases/download/{tag}/{file.Load}").GetAwaiter().GetResult();
        using var stream = new BrotliStream(new MemoryStream(packed), CompressionMode.Decompress);
        using var content = new MemoryStream();
        stream.CopyTo(content);
        return packed.Length == file.LoadSize && Convert.ToHexStringLower(SHA256.HashData(content.ToArray())) == file.Sha256 ? (packed, content.ToArray()) : null;
    }
    catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or InvalidDataException) { return null; }
}

static async Task FetchAsync(string listFile, string to)
{
    using var client = NewClient();
    foreach (var package in ToolList.Read(File.ReadAllBytes(listFile)).Packages.Where(p => p.Api >= ToolApi.Oldest))
    {
        var folder = Directory.CreateDirectory(Path.Combine(to, package.Tag)).FullName;
        foreach (var file in package.Files.Where(f => IsOwn(f.Name)))
        {
            var place = Path.Combine(folder, file.Name);
            await using var packed = new BrotliStream(await client.GetStreamAsync($"{AppInfo.SourcePage}/releases/download/{package.Tag}/{file.Load}"), CompressionMode.Decompress);
            await using (var target = File.Create(place)) await packed.CopyToAsync(target);
            if (HashOf(place) != file.Sha256) throw new InvalidDataException($"{file.Load} isn't the file in the list.");
        }
        Console.WriteLine($"{package.Id} {package.Version}");
    }
}

/// <summary>A file of a tool, ready to be published.</summary>
internal sealed record Packed(ListedFile File, byte[] Content);

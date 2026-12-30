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
//   check APP TOOLS          tells whether the tool DLLs in the folder TOOLS find everything they use in the app DLLs in the folder APP.
//   fetch LIST TO            downloads the tool DLLs of all versions in a published list, for checking them.
try
{
    switch (args)
    {
        case ["make", var build, var to]: Make(build, to, null); break;
        case ["make", var build, var to, var old]: Make(build, to, old); break;
        case ["check", var app, var tools]: Links.Check(app, tools); break;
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
    var known = before.SelectMany(p => p.Files.Select(f => (p.Tag, File: f))).DistinctBy(f => (f.File.Name, f.File.Sha256)).ToDictionary(f => (f.File.Name, f.File.Sha256));
    using var client = NewClient();
    Directory.CreateDirectory(to);
    AssemblyLoadContext.Default.Resolving += (context, name) =>
        Directory.GetFiles(build, name.Name + ".dll", SearchOption.AllDirectories).FirstOrDefault() is { } file ? context.LoadFromAssemblyPath(Path.GetFullPath(file)) : null;

    // The smallest size takes a minute for a new library. For trying something out, that isn't needed.
    var level = Environment.GetEnvironmentVariable("TOOLIKO_QUICK_PACK") is null ? CompressionLevel.SmallestSize : CompressionLevel.Fastest;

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
            var (name, hash, bytes) = (Path.GetFileName(file), HashOf(file), File.ReadAllBytes(file));
            if (known.TryGetValue((name, hash), out var here) && Copy(client, here.Tag, here.File, files)) return here.File;
            var load = $"{Path.GetFileNameWithoutExtension(name)}.{hash[..16]}.br";
            var target = Path.Combine(files, load);
            using (var packed = new BrotliStream(File.Create(target), level)) packed.Write(bytes);
            return new ListedFile(name, bytes.Length, hash, load, new FileInfo(target).Length);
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

    // .NET loads a DLL only once, so two tools can't bring different ones with the same name.
    foreach (var file in packages.DistinctBy(p => p.Id).SelectMany(p => p.Files.Select(f => (p.Id, File: f))).GroupBy(f => f.File.Name).Where(g => g.Select(f => f.File.Sha256).Distinct().Count() > 1))
        throw new InvalidOperationException($"{string.Join(" and ", file.Select(f => f.Id))} have different versions of {file.Key}. Update them together.");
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

// A library that an earlier version already has is taken from there. Packing the largest one again takes a minute.
static bool Copy(System.Net.Http.HttpClient client, string tag, ListedFile file, string to)
{
    try
    {
        var packed = client.GetByteArrayAsync($"{AppInfo.SourcePage}/releases/download/{tag}/{file.Load}").GetAwaiter().GetResult();
        using var content = new BrotliStream(new MemoryStream(packed), CompressionMode.Decompress);
        if (packed.Length != file.LoadSize || Convert.ToHexStringLower(SHA256.HashData(content)) != file.Sha256) return false;
        File.WriteAllBytes(Path.Combine(to, file.Load), packed);
        return true;
    }
    catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException or InvalidOperationException or InvalidDataException) { return false; }
}

static async Task FetchAsync(string listFile, string to)
{
    using var client = NewClient();
    foreach (var package in ToolList.Read(File.ReadAllBytes(listFile)).Packages.Where(p => p.Api >= ToolApi.Oldest))
    {
        var file = package.Files.First(f => f.Name == package.MainFile);
        var place = Path.Combine(Directory.CreateDirectory(Path.Combine(to, package.Tag)).FullName, file.Name);
        await using var packed = new BrotliStream(await client.GetStreamAsync($"{AppInfo.SourcePage}/releases/download/{package.Tag}/{file.Load}"), CompressionMode.Decompress);
        await using (var target = File.Create(place)) await packed.CopyToAsync(target);
        if (HashOf(place) != file.Sha256) throw new InvalidDataException($"{file.Load} isn't the file in the list.");
        Console.WriteLine($"{package.Id} {package.Version}");
    }
}

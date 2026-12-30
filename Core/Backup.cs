using System.IO;
using System.IO.Compression;
using System.Text.Json;
using static Tooliko.Core.Texts;

namespace Tooliko.Core;

/// <summary>What a backup file says about itself.</summary>
/// <param name="Tools">The packages whose things it has. Null until 0.2.19, when every app had all tools.</param>
public sealed record BackupInfo(string App, string Version, string Pc, DateTime Created, int Pages, IReadOnlyList<string>? Tools = null);

/// <summary>Saves the settings and what the tools keep to one file, and loads them again.
/// Pictures and downloads are not included. Use from the UI thread.</summary>
public sealed class Backup
{
    // "MetaApp" is what the app was called until 0.2.18. Backups still say it, so they can be used by versions before and after.
    private const string AppId = "MetaApp", InfoName = "backup.json", SettingsName = "settings.json";
    private const long MostBytes = 1L << 30;
    private readonly string path;
    private readonly Dictionary<string, byte[]> files;

    public BackupInfo Info { get; }

    private Backup(string path, BackupInfo info, Dictionary<string, byte[]> files) => (this.path, Info, this.files) = (path, info, files);

    private static string IdOf(ToolModule module) => module.GetType().Name.Replace("Module", "");

    public static async Task SaveAsync(string path)
    {
        AppSettings.Current.Save();
        var info = new BackupInfo(AppId, AppInfo.Version, Environment.MachineName, DateTime.Now, ToolModules.All.Sum(m => m.BackupCount), [.. ToolModules.All.Select(IdOf)]);
        await Task.Run(() =>
        {
            var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var module in ToolModules.All) module.AddToBackup(files);
            files[SettingsName] = File.ReadAllBytes(Path.Combine(AppInfo.DataFolder, SettingsName));
            files[InfoName] = JsonSerializer.SerializeToUtf8Bytes(info);
            // An older backup with this name is replaced only when the new one is complete.
            var temp = path + ".tmp";
            try
            {
                using (var zip = new ZipArchive(File.Create(temp), ZipArchiveMode.Create))
                    foreach (var (name, bytes) in files)
                    {
                        using var stream = zip.CreateEntry(name).Open();
                        stream.Write(bytes);
                    }
                File.Move(temp, path, overwrite: true);
            }
            catch
            {
                File.Delete(temp);
                throw;
            }
        });
    }

    /// <summary>Reads and checks a backup without changing anything.</summary>
    /// <exception cref="InvalidDataException">The file isn't a complete backup of this app.</exception>
    public static Task<Backup> OpenAsync(string path) => Task.Run(() =>
    {
        using var zip = OpenZip(path);
        if (zip.Entries.Sum(e => e.Length) > MostBytes) throw new InvalidDataException(T("The file is too large."));
        var files = new Dictionary<string, byte[]>();
        foreach (var entry in zip.Entries)
        {
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            files[entry.FullName] = memory.ToArray();
        }
        try
        {
            if (files.TryGetValue(InfoName, out var bytes) && files.ContainsKey(SettingsName)
                && JsonSerializer.Deserialize<BackupInfo>(bytes) is { App: AppId } info) return new Backup(path, info, files);
        }
        catch (JsonException) { }
        throw new InvalidDataException(T("It isn't a Tooliko backup."));
    });

    private static ZipArchive OpenZip(string path)
    {
        try { return ZipFile.OpenRead(path); }
        catch (InvalidDataException) { throw new InvalidDataException(T("It isn't a Tooliko backup, or it's damaged.")); }
    }

    /// <summary>Takes the settings, and adds the saved pages to those already here. What belongs to tools that aren't on this PC waits until they are.</summary>
    /// <returns>How many page files were added or updated.</returns>
    public async Task<int> RestoreAsync()
    {
        var settings = ReadSettings();
        var count = 0;
        foreach (var module in ToolModules.All)
        {
            count += await module.RestoreAsync(files);
            module.TakeSettings(settings);
        }
        var here = ToolModules.All.Select(IdOf).ToHashSet();
        await WaitAsync(Info.Tools is null ? null : [.. Info.Tools.Where(t => !here.Contains(t))]);
        AppSettings.Current.Use(settings);
        return count;
    }

    private AppSettings ReadSettings()
    {
        try { return JsonSerializer.Deserialize<AppSettings>(files[SettingsName]) ?? new(); }
        catch (JsonException) { throw new InvalidDataException(T("Its settings can't be read.")); }
    }

    // ---- For tools that are downloaded later

    private static string Waiting => Path.Combine(AppInfo.DataFolder, "tools", "restore.zip");
    /// <summary>The tools that already have their things, or that have none in it.</summary>
    private static string Done => Path.ChangeExtension(Waiting, ".txt");

    /// <param name="tools">Null when the backup doesn't say which tools it is for.</param>
    private Task WaitAsync(IReadOnlyList<string>? tools)
    {
        List<string> done = [.. ToolModules.All.Select(IdOf)];
        return Task.Run(() =>
        {
            File.Delete(Waiting);
            if (tools is { Count: 0 }) return;
            Directory.CreateDirectory(Path.GetDirectoryName(Waiting)!);
            File.WriteAllLines(Done, done);
            File.Copy(path, Waiting, overwrite: true);
        });
    }

    /// <summary>Gives a tool that was just downloaded what the last restored backup has for it.</summary>
    internal static async Task RestoreWaitingAsync(string id, ToolModule module)
    {
        try
        {
            if (!File.Exists(Waiting)) return;
            var done = File.Exists(Done) ? await File.ReadAllLinesAsync(Done) : [];
            if (done.Contains(id)) return;
            var backup = await OpenAsync(Waiting);
            await module.RestoreAsync(backup.files);
            module.TakeSettings(backup.ReadSettings());
            AppSettings.Current.SaveSoon();
            await File.WriteAllLinesAsync(Done, [.. done, id]);
            if (backup.Info.Tools is { } tools && tools.All(t => t == id || done.Contains(t)))
            {
                File.Delete(Waiting);
                File.Delete(Done);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { ErrorLog.Write(e, $"the backup couldn't be restored for {id}"); }
    }
}

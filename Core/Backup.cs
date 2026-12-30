using System.IO;
using System.IO.Compression;
using System.Text.Json;
using static Tooliko.Core.Texts;

namespace Tooliko.Core;

/// <summary>What a backup file says about itself.</summary>
public sealed record BackupInfo(string App, string Version, string Pc, DateTime Created, int Pages);

/// <summary>Saves the settings and the album database to one file, and loads them again.
/// Pictures and downloads are not included. Use from the UI thread.</summary>
public sealed class Backup
{
    // "MetaApp" is what the app was called until 0.2.18. Backups still say it, so they can be used by versions before and after.
    private const string AppId = "MetaApp", InfoName = "backup.json", SettingsName = "settings.json";
    private const long MostBytes = 1L << 30;
    private readonly Dictionary<string, byte[]> files;

    public BackupInfo Info { get; }

    private Backup(BackupInfo info, Dictionary<string, byte[]> files) => (Info, this.files) = (info, files);

    public static async Task SaveAsync(string path)
    {
        AppSettings.Current.Save();
        var info = new BackupInfo(AppId, AppInfo.Version, Environment.MachineName, DateTime.Now, ToolModules.All.Sum(m => m.BackupCount));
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
                && JsonSerializer.Deserialize<BackupInfo>(bytes) is { App: AppId } info) return new Backup(info, files);
        }
        catch (JsonException) { }
        throw new InvalidDataException(T("It isn't a Tooliko backup."));
    });

    private static ZipArchive OpenZip(string path)
    {
        try { return ZipFile.OpenRead(path); }
        catch (InvalidDataException) { throw new InvalidDataException(T("It isn't a Tooliko backup, or it's damaged.")); }
    }

    /// <summary>Takes the settings, and adds the saved pages to those already here.</summary>
    /// <returns>How many page files were added or updated.</returns>
    public async Task<int> RestoreAsync()
    {
        AppSettings settings;
        try { settings = JsonSerializer.Deserialize<AppSettings>(files[SettingsName]) ?? new(); }
        catch (JsonException) { throw new InvalidDataException(T("Its settings can't be read.")); }
        var count = 0;
        foreach (var module in ToolModules.All) count += await module.RestoreAsync(files);
        AppSettings.Current.Use(settings);
        return count;
    }
}

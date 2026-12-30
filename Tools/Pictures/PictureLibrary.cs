using System.IO;
using System.Text.Json;
using Tooliko.Core;

namespace Tooliko.Tools.Pictures;

/// <summary>A picture that was made, and what it was made from.</summary>
/// <param name="Sampling">Null for pictures from before the app remembered it.</param>
internal sealed record Picture(string File, string Idea, string Prompt, int Width, int Height, long Seed, double Seconds, string Model, DateTime Created, string Negative = "", Sampling? Sampling = null);

/// <summary>The pictures made so far. They are normal PNG files in a folder; the list only remembers what they were made from. Use from the UI thread.</summary>
internal static class PictureLibrary
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static List<Picture>? all;

    public static string Folder { get; } = Path.Combine(AppInfo.DataFolder, "pictures");
    private static string ListPath => Path.Combine(Folder, "pictures.json");
    public static string PathOf(Picture picture) => Path.Combine(Folder, Path.GetFileName(picture.File));

    /// <summary>The newest first.</summary>
    public static IReadOnlyList<Picture> All => all ??= Load();

    private static List<Picture> Load()
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<Picture>>(File.ReadAllText(ListPath)) ?? [];
            return [.. list.Where(p => File.Exists(PathOf(p)))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }

    public static async Task<Picture> AddAsync(byte[] png, Picture picture)
    {
        Directory.CreateDirectory(Folder);
        var name = $"{picture.Created:yyyy-MM-dd HH.mm.ss}";
        for (var i = 2; File.Exists(Path.Combine(Folder, name + ".png")); i++) name = $"{picture.Created:yyyy-MM-dd HH.mm.ss} ({i})";
        picture = picture with { File = name + ".png" };
        await File.WriteAllBytesAsync(PathOf(picture), png);
        _ = All;
        all!.Insert(0, picture);
        Save();
        return picture;
    }

    /// <summary>Moves the file to the Recycle Bin.</summary>
    public static async Task<bool> RemoveAsync(Picture picture)
    {
        var path = PathOf(picture);
        if (File.Exists(path)) await RecycleBin.MoveAsync(path, _ => { });
        if (File.Exists(path)) return false;
        _ = All;
        all!.Remove(picture);
        Save();
        return true;
    }

    private static void Save()
    {
        var temp = ListPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(all, Json));
        File.Move(temp, ListPath, overwrite: true);
    }
}

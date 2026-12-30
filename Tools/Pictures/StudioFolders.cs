using System.IO;
using System.Text.Json;
using Tooliko.Core;

namespace Tooliko.Tools.Pictures;

/// <summary>The one folder that this tool has, made to be looked at and changed in the Explorer too: a model that is put into it appears in the app.</summary>
internal static class StudioFolders
{
    public static string Root { get; private set; } = Path.Combine(AppInfo.DataFolder, "create-images");
    public static string Models => Path.Combine(Root, "models");
    public static string Texts => Path.Combine(Root, "text_encoders");
    public static string Decoders => Path.Combine(Root, "vae");
    public static string Writers => Path.Combine(Root, "prompt_writers");
    /// <summary>Only for the one addition that the app itself downloads.</summary>
    public static string Additions => Path.Combine(Root, "loras");
    public static string Programs => Path.Combine(Root, "programs");
    public static string Settings => Path.Combine(Root, "settings.json");

    public static void Create()
    {
        foreach (var folder in new[] { Models, Texts, Decoders, Writers, Programs }) Directory.CreateDirectory(folder);
    }

    /// <summary>Brings what version 0.2.9 had in "data\ai" into the folders.</summary>
    public static void Prepare(string? root = null)
    {
        if (root is not null) Root = root;
        var old = Path.Combine(Path.GetDirectoryName(Root)!, "ai");
        if (!Directory.Exists(old)) return;
        try
        {
            Create();
            foreach (var program in Directory.GetDirectories(old).Where(d => Path.GetFileName(d) is var n && (n.StartsWith("engine ") || n.StartsWith("writer ")) && !n.EndsWith(".new"))) MoveFolder(program, Programs);
            foreach (var zip in Directory.GetFiles(old, "*.zip*")) MoveFile(zip, Path.Combine(Programs, Path.GetFileName(zip)));
            var models = Path.Combine(old, "models");
            if (Directory.Exists(models)) foreach (var file in Directory.GetFiles(models)) MoveFile(file, Path.Combine(PlaceOf(file), Path.GetFileName(file)));
            MoveFile(Path.Combine(old, "installed.json"), Settings);
            // Only when nothing is left. Files of the user stay where they are.
            if (Directory.Exists(models) && !Directory.EnumerateFileSystemEntries(models).Any()) Directory.Delete(models);
            if (!Directory.EnumerateFileSystemEntries(old).Any()) Directory.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { ErrorLog.Write(e, "moving the picture models"); } // Goes on at the next start.
    }

    /// <summary>The folder for a file that the app downloaded, also when it isn't complete yet.</summary>
    public static string PlaceOf(string file)
    {
        var name = Path.GetFileName(file).ToLowerInvariant();
        return name.StartsWith("ae.") || name.Contains("vae") ? Decoders
            : name.StartsWith("huihui") ? Writers
            : name.StartsWith("casual_snapshot") ? Additions
            : name.StartsWith("qwen3") || name.StartsWith("t5") || name.StartsWith("clip_l") ? Texts : Models;
    }

    private static void MoveFile(string from, string to)
    {
        if (File.Exists(from) && !File.Exists(to)) File.Move(from, to);
    }

    private static void MoveFolder(string from, string into)
    {
        var to = Path.Combine(into, Path.GetFileName(from));
        if (!Directory.Exists(to)) Directory.Move(from, to);
    }

    /// <summary>The app is portable, so its folder can be somewhere else now. A file that isn't at its old place is looked for here.</summary>
    public static string Locate(string path)
    {
        if (path.Length == 0 || File.Exists(path)) return path;
        return new[] { Models, Texts, Decoders, Writers }.Select(f => Path.Combine(f, Path.GetFileName(path))).FirstOrDefault(File.Exists) ?? path;
    }

    /// <summary>Picture models in the folder that the app didn't download itself.</summary>
    public static IEnumerable<string> FindModels()
    {
        try
        {
            return [.. Directory.EnumerateFiles(Models, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true })
                .Where(f => ModelFile.IsModelName(f) && !Path.GetFileName(f).StartsWith("z_image_turbo-", StringComparison.OrdinalIgnoreCase)).Order()];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}

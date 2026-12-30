#if DEBUG
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Tooliko.Core;

namespace Tooliko;

/// <summary>Uses the tools straight from the folders where they were built, so nothing has to be packed or signed while developing. Not in the published app.</summary>
internal static class DevelopmentTools
{
    public static void Load()
    {
        // artifacts\bin\Tooliko\debug is beside artifacts\bin\Tooliko.Albums\debug and so on.
        var all = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", ".."));
        List<string> folders = [];
        AssemblyLoadContext.Default.Resolving += (context, name) =>
            folders.Select(f => Path.Combine(f, name.Name + ".dll")).FirstOrDefault(File.Exists) is { } file ? context.LoadFromAssemblyPath(file) : null;
        List<ToolModule> modules = [];
        // Windows also finds "Tooliko" with this pattern.
        foreach (var folder in Directory.GetDirectories(all, "Tooliko.*").Where(f => Path.GetFileName(f).StartsWith("Tooliko.")).Select(f => Path.Combine(f, "debug")))
        {
            var id = Path.GetFileName(Path.GetDirectoryName(folder)!)["Tooliko.".Length..];
            var file = Path.Combine(folder, $"Tooliko.{id}.dll");
            if (!Directory.Exists(Path.Combine(all, "..", "..", "Tools", id)) || !File.Exists(file)) continue;
            folders.Add(folder);
            var type = AssemblyLoadContext.Default.LoadFromAssemblyPath(file).GetType($"Tooliko.Tools.{id}.{id}Module", throwOnError: true)!;
            modules.Add((ToolModule)Activator.CreateInstance(type)!);
        }
        ToolStore.Main.Use([.. modules]);
    }
}
#endif

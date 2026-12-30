using System.Collections.Concurrent;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Threading;

namespace Tooliko.Core;

[JsonConverter(typeof(JsonStringEnumConverter<AppTheme>))]
public enum AppTheme { System, Light, Dark }

/// <summary>A group of the main page that the user made.</summary>
public sealed class OwnGroup
{
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "\uE8B7";
    public bool Closed { get; set; }
    /// <summary>Titles of its tools, in order. Tools that aren't on this PC now keep their place.</summary>
    public List<string> Tools { get; set; } = [];
}

public sealed class AppSettings
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static string FilePath => Path.Combine(AppInfo.DataFolder, "settings.json");

    public static AppSettings Current { get; private set; } = new();

    public AppTheme Theme { get; set; }
    /// <summary>The name of the color theme.</summary>
    public string Accent { get; set; } = "Jade";
    /// <summary>The language of the texts on screen, "en" or "vi". Null means English.</summary>
    public string? Language { get; set; }
    /// <summary>Moving waves, charts and cards.</summary>
    public bool LiveEffects { get; set; } = true;
    /// <summary>Let the screen refresh in step with videos that fill it.</summary>
    public bool MatchScreen { get; set; } = true;
    /// <summary>Show no picture on the left side, not even the one of the theme.</summary>
    public bool HideSidePicture { get; set; }
    /// <summary>Look for a newer version of the app every few hours.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>Titles of the tools at the top of the main page.</summary>
    public List<string> PinnedTools { get; set; } = [];
    /// <summary>Titles of the tools opened last, the newest first.</summary>
    public List<string> RecentTools { get; set; } = [];
    /// <summary>Titles of the tool groups that are closed on the main page.</summary>
    public HashSet<string> ClosedGroups { get; set; } = [];
    /// <summary>The groups that the user made. Null until the first time.</summary>
    public List<OwnGroup>? OwnGroups { get; set; }
    /// <summary>The main page shows these groups instead of the ones by type.</summary>
    public bool UseOwnGroups { get; set; }
    /// <summary>Where the main window was. It belongs to this PC, so a backup doesn't change it.</summary>
    public WindowPlace? MainWindow { get; set; }

    /// <summary>The options of each tool, by the name of its package. Only the tool knows what they mean.</summary>
    public Dictionary<string, JsonElement> Tools { get; set; } = [];
    /// <summary>The versions of tools that the user wants to keep, by the name of the package. The others are always the newest.</summary>
    public Dictionary<string, string> KeptVersions { get; set; } = [];
    /// <summary>What else is in the file. Until 0.2.19, the options of the tools were not separate.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Rest { get; set; }

    private readonly ConcurrentDictionary<string, object> inUse = [];

    /// <summary>The options of a tool. Always the same object, and it is saved together with everything else.</summary>
    /// <param name="tool">The name of its package, such as "Albums".</param>
    public T Of<T>(string tool) where T : class, new()
    {
        // The package that replaces an older one has a type of its own for the same options.
        if (inUse.TryGetValue(tool, out var now) && now is not T) Tools[tool] = JsonSerializer.SerializeToElement(now, now.GetType());
        return (T)inUse.AddOrUpdate(tool, _ => Read<T>(tool), (_, own) => own is T ? own : Read<T>(tool));
    }

    private T Read<T>(string tool) where T : class, new()
    {
        try
        {
            if (Tools.TryGetValue(tool, out var own)) return own.Deserialize<T>() ?? new();
            if (Rest is null) return new T();
            return (Rest.TryGetValue(tool, out var group) && group.ValueKind == JsonValueKind.Object ? group : JsonSerializer.SerializeToElement(Rest)).Deserialize<T>() ?? new();
        }
        catch (JsonException) { return new T(); } // Damaged: use the defaults.
    }

    private DispatcherTimer? saveTimer;

    /// <summary>Raised when the options were replaced by a backup.</summary>
    public static event Action? Replaced;

    /// <summary>Takes the options from another PC, except places that only make sense there. Each tool takes its own ones by itself.</summary>
    public void Use(AppSettings other)
    {
        (Theme, Accent, LiveEffects, HideSidePicture) = (other.Theme, other.Accent, other.LiveEffects, other.HideSidePicture);
        CheckForUpdates = other.CheckForUpdates;
        MatchScreen = other.MatchScreen;
        Language = other.Language ?? Language; // Older backups have none.
        ClosedGroups = other.ClosedGroups ?? [];
        PinnedTools = other.PinnedTools ?? [];
        (OwnGroups, UseOwnGroups) = (other.OwnGroups, other.UseOwnGroups);
        KeptVersions = other.KeptVersions ?? [];
        Save();
        Appearance.Apply();
        Texts.Use(Language);
        Replaced?.Invoke();
    }

    public static void Load()
    {
        try
        {
            Current = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Current = new(); // First run or unreadable file: use the defaults.
        }
    }

    /// <summary>Saves shortly after the last call, so dragging a slider doesn't write repeatedly.</summary>
    public void SaveSoon()
    {
        if (saveTimer is null)
        {
            saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            saveTimer.Tick += (_, _) => FlushSave();
        }
        saveTimer.Stop();
        saveTimer.Start();
    }

    /// <summary>Writes a save that is still waiting. A failure is ignored; the options still apply.</summary>
    public void FlushSave()
    {
        if (saveTimer is not { IsEnabled: true }) return;
        saveTimer.Stop();
        try { Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Writes to a temporary file first so a crash can't leave half a file.</summary>
    public void Save()
    {
        foreach (var (tool, options) in inUse)
        {
            Tools[tool] = JsonSerializer.SerializeToElement(options, options.GetType());
            // They have moved to the tool.
            Rest?.Remove(tool);
            foreach (var property in options.GetType().GetProperties()) Rest?.Remove(property.Name);
        }
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
        File.Move(temp, FilePath, overwrite: true);
    }
}

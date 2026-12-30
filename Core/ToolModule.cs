using System.Windows.Controls;

namespace Tooliko.Core;

/// <summary>
/// The app and its tools are updated separately, so a tool can meet a newer or older app than the one it was made with. These numbers say what fits.
/// Raise <see cref="Newest"/> when the tools get something new to use from Core, Web or the styles in App.xaml. Raise <see cref="Oldest"/> to the same number
/// when something is changed or removed that tools used before: they then have to be updated. The program in Pack checks both.
/// </summary>
public static class ToolApi
{
    public const int Newest = 2, Oldest = 1;
}

/// <summary>A type of tools. The main page shows a section and a filter for each group that has tools.</summary>
public sealed record ToolGroup(string Title, string Icon)
{
    public static readonly ToolGroup System = new("System", "\uE977");
    public static readonly ToolGroup Media = new("Images and video", "\uE8B9");
    public static readonly ToolGroup Social = new("Social", "\uE716");
    public static readonly ToolGroup Accounting = new("Accounting", "\uE8EF");

    /// <summary>These come first, in this order. A tool may also bring a group of its own.</summary>
    public static readonly IReadOnlyList<ToolGroup> Known = [System, Media, Social, Accounting];
}

/// <summary>What a tool does while another page is open. The main page shows it as a bubble with a small popup.</summary>
public sealed record RunningWork
{
    /// <summary>What it works on, such as the name of a song.</summary>
    public required string Title { get; init; }
    /// <summary>How far it is. "Paused" is added by itself.</summary>
    public string Line { get; init; } = "";
    /// <summary>From 0 to 1.</summary>
    public double Progress { get; init; }
    /// <summary>Ends the work.</summary>
    public required Action Close { get; init; }
    /// <summary>Pauses with true and goes on with false. Null when it can't be paused.</summary>
    public Func<bool, Task>? Pause { get; init; }
    public bool Paused { get; init; }
}

/// <summary>A page of the app. New options can be added here, but tools that are out already use these.</summary>
public sealed record Tool
{
    public required string Title { get; init; }
    public string Description { get; init; } = "";
    /// <summary>A Segoe Fluent Icons / Segoe MDL2 Assets character.</summary>
    public required string Icon { get; init; }
    /// <summary>Called the first time the tool opens; the view is then kept.</summary>
    public required Func<UserControl> Create { get; init; }
    /// <summary>Where the main page lists it. Without a group it is a page of the app itself.</summary>
    public ToolGroup? Group { get; init; }
    /// <summary>The view uses the whole page area and scrolls by itself.</summary>
    public bool FillsWindow { get; init; }
    /// <summary>More words that find the tool in the search.</summary>
    public string Keywords { get; init; } = "";
    /// <summary>The most width the view uses, unless it fills the window.</summary>
    public double PageWidth { get; init; } = 860;
    /// <summary>The view shows a web page in a window of its own. It gets more room, and doesn't slide into place, because that window can't follow.</summary>
    public bool IsWebPage { get; init; }
    /// <summary>Gives a live line for its card. Asked every few seconds while the main page is visible.</summary>
    public Func<Task<string>>? Status { get; init; }
    /// <summary>Tells what it does now, or null when nothing is running. Asked every second while the main page is visible.</summary>
    public Func<Task<RunningWork?>>? Work { get; init; }
}

/// <summary>What a tool package offers to the app. Each has one, named after the package, and everything except the tools is optional.</summary>
public abstract class ToolModule
{
    /// <summary>The cards on the main page.</summary>
    public abstract IReadOnlyList<Tool> Tools { get; }

    /// <summary>What the package is called when it has several tools.</summary>
    public virtual string Title => Tools[0].Title;

    /// <summary>The name of an older package whose tools this one took over, maybe together with others. The app then exchanges it for all of them.</summary>
    public virtual string? Replaces => null;

    /// <summary>Vietnamese texts by their English text.</summary>
    public virtual IReadOnlyDictionary<string, string> Vietnamese => new Dictionary<string, string>();

    /// <summary>Why the app shouldn't restart now, or null when nothing is running.</summary>
    public virtual string? Busy => null;

    /// <summary>The numbers of other processes that this tool runs now. The sidebar counts them as part of the app. Called on the UI thread.</summary>
    public virtual IEnumerable<int> Processes => [];

    /// <summary>A card for the settings page, or null. When several tools bring the same one, it is shown once.</summary>
    public virtual UserControl? CreateSettings() => null;

    /// <summary>Writes what isn't saved yet, because the app closes.</summary>
    public virtual void Save() { }

    /// <summary>Closes its own windows and programs, because the user removes the tool.</summary>
    public virtual void Stop() { }

    /// <summary>How many things of this tool a backup is said to contain.</summary>
    public virtual int BackupCount => 0;

    /// <summary>Adds the files of this tool to a backup. Not called on the UI thread.</summary>
    public virtual void AddToBackup(IDictionary<string, byte[]> files) { }

    /// <summary>Adds what a backup has to what is already here.</summary>
    /// <returns>How many things were added or updated.</returns>
    public virtual Task<int> RestoreAsync(Dictionary<string, byte[]> files) => Task.FromResult(0);

    /// <summary>Takes the options of this tool from the settings in a backup.</summary>
    public virtual void TakeSettings(AppSettings backup) { }
}

/// <summary>The tools in use. Use from the UI thread.</summary>
public static class ToolModules
{
    public static IReadOnlyList<ToolModule> All { get; private set; } = [];

    /// <summary>Raised when a tool was added or removed.</summary>
    public static event Action? Changed;

    public static void Add(params ToolModule[] modules)
    {
        foreach (var module in modules) Texts.Add(module.Vietnamese);
        All = [.. All, .. modules.Except(All)];
        Changed?.Invoke();
    }

    public static void Remove(ToolModule module)
    {
        All = [.. All.Where(m => m != module)];
        Changed?.Invoke();
    }

    public static string? Busy => All.Select(m => m.Busy).FirstOrDefault(b => b is not null);

    public static void Save()
    {
        foreach (var module in All) module.Save();
    }
}

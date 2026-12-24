using System.Windows.Controls;

namespace MetaApp.Core;

/// <summary>A type of tools. The main page shows a section and a filter for each group that has tools.</summary>
public sealed record ToolGroup(string Title, string Icon)
{
    public static readonly ToolGroup System = new("System", "\uE977");
    public static readonly ToolGroup Accounting = new("Accounting", "\uE8EF");
    public static readonly ToolGroup Media = new("Images and video", "\uE8B9");
    public static readonly ToolGroup Social = new("Social", "\uE716");
}

/// <summary>What a tool does while another page is open. The main page shows it as a bubble with a small popup.</summary>
/// <param name="Title">What it works on, such as the name of a song.</param>
/// <param name="Line">How far it is. "Paused" is added by itself.</param>
/// <param name="Progress">From 0 to 1.</param>
/// <param name="Close">Ends the work.</param>
/// <param name="Pause">Pauses with true and goes on with false. Null when it can't be paused.</param>
public sealed record RunningWork(string Title, string Line, double Progress, Action Close, Func<bool, Task>? Pause = null, bool Paused = false);

/// <param name="Icon">A Segoe Fluent Icons / Segoe MDL2 Assets character.</param>
/// <param name="Create">Called the first time the tool opens; the view is then kept.</param>
/// <param name="Group">Where the main page lists it. Without a group it is a page of the app itself.</param>
/// <param name="FillsWindow">The view uses the whole page area and scrolls by itself.</param>
/// <param name="Keywords">More words that find the tool in the search.</param>
/// <param name="PageWidth">The most width the view uses, unless it fills the window.</param>
/// <param name="IsWebPage">The view shows a web page in a window of its own. It gets more room, and doesn't slide into place, because that window can't follow.</param>
/// <param name="Work">Tells what it does now, or null when nothing is running. Asked every second while the main page is visible.</param>
/// <param name="Status">Gives a live line for its card. Asked every few seconds while the main page is visible.</param>
public sealed record Tool(
    string Title, string Description, string Icon, Func<UserControl> Create, ToolGroup? Group = null, bool FillsWindow = false, string Keywords = "",
    double PageWidth = 860, Func<Task<string>>? Status = null, bool IsWebPage = false, Func<Task<RunningWork?>>? Work = null);

/// <summary>What a tool DLL offers to the app. Each DLL has one, and everything except the tools is optional.</summary>
public abstract class ToolModule
{
    /// <summary>The cards on the main page.</summary>
    public abstract IReadOnlyList<Tool> Tools { get; }

    /// <summary>Vietnamese texts by their English text.</summary>
    public virtual IReadOnlyDictionary<string, string> Vietnamese => new Dictionary<string, string>();

    /// <summary>Why the app shouldn't restart now, or null when nothing is running.</summary>
    public virtual string? Busy => null;

    /// <summary>The numbers of other processes that this tool runs now. The sidebar counts them as part of the app. Called on the UI thread.</summary>
    public virtual IEnumerable<int> Processes => [];

    /// <summary>Writes what isn't saved yet, because the app closes.</summary>
    public virtual void Save() { }

    /// <summary>How many things of this tool a backup is said to contain.</summary>
    public virtual int BackupCount => 0;

    /// <summary>Adds the files of this tool to a backup. Not called on the UI thread.</summary>
    public virtual void AddToBackup(IDictionary<string, byte[]> files) { }

    /// <summary>Adds what a backup has to what is already here.</summary>
    /// <returns>How many things were added or updated.</returns>
    public virtual Task<int> RestoreAsync(Dictionary<string, byte[]> files) => Task.FromResult(0);
}

/// <summary>The tool DLLs in use.</summary>
public static class ToolModules
{
    public static IReadOnlyList<ToolModule> All { get; private set; } = [];

    public static void Use(params ToolModule[] modules)
    {
        All = modules;
        foreach (var module in modules) Texts.Add(module.Vietnamese);
    }

    public static string? Busy => All.Select(m => m.Busy).FirstOrDefault(b => b is not null);

    public static void Save()
    {
        foreach (var module in All) module.Save();
    }
}

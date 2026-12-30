using Tooliko.Core;

namespace Tooliko;

/// <summary>The pages of the app and the tools that are on this PC now.</summary>
public static class ToolCatalog
{
    public static Tool Home { get; } = new() { Title = "All tools", Icon = "\uE80F", Create = () => new HomeView(), FillsWindow = true };
    public static Tool Library { get; } = new() { Title = "Tool library", Icon = "\uEA86", Create = () => new LibraryView() };

    /// <summary>Always in the sidebar.</summary>
    public static IReadOnlyList<Tool> AppPages { get; } =
    [
        Library,
        new() { Title = "Settings", Icon = "\uE713", Create = () => new SettingsView() },
        new() { Title = "Help", Icon = "\uE897", Create = () => new HelpView() },
    ];

    /// <summary>Everything on the main page, by type. The order doesn't depend on what was downloaded first.</summary>
    public static IReadOnlyList<Tool> Tools { get; private set; } = [];

    /// <summary>Raised when a tool was added or removed.</summary>
    public static event Action? Changed;

    static ToolCatalog()
    {
        ToolModules.Changed += () =>
        {
            Read();
            Changed?.Invoke();
        };
        Read();
    }

    private static void Read() => Tools = [.. ToolModules.All.OrderBy(m => m.Title, StringComparer.Ordinal).SelectMany(m => m.Tools).Where(t => t.Group is not null)
        .OrderBy(t => ToolGroup.Known.ToList().IndexOf(t.Group!) is >= 0 and var at ? at : int.MaxValue).ThenBy(t => t.Group!.Title, StringComparer.Ordinal)];
}

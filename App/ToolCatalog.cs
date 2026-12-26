using MetaApp.Core;
using MetaApp.Tools.Albums;
using MetaApp.Tools.Invoices;
using MetaApp.Tools.Monitor;
using MetaApp.Tools.NhacCuaTui;
using MetaApp.Tools.Pictures;
using MetaApp.Tools.YouTube;

namespace MetaApp;

public static class ToolCatalog
{
    // To add a tool: make a project in Tools with a ToolModule, add it to MetaApp.csproj and here. For a new type, add a group in ToolModule.cs.
    private static readonly ToolModule[] Modules = [new MonitorModule(), new AlbumsModule(), new PicturesModule(), new YouTubeModule(), new NhacCuaTuiModule(), new InvoicesModule()];

    public static void Load() => ToolModules.Use(Modules);

    public static Tool Home { get; } = new("All tools", "", "\uE80F", () => new HomeView(), FillsWindow: true);

    /// <summary>Everything on the main page, in this order.</summary>
    public static IReadOnlyList<Tool> Tools { get; } = [.. Modules.SelectMany(m => m.Tools)];

    /// <summary>Always in the sidebar.</summary>
    public static IReadOnlyList<Tool> AppPages { get; } =
    [
        new("Settings", "Theme, color and storage", "\uE713", () => new SettingsView()),
        new("Help", "Version, shortcuts and contact", "\uE897", () => new HelpView()),
    ];

    /// <summary>Groups that have tools, in the order of their first tool.</summary>
    public static IReadOnlyList<ToolGroup> Groups { get; } = [.. Tools.Select(t => t.Group).OfType<ToolGroup>().Distinct()];

    /// <summary>The tools in the order the main page shows them.</summary>
    public static IReadOnlyList<Tool> InOrder { get; } = [.. Groups.SelectMany(g => Tools.Where(t => t.Group == g))];
}

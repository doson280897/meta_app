using System.Windows.Controls;
using MetaApp.Tools;
using MetaApp.Tools.Albums;
using MetaApp.Tools.Invoices;
using MetaApp.Tools.Monitor;

namespace MetaApp.Core;

/// <summary>A type of tools. The main page shows a section and a filter for each group that has tools.</summary>
public sealed record ToolGroup(string Title, string Icon)
{
    public static readonly ToolGroup System = new("System", "\uE977");
    public static readonly ToolGroup Accounting = new("Accounting", "\uE8EF");
    public static readonly ToolGroup Media = new("Images and video", "\uE8B9");
}

/// <param name="Icon">A Segoe Fluent Icons / Segoe MDL2 Assets character.</param>
/// <param name="Create">Called the first time the tool opens; the view is then kept.</param>
/// <param name="Group">Where the main page lists it. Without a group it is a page of the app itself.</param>
/// <param name="FillsWindow">The view uses the whole page area and scrolls by itself.</param>
/// <param name="Keywords">More words that find the tool in the search.</param>
/// <param name="PageWidth">The most width the view uses, unless it fills the window.</param>
/// <param name="Status">Gives a live line for its card. Asked every few seconds while the main page is visible.</param>
public sealed record Tool(
    string Title, string Description, string Icon, Func<UserControl> Create, ToolGroup? Group = null, bool FillsWindow = false, string Keywords = "",
    double PageWidth = 860, Func<Task<string>>? Status = null);

public static class ToolCatalog
{
    public static Tool Home { get; } = new("All tools", "", "\uE80F", () => new HomeView(), FillsWindow: true);

    // To add a tool: create a UserControl in Tools and add one line here. For a new type, add a group above.
    /// <summary>Everything on the main page, in this order.</summary>
    public static IReadOnlyList<Tool> Tools { get; } =
    [
        new("System Monitor", "CPU, memory, GPU, disk and network", "\uE9D9", () => new MonitorView(), ToolGroup.System, Keywords: "RAM hardware PC performance",
            PageWidth: 1240, Status: QuickStatus.ReadAsync),
        new("Albums", "View and download image albums from web pages", "\uE8B9", () => new AlbumsView(), ToolGroup.Media, FillsWindow: true, Keywords: "pictures photos gallery video",
            Status: () => Task.FromResult(AlbumLibrary.Summary())),
        new("Rename Invoices", "Name XML, HTML and PDF invoices by date and number", "\uE8AC", () => new RenameView(), ToolGroup.Accounting, FillsWindow: true,
            Keywords: "hóa đơn hoa don đổi tên doi ten accountant ke toan kế toán"),
        new("Invoices to Excel", "Check XML invoices and add them up in Excel", "\uE9F9", () => new ReportView(), ToolGroup.Accounting, FillsWindow: true,
            Keywords: "hóa đơn hoa don xuất xuat bảng kê bang ke accountant ke toan kế toán VAT thuế thue"),
    ];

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

using MetaApp.Core;

namespace MetaApp.Tools.Monitor;

public sealed class MonitorModule : ToolModule
{
    public override IReadOnlyList<Tool> Tools { get; } =
    [
        new("System Monitor", "CPU, memory, GPU, disk and network", "\uE9D9", () => new MonitorView(), ToolGroup.System, Keywords: "RAM VRAM graphics card đồ họa do hoa hardware PC performance",
            PageWidth: 1240, Status: QuickStatus.ReadAsync),
    ];

    public override IReadOnlyDictionary<string, string> Vietnamese => Monitor.Vietnamese.Texts;
}

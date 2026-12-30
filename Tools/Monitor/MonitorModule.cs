using Tooliko.Core;

namespace Tooliko.Tools.Monitor;

public sealed class MonitorModule : ToolModule
{
    public override IReadOnlyList<Tool> Tools { get; } =
    [
        new()
        {
            Title = "System Monitor", Description = "CPU, memory, GPU, disk and network", Icon = "\uE9D9", Group = ToolGroup.System, PageWidth = 1240,
            Keywords = "RAM VRAM graphics card đồ họa do hoa hardware PC performance", Create = () => new MonitorView(), Status = QuickStatus.ReadAsync,
        },
    ];

    public override IReadOnlyDictionary<string, string> Vietnamese => Monitor.Vietnamese.Texts;

    public override void Stop() => FloatingMonitor.CloseIfOpen();

    public override void TakeSettings(AppSettings backup) => MonitorSettings.Current.Take(backup.Of<MonitorSettings>("Monitor"));
}

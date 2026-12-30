namespace Tooliko.Core;

/// <summary>What programs use of the graphics card, from the counters that Task Manager uses too.</summary>
public static class GpuUsage
{
    public const string EngineCounter = @"\GPU Engine(*)\Utilization Percentage", ProcessMemoryCounter = @"\GPU Process Memory(*)\Dedicated Usage",
        AdapterMemoryCounter = @"\GPU Adapter Memory(*)\Dedicated Usage";

    private static readonly Lock Gate = new();
    private static PdhQuery? query;
    private static nint engines, memory;

    /// <summary>Use of the graphics card and its memory by these processes. Null means that this PC doesn't tell. The first call has no percentage yet.</summary>
    public static Task<(double? Percent, double? Memory)> ReadAsync(IReadOnlySet<int> processes) => Task.Run<(double?, double?)>(() =>
    {
        // Windows takes a moment for it, so it isn't done on the UI thread.
        lock (Gate)
        {
            if (query is null)
            {
                query = new PdhQuery();
                (engines, memory) = (query.Add(EngineCounter), query.Add(ProcessMemoryCounter));
            }
            query.Collect();
            var all = PdhQuery.ReadAll(memory);
            return (engines == 0 ? null : Busiest(PdhQuery.ReadAll(engines).Where(e => processes.Contains(ProcessOf(e.Name)))) ?? 0,
                all.Count == 0 ? null : all.Where(m => processes.Contains(ProcessOf(m.Name))).Sum(m => m.Value));
        }
    });

    /// <summary>
    /// A graphics card has engines for drawing, video and copying that work side by side. As in Task Manager, all programs
    /// are added up for each engine, and the busiest engine counts. Null without any engine.
    /// </summary>
    /// <param name="kind">Only engines of this kind, such as "3D" or "Video", which includes "VideoDecode".</param>
    public static double? Busiest(IEnumerable<(string Name, double Value)> uses, string kind = "")
    {
        var sums = new Dictionary<string, double>();
        foreach (var (name, value) in uses)
        {
            var start = name.IndexOf("luid_", StringComparison.Ordinal);
            if (start < 0 || kind.Length > 0 && !name.Contains("engtype_" + kind, StringComparison.OrdinalIgnoreCase)) continue;
            var engine = name[start..];
            sums[engine] = sums.GetValueOrDefault(engine) + value;
        }
        return sums.Count == 0 ? null : Math.Clamp(sums.Values.Max(), 0, 100);
    }

    /// <summary>The number in "pid_1234_luid_0x…", or -1.</summary>
    public static int ProcessOf(string name) =>
        name.StartsWith("pid_", StringComparison.Ordinal) && name.IndexOf('_', 4) is > 4 and var end && int.TryParse(name.AsSpan(4, end - 4), out var id) ? id : -1;
}

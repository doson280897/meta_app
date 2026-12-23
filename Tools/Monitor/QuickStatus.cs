using MetaApp.Core;
using static MetaApp.Core.Texts;
namespace MetaApp.Tools.Monitor;

/// <summary>Processor and memory in one line for the main page, without starting the full monitor.</summary>
public static class QuickStatus
{
    private static readonly Lock Gate = new();
    private static PdhQuery? query;
    private static nint cpu;

    public static Task<string> ReadAsync() => Task.Run(() =>
    {
        lock (Gate)
        {
            var first = query is null;
            if (query is null)
            {
                query = new PdhQuery();
                cpu = query.Add(SystemSampler.CpuCounter);
            }
            query.Collect();
            var memory = F($"Memory {Format.Percent(SystemSampler.ReadMemoryLoad())}");
            // The processor needs two readings.
            return first || PdhQuery.Read(cpu) is not { } load ? memory : $"CPU {Format.Percent(Math.Clamp(load, 0, 100))}  ·  {memory}";
        }
    });
}

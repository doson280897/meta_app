using System.Runtime.InteropServices;

namespace MetaApp.Tools.Monitor;

/// <summary>Reads Windows performance counters by their English names, on any Windows language.</summary>
internal sealed class PdhQuery : IDisposable
{
    private const uint FormatDouble = 0x200, NoCap100 = 0x8000, MoreData = 0x800007D2;
    private readonly nint query;

    public PdhQuery()
    {
        if (PdhOpenQuery(null, 0, out query) != 0) query = 0;
    }

    /// <returns>The counter, or 0 when this PC doesn't have it.</returns>
    public nint Add(string path) =>
        query != 0 && PdhAddEnglishCounter(query, path, 0, out var counter) == 0 ? counter : 0;

    public void Collect()
    {
        if (query != 0) PdhCollectQueryData(query);
    }

    public static double? Read(nint counter) =>
        counter != 0
        && PdhGetFormattedCounterValue(counter, FormatDouble | NoCap100, out _, out var value) == 0
        && value.Status <= 1
            ? value.Number
            : null;

    /// <summary>Reads every instance of a counter that was added with a wildcard.</summary>
    public static List<(string Name, double Value)> ReadAll(nint counter)
    {
        var result = new List<(string, double)>();
        if (counter == 0) return result;
        uint size = 0;
        if (PdhGetFormattedCounterArray(counter, FormatDouble, ref size, out _, 0) != MoreData) return result;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, FormatDouble, ref size, out var count, buffer) != 0) return result;
            var step = Marshal.SizeOf<Item>();
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<Item>(buffer + i * step);
                if (item.Value.Status <= 1)
                    result.Add((Marshal.PtrToStringUni(item.Name) ?? "", item.Value.Number));
            }
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Dispose()
    {
        if (query != 0) PdhCloseQuery(query);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Value { public uint Status; public double Number; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Item { public nint Name; public Value Value; }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string? source, nint userData, out nint query);
    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(nint query, string path, nint userData, out nint counter);
    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(nint counter, uint format, out uint type, out Value value);
    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static extern uint PdhGetFormattedCounterArray(nint counter, uint format, ref uint size, out uint count, nint items);
    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(nint query);
}

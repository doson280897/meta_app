using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Runtime.InteropServices;

namespace MetaApp.Core;

/// <summary>Measures what this app itself uses.</summary>
public sealed class AppUsage : IDisposable
{
    private readonly NetworkCounter network = new();
    private long lastTime = Stopwatch.GetTimestamp();
    private TimeSpan lastCpu = Environment.CpuUsage.TotalTime;

    /// <summary>Percent of the whole processor since the last call, as in Task Manager.</summary>
    public double ReadCpu()
    {
        var (time, cpu) = (Stopwatch.GetTimestamp(), Environment.CpuUsage.TotalTime);
        var passed = Stopwatch.GetElapsedTime(lastTime, time);
        var used = cpu - lastCpu;
        (lastTime, lastCpu) = (time, cpu);
        return passed <= TimeSpan.Zero ? 0 : Math.Clamp(100 * (used / passed) / Environment.ProcessorCount, 0, 100);
    }

    /// <summary>Bytes of memory that only this app uses, as in Task Manager.</summary>
    public static long ReadMemory()
    {
        var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
        // Older versions of Windows 10 don't know this figure.
        return GetProcessMemoryInfo(GetCurrentProcess(), ref counters, counters.Size) && counters.PrivateWorkingSet > 0
            ? (long)counters.PrivateWorkingSet : Environment.WorkingSet;
    }

    /// <summary>Bytes per second.</summary>
    public (double Down, double Up) ReadNetwork() => (network.Down, network.Up);

    public void Dispose() => network.Dispose();

    /// <summary>Listens to .NET's own count of the bytes that this app receives and sends.</summary>
    private sealed class NetworkCounter : EventListener
    {
        private readonly Lock gate = new();
        private double lastDown = -1, lastUp = -1, down, up;
        private long downTime, upTime;

        public double Down { get { lock (gate) return Fresh(downTime) ? down : 0; } }
        public double Up { get { lock (gate) return Fresh(upTime) ? up : 0; } }

        private static bool Fresh(long time) => time != 0 && Stopwatch.GetElapsedTime(time).TotalSeconds < 3;

        protected override void OnEventSourceCreated(EventSource source)
        {
            if (source.Name == "System.Net.Sockets")
                EnableEvents(source, EventLevel.LogAlways, EventKeywords.None, new Dictionary<string, string?> { ["EventCounterIntervalSec"] = "1" });
        }

        protected override void OnEventWritten(EventWrittenEventArgs e)
        {
            if (e.EventName != "EventCounters" || e.Payload is not [IDictionary<string, object?> counter, ..]) return;
            if (!counter.TryGetValue("Name", out var name) || !counter.TryGetValue("Mean", out var mean) || mean is not double total) return;
            lock (gate)
            {
                if (name is "bytes-received") Count(total, ref lastDown, ref downTime, ref down);
                else if (name is "bytes-sent") Count(total, ref lastUp, ref upTime, ref up);
            }
        }

        private static void Count(double total, ref double last, ref long time, ref double rate)
        {
            var now = Stopwatch.GetTimestamp();
            if (last >= 0) rate = Math.Max(0, total - last) / Math.Max(0.1, Stopwatch.GetElapsedTime(time, now).TotalSeconds);
            (last, time) = (total, now);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public uint Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, Pagefile, PeakPagefile, Private, PrivateWorkingSet;
        public ulong SharedCommit;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    private static extern bool GetProcessMemoryInfo(nint process, ref MemoryCounters counters, uint size);
}

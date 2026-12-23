using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace MetaApp.Core;

/// <summary>Measures what this app uses, together with the other processes that its tools run.</summary>
public sealed class AppUsage : IDisposable
{
    private static long toolsReceived, toolsSent;

    private readonly NetworkCounter network = new();
    private readonly Dictionary<int, Helper> helpers = [];
    private long lastTime = Stopwatch.GetTimestamp(), lastNetworkTime = Stopwatch.GetTimestamp();
    private long lastReceived = Interlocked.Read(ref toolsReceived), lastSent = Interlocked.Read(ref toolsSent);
    private TimeSpan lastCpu = Environment.CpuUsage.TotalTime;

    /// <summary>For a tool whose traffic goes through another process, such as a browser.</summary>
    public static void CountNetwork(long received, long sent)
    {
        Interlocked.Add(ref toolsReceived, received);
        Interlocked.Add(ref toolsSent, sent);
    }

    /// <summary>Reads both figures. CPU is the percent of the whole processor since the last call and memory is what only this app uses, as in Task Manager.</summary>
    /// <param name="processes">The other processes that belong to the app now.</param>
    public (double Cpu, long Memory) Read(IEnumerable<int> processes)
    {
        var (time, cpu) = (Stopwatch.GetTimestamp(), Environment.CpuUsage.TotalTime);
        var passed = Stopwatch.GetElapsedTime(lastTime, time);
        var used = cpu - lastCpu;
        (lastTime, lastCpu) = (time, cpu);
        var memory = PrivateMemory(GetCurrentProcess());

        var now = processes.Where(id => id != Environment.ProcessId).ToHashSet();
        foreach (var id in helpers.Keys.Except(now).ToList())
        {
            helpers[id].Handle.Dispose();
            helpers.Remove(id);
        }
        foreach (var id in now)
        {
            if (!helpers.TryGetValue(id, out var helper))
            {
                // An open handle also keeps Windows from giving the number to another program.
                var handle = OpenProcess(QueryLimitedInformation, false, id);
                if (handle.IsInvalid) { handle.Dispose(); continue; }
                helpers[id] = helper = new Helper(handle);
            }
            used += helper.CpuSinceLast();
            memory += PrivateMemory(helper.Handle.DangerousGetHandle());
        }
        return (passed <= TimeSpan.Zero ? 0 : Math.Clamp(100 * (used / passed) / Environment.ProcessorCount, 0, 100), memory);
    }

    private static long PrivateMemory(nint process)
    {
        var counters = new MemoryCounters { Size = (uint)Marshal.SizeOf<MemoryCounters>() };
        if (GetProcessMemoryInfo(process, ref counters, counters.Size) && counters.PrivateWorkingSet > 0) return (long)counters.PrivateWorkingSet;
        // Older versions of Windows 10 don't know that figure.
        counters.Size = (uint)Marshal.OffsetOf<MemoryCounters>(nameof(MemoryCounters.PrivateWorkingSet));
        return GetProcessMemoryInfo(process, ref counters, counters.Size) ? (long)Math.Min(counters.WorkingSet, counters.Private) : 0;
    }

    /// <summary>Bytes per second.</summary>
    public (double Down, double Up) ReadNetwork()
    {
        var (time, received, sent) = (Stopwatch.GetTimestamp(), Interlocked.Read(ref toolsReceived), Interlocked.Read(ref toolsSent));
        var seconds = Math.Max(0.1, Stopwatch.GetElapsedTime(lastNetworkTime, time).TotalSeconds);
        var rates = (network.Down + (received - lastReceived) / seconds, network.Up + (sent - lastSent) / seconds);
        (lastNetworkTime, lastReceived, lastSent) = (time, received, sent);
        return rates;
    }

    public void Dispose()
    {
        network.Dispose();
        foreach (var helper in helpers.Values) helper.Handle.Dispose();
        helpers.Clear();
    }

    /// <summary>Another process that belongs to the app.</summary>
    private sealed class Helper(SafeProcessHandle handle)
    {
        private long last;

        public SafeProcessHandle Handle => handle;

        public TimeSpan CpuSinceLast()
        {
            if (!GetProcessTimes(handle, out _, out _, out var kernel, out var user)) return TimeSpan.Zero;
            var used = kernel + user - last;
            last = kernel + user;
            return TimeSpan.FromTicks(used);
        }
    }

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

    private const uint QueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long created, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    private static extern bool GetProcessMemoryInfo(nint process, ref MemoryCounters counters, uint size);
}

using System.IO;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using MetaApp.Core;
using Microsoft.Win32;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Monitor;

public sealed record DriveUsage(string Name, string Label, long Used, long Total);

/// <param name="Id">The Windows name, such as "0 C:" or "1 D: E:".</param>
public sealed record DiskActivity(string Id, double Active, double Read, double Write)
{
    public string Number => Id.Split(' ', 2)[0];
    public string Letters => Id.Split(' ', 2) is [_, var letters] ? letters : "";

    public string Title => Letters.Length > 0 ? F($"Disk {Number} ({Letters})") : F($"Disk {Number}");
    public string ShortTitle => Letters.Length > 0 ? Letters : F($"Disk {Number}");
}

public sealed record NetworkAdapter(string Name, string Model, long LinkSpeed, string Address);

/// <summary>One reading. A null number means this PC doesn't report it.</summary>
public sealed record Snapshot
{
    public double? Cpu { get; init; }
    public double? CpuGhz { get; init; }
    public int Processes { get; init; }
    public int Threads { get; init; }
    public double Memory { get; init; }
    public ulong MemoryUsed { get; init; }
    public ulong MemoryTotal { get; init; }
    /// <summary>Memory Windows uses to keep recent files ready.</summary>
    public ulong MemoryCached { get; init; }
    public double? Gpu { get; init; }
    /// <summary>Its engines for drawing and for videos.</summary>
    public double? Gpu3D { get; init; }
    public double? GpuVideo { get; init; }
    public double? GpuMemoryUsed { get; init; }
    /// <summary>0 when it isn't known.</summary>
    public long GpuMemoryTotal { get; init; }
    public double? GpuMemory => GpuMemoryUsed is { } used && GpuMemoryTotal > 0 ? Math.Clamp(100 * used / GpuMemoryTotal, 0, 100) : null;
    /// <summary>One entry per physical disk.</summary>
    public IReadOnlyList<DiskActivity> Disks { get; init; } = [];
    public double Download { get; init; }
    public double Upload { get; init; }
    public IReadOnlyList<NetworkAdapter> Adapters { get; init; } = [];
    public IReadOnlyList<DriveUsage> Drives { get; init; } = [];
    /// <summary>Recent readings, oldest first.</summary>
    public IReadOnlyList<Snapshot> History { get; init; } = [];
}

/// <summary>Samples the PC in the background, only while something is listening. Use from the UI thread.</summary>
public static class SystemSampler
{
    public const int HistoryLength = Sparkline.HistoryLength;
    /// <summary>The same figure as in Task Manager.</summary>
    public const string CpuCounter = @"\Processor Information(_Total)\% Processor Utility";
    private static Action<Snapshot>? listeners;
    private static CancellationTokenSource? running;

    public static void Subscribe(Action<Snapshot> listener)
    {
        listeners += listener;
        if (running is not null) return;
        running = new CancellationTokenSource();
        var token = running.Token;
        _ = Task.Run(() => Run(token), CancellationToken.None);
    }

    public static void Unsubscribe(Action<Snapshot> listener)
    {
        listeners -= listener;
        if (listeners is not null) return;
        running?.Cancel();
        running = null;
    }

    private static async Task Run(CancellationToken token)
    {
        using var reader = new Reader();
        var history = new Queue<Snapshot>();
        try
        {
            await Task.Delay(500, token); // Rates need two readings, so take the second one soon.
            while (true)
            {
                var snapshot = reader.Read();
                history.Enqueue(snapshot);
                if (history.Count > HistoryLength) history.Dequeue();
                var update = snapshot with { History = [.. history] };
                _ = Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    if (!token.IsCancellationRequested) listeners?.Invoke(update);
                });
                await Task.Delay(TimeSpan.FromSeconds(AppSettings.Current.Monitor.IntervalSeconds), token);
            }
        }
        catch (OperationCanceledException) { }
    }

    private sealed class Reader : IDisposable
    {
        private readonly PdhQuery pdh = new();
        private readonly nint cpu, cpuSpeed, gpu, gpuMemory, diskIdle, diskRead, diskWrite;
        private readonly double baseGhz;
        private readonly long gpuMemoryTotal = HardwareInfo.ReadGpus().Select(g => g.Memory).FirstOrDefault();
        private Dictionary<string, (long Down, long Up)> lastBytes = [];
        private long lastNetworkTime, lastDriveTime;
        private IReadOnlyList<DriveUsage> drives = [];

        public Reader()
        {
            cpu = pdh.Add(CpuCounter);
            if (cpu == 0) cpu = pdh.Add(@"\Processor Information(_Total)\% Processor Time");
            cpuSpeed = pdh.Add(@"\Processor Information(_Total)\% Processor Performance");
            gpu = pdh.Add(GpuUsage.EngineCounter);
            gpuMemory = pdh.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
            diskIdle = pdh.Add(@"\PhysicalDisk(*)\% Idle Time");
            diskRead = pdh.Add(@"\PhysicalDisk(*)\Disk Read Bytes/sec");
            diskWrite = pdh.Add(@"\PhysicalDisk(*)\Disk Write Bytes/sec");
            baseGhz = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", 0) is int mhz
                ? mhz / 1000.0 : 0;
            pdh.Collect();
            ReadNetwork();
        }

        public Snapshot Read()
        {
            pdh.Collect();
            var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            GlobalMemoryStatusEx(ref memory);
            var system = new PerformanceInfo { Size = (uint)Marshal.SizeOf<PerformanceInfo>() };
            GetPerformanceInfo(ref system, system.Size);
            var graphicsMemory = PdhQuery.ReadAll(gpuMemory);
            var engines = PdhQuery.ReadAll(gpu);
            var (down, up, adapters) = ReadNetwork();
            var now = Environment.TickCount64;
            if (lastDriveTime == 0 || now - lastDriveTime > 10_000)
            {
                drives = ReadDrives();
                lastDriveTime = now;
            }
            var speed = PdhQuery.Read(cpuSpeed);
            return new Snapshot
            {
                Cpu = Percent(PdhQuery.Read(cpu)),
                CpuGhz = speed > 0 && baseGhz > 0 ? speed / 100 * baseGhz : null,
                Processes = (int)system.Processes,
                Threads = (int)system.Threads,
                Memory = memory.Load,
                MemoryUsed = memory.Total - memory.Available,
                MemoryTotal = memory.Total,
                MemoryCached = (ulong)system.Cached * (ulong)system.PageSize,
                Gpu = GpuUsage.Busiest(engines),
                Gpu3D = GpuUsage.Busiest(engines, "3D"),
                GpuVideo = GpuUsage.Busiest(engines, "Video"),
                GpuMemoryTotal = gpuMemoryTotal,
                GpuMemoryUsed = graphicsMemory.Count > 0 ? graphicsMemory.Max(m => m.Value) : null,
                Disks = ReadDisks(),
                Download = down,
                Upload = up,
                Adapters = adapters,
                Drives = drives,
            };
        }

        private List<DiskActivity> ReadDisks()
        {
            var read = PdhQuery.ReadAll(diskRead).ToLookup(d => d.Name, d => d.Value);
            var write = PdhQuery.ReadAll(diskWrite).ToLookup(d => d.Name, d => d.Value);
            return [.. PdhQuery.ReadAll(diskIdle)
                .Where(d => d.Name != "_Total")
                .Select(d => new DiskActivity(d.Name, Math.Clamp(100 - d.Value, 0, 100),
                    read[d.Name].FirstOrDefault(), write[d.Name].FirstOrDefault()))
                .OrderBy(d => int.TryParse(d.Id.Split(' ')[0], out var number) ? number : int.MaxValue)];
        }

        /// <summary>Counts only adapters with a gateway, so virtual adapters aren't counted twice.</summary>
        private (double Down, double Up, List<NetworkAdapter> Adapters) ReadNetwork()
        {
            var bytes = new Dictionary<string, (long Down, long Up)>();
            var adapters = new List<NetworkAdapter>();
            try
            {
                foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (adapter.OperationalStatus != OperationalStatus.Up
                        || adapter.NetworkInterfaceType == NetworkInterfaceType.Loopback
                        || adapter.GetIPProperties() is not { GatewayAddresses.Count: > 0 } properties) continue;
                    var stats = adapter.GetIPStatistics();
                    bytes[adapter.Id] = (stats.BytesReceived, stats.BytesSent);
                    var address = properties.UnicastAddresses
                        .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
                    adapters.Add(new NetworkAdapter(adapter.Name, adapter.Description, adapter.Speed, address ?? ""));
                }
            }
            catch (NetworkInformationException) { } // An adapter was removed while reading.

            var now = Environment.TickCount64;
            var seconds = Math.Max(0.001, (now - lastNetworkTime) / 1000.0);
            double down = 0, up = 0;
            foreach (var (id, current) in bytes)
            {
                if (!lastBytes.TryGetValue(id, out var last)) continue;
                down += Math.Max(0, current.Down - last.Down) / seconds;
                up += Math.Max(0, current.Up - last.Up) / seconds;
            }
            lastBytes = bytes;
            lastNetworkTime = now;
            return (down, up, adapters);
        }

        private static List<DriveUsage> ReadDrives()
        {
            var result = new List<DriveUsage>();
            foreach (var drive in DriveInfo.GetDrives())
            {
                try
                {
                    if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) || !drive.IsReady) continue;
                    result.Add(new DriveUsage(drive.Name.TrimEnd('\\'), drive.VolumeLabel,
                        drive.TotalSize - drive.TotalFreeSpace, drive.TotalSize));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // Locked or removed.
            }
            return result;
        }

        private static double? Percent(double? value) => value is { } v ? Math.Clamp(v, 0, 100) : null;

        public void Dispose() => pdh.Dispose();
    }

    public static double ReadMemoryLoad()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref memory);
        return memory.Load;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PerformanceInfo
    {
        public uint Size;
        public nuint Committed, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, Cached;
        public nuint KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint Handles, Processes, Threads;
    }

    [DllImport("psapi.dll")]
    private static extern bool GetPerformanceInfo(ref PerformanceInfo info, uint size);
    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

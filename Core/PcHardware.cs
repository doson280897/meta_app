using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MetaApp.Core;

/// <summary>A graphics card. Memory is 0 when Windows doesn't tell it.</summary>
public sealed record GraphicsCard(string Name, long Memory, string Driver);

/// <summary>What this PC has to work with. Needs no admin rights.</summary>
/// <param name="Cards">The one with the most memory first.</param>
/// <param name="CardMemoryUsed">What all programs use of that memory now.</param>
/// <param name="DiskFree">On the drive of the data folder.</param>
/// <param name="HasVulkan">The driver can compute with Vulkan, on cards of every maker.</param>
public sealed record PcHardware(IReadOnlyList<GraphicsCard> Cards, long CardMemoryUsed, long Memory, long MemoryFree, long DiskFree, bool HasVulkan)
{
    public GraphicsCard? Card => Cards.FirstOrDefault();

    public static Task<PcHardware> DetectAsync() => Task.Run(() =>
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref memory);
        using var query = new PdhQuery();
        var used = query.Add(GpuUsage.AdapterMemoryCounter);
        query.Collect();
        return new PcHardware(ReadCards(), (long)PdhQuery.ReadAll(used).Select(m => m.Value).DefaultIfEmpty().Max(), (long)memory.Total, (long)memory.Available,
            new DriveInfo(Path.GetFullPath(AppInfo.DataFolder)).AvailableFreeSpace, File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll")));
    });

    public static List<GraphicsCard> ReadCards()
    {
        var result = new List<GraphicsCard>();
        var seen = new HashSet<string>();
        for (uint i = 0; ; i++)
        {
            var display = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, i, ref display, 0)) break;
            // One card appears once per screen output. Its registry key also holds the driver details.
            var key = display.Key.Replace(@"\Registry\Machine", "HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase);
            if (display.Name.Length == 0 || key.Length == 0 || !seen.Add(display.DeviceId + display.Description)) continue;
            result.Add(new GraphicsCard(display.Description, Registry.GetValue(key, "HardwareInformation.qwMemorySize", null) as long? ?? 0,
                (Registry.GetValue(key, "DriverVersion", null) as string)?.Trim() ?? ""));
        }
        return [.. result.OrderByDescending(g => g.Memory)];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong Total, Available, TotalPage, AvailablePage, TotalVirtual, AvailableVirtual, Extended;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice display, uint flags);
}

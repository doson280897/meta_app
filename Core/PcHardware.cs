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
        var memory = ReadMemory();
        using var query = new PdhQuery();
        var used = query.Add(GpuUsage.AdapterMemoryCounter);
        query.Collect();
        return new PcHardware(ReadCards(), (long)PdhQuery.ReadAll(used).Select(m => m.Value).DefaultIfEmpty().Max(), (long)memory.Total, (long)memory.Available,
            new DriveInfo(Path.GetFullPath(AppInfo.DataFolder)).AvailableFreeSpace, File.Exists(Path.Combine(Environment.SystemDirectory, "vulkan-1.dll")));
    });

    /// <summary>The memory of the PC in bytes, and how much of it is in use in percent.</summary>
    public static (uint Load, ulong Total, ulong Available) ReadMemory()
    {
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        GlobalMemoryStatusEx(ref memory);
        return (memory.Load, memory.Total, memory.Available);
    }

    /// <summary>
    /// The real cards, also when none of them draws the screen: over Remote Desktop, Windows names only the remote screen as a display.
    /// </summary>
    public static List<GraphicsCard> ReadCards()
    {
        var cards = ReadAdapters();
        if (cards.Count == 0) cards = ReadDisplays();
        return [.. cards.OrderByDescending(g => g.Memory)];
    }

    /// <summary>All cards that DirectX can use, without the ones that only exist in software.</summary>
    private static unsafe List<GraphicsCard> ReadAdapters()
    {
        const int EnumAdapters1 = 12, GetDesc1 = 10, Release = 2;
        const uint Software = 2, Microsoft = 0x1414;
        var result = new List<GraphicsCard>();
        var seen = new HashSet<(uint, uint, uint)>();
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        if (CreateDXGIFactory1(ref id, out var factory) < 0) return result;
        for (uint i = 0; ; i++)
        {
            nint adapter;
            if (((delegate* unmanaged<nint, uint, nint*, int>)Method(factory, EnumAdapters1))(factory, i, &adapter) < 0) break;
            AdapterText text;
            if (((delegate* unmanaged<nint, AdapterText*, int>)Method(adapter, GetDesc1))(adapter, &text) >= 0 && (text.Flags & Software) == 0 && text.Vendor != Microsoft
                // Remote Desktop lists the same card once more.
                && seen.Add((text.Vendor, text.Device, text.SubSystem)))
            {
                var name = new string(text.Name).Trim();
                var (memory, driver) = ReadDriver(name);
                result.Add(new GraphicsCard(name, memory > 0 ? memory : (long)text.Memory, driver));
            }
            ((delegate* unmanaged<nint, uint>)Method(adapter, Release))(adapter);
        }
        ((delegate* unmanaged<nint, uint>)Method(factory, Release))(factory);
        return result;

        static nint Method(nint item, int number) => (*(nint**)item)[number];
    }

    /// <summary>What the driver of this card has written down. DirectX tells a little less memory than the card has.</summary>
    private static (long Memory, string Driver) ReadDriver(string name)
    {
        using var drivers = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        foreach (var number in drivers?.GetSubKeyNames() ?? [])
        {
            if (!number.All(char.IsAsciiDigit)) continue;
            using var key = drivers!.OpenSubKey(number);
            if (key?.GetValue("DriverDesc") as string == name)
                return (key.GetValue("HardwareInformation.qwMemorySize") as long? ?? 0, (key.GetValue("DriverVersion") as string)?.Trim() ?? "");
        }
        return (0, "");
    }

    private static List<GraphicsCard> ReadDisplays()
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
        return result;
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

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct AdapterText
    {
        public fixed char Name[128];
        public uint Vendor, Device, SubSystem, Revision;
        public nuint Memory, SystemMemory, SharedMemory;
        public long Id;
        public uint Flags;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid id, out nint factory);
    [DllImport("kernel32.dll")]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice display, uint flags);
}

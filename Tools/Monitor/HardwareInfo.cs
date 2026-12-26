using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using MetaApp.Core;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Monitor;

/// <summary>A device's model name and its fixed details.</summary>
public sealed record Device(string Name, string Specs);

/// <summary>What's inside this PC. Needs no admin rights. Unknown details are left out.</summary>
public sealed partial class HardwareInfo
{
    private const string CpuKey = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    private const string BiosKey = @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS";

    public Device Cpu { get; } = ReadCpu();
    public Device Memory { get; } = ReadMemory();
    /// <summary>Graphics cards, the one with the most memory first.</summary>
    public IReadOnlyList<(Device Device, long Memory)> Gpus { get; } = ReadGpus();
    public string Motherboard { get; } =
        Join(" ", Text(BiosKey, "BaseBoardManufacturer"), Text(BiosKey, "BaseBoardProduct"));
    public string Bios { get; } = Join(", ", Text(BiosKey, "BIOSVersion"), Text(BiosKey, "BIOSReleaseDate"));

    private static string Text(string key, string name) => (Registry.GetValue(key, name, null) as string)?.Trim() ?? "";

    private static string Join(string separator, params string?[] parts) =>
        string.Join(separator, parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    [GeneratedRegex(@"\((R|TM|C)\)|\bCPU\b|\bProcessor\b|@.*$", RegexOptions.IgnoreCase)]
    private static partial Regex CpuNoise();
    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();

    private static string Tidy(string text) => Spaces().Replace(text, " ").Trim();

    private static Device ReadCpu()
    {
        int cores = 0;
        long cache = 0;
        uint size = 0;
        GetLogicalProcessorInformation(0, ref size);
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetLogicalProcessorInformation(buffer, ref size))
            {
                for (var at = 0; at + 32 <= size; at += 32)
                {
                    var kind = Marshal.ReadInt32(buffer, at + 8);
                    if (kind == 0) cores++;
                    if (kind == 2 && Marshal.ReadByte(buffer, at + 16) == 3) cache += (uint)Marshal.ReadInt32(buffer, at + 20);
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        var name = Tidy(CpuNoise().Replace(Text(CpuKey, "ProcessorNameString"), " "));
        var mhz = Registry.GetValue(CpuKey, "~MHz", 0) as int? ?? 0;
        return new Device(name.Length > 0 ? name : T("Unknown processor"), Join(", ",
            cores > 0 ? F($"{cores} cores") : null,
            F($"{Environment.ProcessorCount} threads"),
            mhz > 0 ? F($"{mhz / 1000.0:0.0} GHz base") : null,
            cache > 0 ? F($"{cache >> 20} MB L3 cache") : null));
    }

    /// <summary>Reads the memory sticks from the firmware's SMBIOS table (type 17 entries).</summary>
    private static Device ReadMemory()
    {
        const uint provider = 0x52534D42; // "RSMB"
        var size = GetSystemFirmwareTable(provider, 0, null, 0);
        var data = new byte[size];
        if (size == 0 || GetSystemFirmwareTable(provider, 0, data, size) != size) return new Device(T("Memory"), "");

        var slots = 0;
        var sticks = new List<(long Megabytes, string Type, int Speed, string Model)>();
        for (var at = 8; at + 4 <= data.Length;)
        {
            int kind = data[at], length = data[at + 1];
            if (length < 4 || at + length > data.Length) break;
            var next = at + length;
            var strings = new List<string>();
            while (next < data.Length && data[next] != 0)
            {
                var end = Array.IndexOf(data, (byte)0, next);
                if (end < 0) end = data.Length;
                strings.Add(Encoding.ASCII.GetString(data, next, end - next).Trim());
                next = end + 1;
            }
            next += strings.Count == 0 ? 2 : 1;

            if (kind == 17 && length >= 0x15)
            {
                slots++;
                var start = at;
                int Word(int offset) => offset + 2 <= length ? BitConverter.ToUInt16(data, start + offset) : 0;
                string String(int offset) =>
                    offset < length && data[start + offset] is var i and > 0 && i <= strings.Count ? strings[i - 1] : "";
                long megabytes = Word(0x0C);
                if (megabytes == 0x7FFF && length >= 0x20) megabytes = BitConverter.ToUInt32(data, at + 0x1C) & 0x7FFFFFFF;
                else if (megabytes == 0xFFFF) megabytes = 0;
                else if ((megabytes & 0x8000) != 0) megabytes = (megabytes & 0x7FFF) / 1024;
                if (megabytes > 0)
                {
                    var type = data[at + 0x12] switch
                    {
                        0x13 => "DDR2", 0x18 => "DDR3", 0x1A => "DDR4", 0x1B => "LPDDR", 0x1C => "LPDDR2",
                        0x1D => "LPDDR3", 0x1E => "LPDDR4", 0x22 => "DDR5", 0x23 => "LPDDR5", _ => "",
                    };
                    var maker = String(0x17);
                    if (maker.StartsWith("Unknown", StringComparison.OrdinalIgnoreCase)) maker = "";
                    sticks.Add((megabytes, type, Word(0x20) is > 0 and var set ? set : Word(0x15),
                        Join(" ", maker, String(0x1A))));
                }
            }
            at = next;
        }
        if (sticks.Count == 0) return new Device(T("Memory"), "");
        var groups = sticks.GroupBy(s => s.Megabytes).Select(g => $"{g.Count()} × {g.Key / 1024.0:0.#} GB");
        return new Device(
            Join(" ", $"{sticks.Sum(s => s.Megabytes) / 1024.0:0.#} GB", sticks[0].Type),
            Join(", ", string.Join(" + ", groups),
                sticks[0].Speed > 0 ? $"{sticks[0].Speed} MT/s" : null,
                F($"{sticks.Count} of {slots} slots used"),
                string.Join(" + ", sticks.Select(s => s.Model).Where(m => m.Length > 0).Distinct())));
    }

    public static List<(Device Device, long Memory)> ReadGpus()
    {
        var result = new List<(Device, long)>();
        var seen = new HashSet<string>();
        for (uint i = 0; ; i++)
        {
            var display = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevices(null, i, ref display, 0)) break;
            // One card appears once per screen output. Its registry key also holds the driver details.
            var key = display.Key.Replace(@"\Registry\Machine", "HKEY_LOCAL_MACHINE", StringComparison.OrdinalIgnoreCase);
            if (display.Name.Length == 0 || key.Length == 0 || !seen.Add(display.DeviceId + display.Description)) continue;
            var memory = Registry.GetValue(key, "HardwareInformation.qwMemorySize", null) as long? ?? 0;
            var driver = Text(key, "DriverVersion");
            result.Add((new Device(Tidy(CpuNoise().Replace(display.Description, " ")), Join(", ",
                memory > 0 ? F($"{Format.Bytes(memory)} video memory") : null,
                driver.Length > 0 ? F($"driver {driver}") : null)), memory));
        }
        return [.. result.OrderByDescending(g => g.Item2)];
    }

    /// <param name="number">The Windows disk number, as in "Disk 0".</param>
    public static Device ReadDisk(string number)
    {
        using var disk = CreateFile($@"\\.\PhysicalDrive{number}", 0, 3, 0, 3, 0, 0);
        if (disk.IsInvalid) return new Device(F($"Disk {number}"), "");

        var descriptor = Query(disk, 0x2D1400, new byte[12], 1024); // Storage device descriptor
        string name = "", bus = "";
        if (descriptor.Length >= 32)
        {
            string At(int offset)
            {
                var start = BitConverter.ToInt32(descriptor, offset);
                if (start <= 0 || start >= descriptor.Length) return "";
                var end = Array.IndexOf(descriptor, (byte)0, start);
                return Encoding.ASCII.GetString(descriptor, start, (end < 0 ? descriptor.Length : end) - start).Trim();
            }
            var vendor = At(12);
            name = Tidy(Join(" ", vendor is "NVMe" or "ATA" ? "" : vendor, At(16)));
            bus = BitConverter.ToInt32(descriptor, 28) switch
            {
                3 or 11 => "SATA", 7 => "USB", 8 => "RAID mode", 10 => "SAS", 12 => "SD card", 13 => "MMC",
                14 or 15 => "virtual", 17 => "NVMe", _ => "",
            };
        }
        var seek = Query(disk, 0x2D1400, [7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], 12); // Seek penalty: only on HDDs
        var kind = seek.Length >= 9 ? seek[8] != 0 ? "HDD" : "SSD" : bus == "NVMe" ? "SSD" : "";
        var geometry = Query(disk, 0x700A0, [], 256);
        return new Device(name.Length > 0 ? name : F($"Disk {number}"), Join(", ", bus == "RAID mode" ? Join(", ", kind, bus) : Join(" ", bus, kind),
            geometry.Length >= 32 ? Format.Bytes(BitConverter.ToInt64(geometry, 24)) : null));
    }

    private static byte[] Query(SafeFileHandle disk, uint code, byte[] input, int size)
    {
        var output = new byte[size];
        return DeviceIoControl(disk, code, input, input.Length, output, size, out var read, 0) ? output[..read] : [];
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

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice display, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformation(nint buffer, ref uint size);
    [DllImport("kernel32.dll")]
    private static extern uint GetSystemFirmwareTable(uint provider, uint id, byte[]? buffer, uint size);
    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, nint security, uint mode, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int read, nint overlapped);
}

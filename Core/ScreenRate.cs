using System.Runtime.InteropServices;

namespace MetaApp.Core;

/// <summary>
/// Lets the screen refresh in step with a video that fills it. At 75 Hz, a video with 60 pictures per second shows
/// every fourth one twice as long, which looks like jerking. At 60 Hz all are shown equally long.
/// </summary>
public static class ScreenRate
{
    /// <summary>A screen with its rate before any change, and the rates it can have at the same size.</summary>
    public sealed record Screen(string Name, int Before, int[] Possible);

    private static Screen? screen;
    private static int now;
    /// <summary>Switching takes about a second, so it is done beside the UI thread, one after the other.</summary>
    private static Task work = Task.CompletedTask;

    /// <summary>Chooses the rate for a video on the screen of this window. It stays until Restore or the end of the app. Use from the UI thread.</summary>
    public static void Match(nint window, double pictures)
    {
        if (screen is null)
        {
            if (Of(window) is not { } found) return;
            screen = found;
            now = found.Before;
        }
        Use(screen, Best(screen.Before, screen.Possible, pictures));
    }

    /// <summary>The screen with most of this window, or null if Windows doesn't tell, such as in a remote session.</summary>
    public static Screen? Of(nint window)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(window, Nearest), ref info) || Read(info.Name, Current) is not { } mode) return null;
        var possible = new List<int>();
        for (var i = 0; Read(info.Name, i) is { } other; i++)
            if ((other.Width, other.Height, other.Bits, other.Flags & Interlaced) == (mode.Width, mode.Height, mode.Bits, 0)) possible.Add(other.Rate);
        return new(info.Name, mode.Rate, [.. possible.Distinct()]);
    }

    public static void Restore()
    {
        if (screen is not { } used) return;
        Use(used, used.Before);
        screen = null;
    }

    /// <summary>Waits until the screen is as before. For the end of the app.</summary>
    public static void Finish()
    {
        Restore();
        work.Wait(TimeSpan.FromSeconds(4));
    }

    private static void Use(Screen on, int rate)
    {
        if (rate == now) return;
        now = rate;
        work = work.ContinueWith(_ =>
        {
            if (Read(on.Name, Current) is not { } mode || mode.Rate == rate) return;
            mode.Rate = rate;
            mode.Fields = HasSize | HasBits | HasRate;
            // Temporary: Windows doesn't save it, and takes it back when the app ends.
            ChangeDisplaySettingsEx(on.Name, ref mode, 0, Temporary, 0);
        }, TaskScheduler.Default);
    }

    /// <summary>The present rate if it fits the video, otherwise the highest one that fits. Without any, nothing changes.</summary>
    public static int Best(int before, IEnumerable<int> possible, double pictures) =>
        pictures <= 0 || Fits(before, pictures) ? before : possible.Where(r => r >= 48 && Fits(r, pictures)).DefaultIfEmpty(before).Max();

    /// <summary>Every picture is shown equally long, or every second, third… one is left out.</summary>
    private static bool Fits(int rate, double pictures)
    {
        var times = rate >= pictures ? rate / pictures : pictures / rate;
        return Math.Abs(times - Math.Round(times)) <= times * 0.004;
    }

    private static Mode? Read(string name, int number)
    {
        var mode = new Mode { Size = (short)Marshal.SizeOf<Mode>() };
        return EnumDisplaySettings(name, number, ref mode) ? mode : null;
    }

    private const int Current = -1, Interlaced = 2;
    private const uint Nearest = 2, Temporary = 4, HasBits = 0x40000, HasSize = 0x180000, HasRate = 0x400000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        private readonly Centered.Rect whole, work;
        private readonly uint flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
    }

    /// <summary>DEVMODE, with names only for what is used.</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Mode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] private readonly string device;
        private readonly short version, driver;
        public short Size;
        private readonly short extra;
        public uint Fields;
        private readonly int x, y, turned, stretched;
        private readonly short color, duplex, resolution, fonts, collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] private readonly string form;
        private readonly short inch;
        public int Bits, Width, Height, Flags, Rate;
        private readonly int a, b, c, d, e, f, g, h;
    }

    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", EntryPoint = "EnumDisplaySettingsW", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string device, int number, ref Mode mode);
    [DllImport("user32.dll", EntryPoint = "ChangeDisplaySettingsExW", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsEx(string device, ref Mode mode, nint window, uint flags, nint more);
}

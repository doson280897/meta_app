using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MetaApp.Core;

/// <summary>
/// Keeps a window in the middle of its owner while its content grows. Windows only centers it once, when it opens,
/// and later it would only grow downwards.
/// </summary>
public static class Centered
{
    /// <summary>Call it before the window is shown. After the user has moved the window, it stays where it is.</summary>
    public static void Keep(Window window)
    {
        (int X, int Y)? placed = null;
        window.Loaded += (_, _) =>
        {
            var own = new WindowInteropHelper(window).Handle;
            if (!GetWindowRect(own, out var now) || Place(now) is not { } at) return;
            placed = at;
            SetWindowPos(own, 0, at.X, at.Y, 0, 0, NoSize | NoOrder | NoActivate);
            HwndSource.FromHwnd(own)?.AddHook(Changing);
        };

        // Size and place change in one step, so nothing jumps.
        nint Changing(nint own, int message, nint wide, nint data, ref bool handled)
        {
            if (message != PositionChanging) return 0;
            var change = Marshal.PtrToStructure<Change>(data);
            if ((change.Flags & NoSize) != 0 || !GetWindowRect(own, out var now) || placed != (now.Left, now.Top)) return 0;
            if (change.Width == now.Right - now.Left && change.Height == now.Bottom - now.Top) return 0;
            if (Place(new(0, 0, change.Width, change.Height)) is not { } at) return 0;
            placed = at;
            Marshal.StructureToPtr(change with { X = at.X, Y = at.Y, Flags = change.Flags & ~NoMove }, data, false);
            return 0;
        }

        (int X, int Y)? Place(Rect size)
        {
            if (window.Owner is not { WindowState: not WindowState.Minimized } owner) return null;
            var parent = new WindowInteropHelper(owner).Handle;
            var screen = new Screen { Size = Marshal.SizeOf<Screen>() };
            return GetWindowRect(parent, out var around) && GetMonitorInfo(MonitorFromWindow(parent, Nearest), ref screen) ? Middle(size, around, screen.Work) : null;
        }
    }

    /// <summary>The middle of the owner, but on the screen. The top left corner matters most: the title is there.</summary>
    public static (int X, int Y) Middle(Rect window, Rect owner, Rect screen)
    {
        return (Fit(owner.Left + owner.Right, window.Right - window.Left, screen.Left, screen.Right), Fit(owner.Top + owner.Bottom, window.Bottom - window.Top, screen.Top, screen.Bottom));

        static int Fit(int twice, int size, int from, int to) => Math.Max(from, Math.Min((twice - size) / 2, to - size));
    }

    [StructLayout(LayoutKind.Sequential)] public record struct Rect(int Left, int Top, int Right, int Bottom);
    [StructLayout(LayoutKind.Sequential)] private struct Screen { public int Size; public Rect Whole, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] private record struct Change(nint Window, nint After, int X, int Y, int Width, int Height, uint Flags);

    private const int PositionChanging = 0x46;
    private const uint NoSize = 1, NoMove = 2, NoOrder = 4, NoActivate = 16, Nearest = 2;
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref Screen info);
}

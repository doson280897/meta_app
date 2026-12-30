using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Tooliko.Core;

/// <summary>Where a window was, in pixels. Large is the whole screen, and the rest is where it goes when it gets smaller again.</summary>
public sealed record WindowPlace(int Left, int Top, int Right, int Bottom, bool Large)
{
    /// <summary>Puts a new window there. Call it before the window is shown.</summary>
    public void Restore(Window window)
    {
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        if (Large) window.WindowState = WindowState.Maximized;
        window.SourceInitialized += (_, _) =>
        {
            var own = new WindowInteropHelper(window).Handle;
            var wanted = new Centered.Rect(Left, Top, Right, Bottom);
            // The screen it was on may be gone, or smaller now.
            var screen = new Screen { Size = Marshal.SizeOf<Screen>() };
            if (GetMonitorInfo(MonitorFromRect(ref wanted, Nearest), ref screen)) wanted = Fit(wanted, screen.Work);
            var place = new Placement { Length = Marshal.SizeOf<Placement>(), Show = Hidden, Normal = wanted };
            // Another screen can have another scale, which changes the size. The second time it is right.
            SetWindowPlacement(own, ref place);
            SetWindowPlacement(own, ref place);
        };
    }

    /// <summary>Moves it onto the screen, and makes it smaller only when it is larger than the screen.</summary>
    public static Centered.Rect Fit(Centered.Rect window, Centered.Rect screen)
    {
        var (width, height) = (Math.Min(window.Right - window.Left, screen.Right - screen.Left), Math.Min(window.Bottom - window.Top, screen.Bottom - screen.Top));
        var (left, top) = (Math.Clamp(window.Left, screen.Left, screen.Right - width), Math.Clamp(window.Top, screen.Top, screen.Bottom - height));
        return new(left, top, left + width, top + height);
    }

    public static WindowPlace? Of(Window window)
    {
        var place = new Placement { Length = Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(new WindowInteropHelper(window).Handle, ref place)) return null;
        var (at, large) = (place.Normal, place.Show == Maximized || place.Show == Minimized && (place.Flags & BackToMaximized) != 0);
        return new(at.Left, at.Top, at.Right, at.Bottom, large);
    }

    private const int Hidden = 0, Minimized = 2, Maximized = 3, BackToMaximized = 2;
    private const uint Nearest = 2;

    [StructLayout(LayoutKind.Sequential)] private struct Placement { public int Length, Flags, Show, MinX, MinY, MaxX, MaxY; public Centered.Rect Normal; }
    [StructLayout(LayoutKind.Sequential)] private struct Screen { public int Size; public Centered.Rect Whole, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(nint window, ref Placement place);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(nint window, ref Placement place);
    [DllImport("user32.dll")] private static extern nint MonitorFromRect(ref Centered.Rect rect, uint flags);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(nint monitor, ref Screen info);
}

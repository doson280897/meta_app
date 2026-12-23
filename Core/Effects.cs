using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;

namespace MetaApp.Core;

/// <summary>
/// One slow clock for everything that moves all the time. Each redraw then serves all of it, which costs far
/// less than separate animations. The clock stops while the user is in another window.
/// </summary>
public static class Effects
{
    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(66) };
    private static readonly Stopwatch Watch = new();
    private static bool windowInUse;

    /// <summary>Whether the app may move things. Follows the app's own switch and the one in Windows.</summary>
    public static bool On => AppSettings.Current.LiveEffects && SystemParameters.ClientAreaAnimation;

    /// <summary>Whether things are moving right now.</summary>
    public static bool Running => Timer.IsEnabled;

    /// <summary>Seconds of movement so far. Stands still while the clock is stopped, so nothing jumps afterwards.</summary>
    public static double Time => Watch.Elapsed.TotalSeconds;

    /// <summary>Raised about 15 times a second while things move.</summary>
    public static event Action? Frame;

    static Effects()
    {
        Timer.Tick += (_, _) => Frame?.Invoke();
        AppSettings.Replaced += Update;
    }

    public static void Follow(Window window)
    {
        void Look()
        {
            windowInUse = window.IsActive && window.WindowState != WindowState.Minimized;
            Update();
        }
        window.StateChanged += (_, _) => Look();
        window.Activated += (_, _) => Look();
        window.Deactivated += (_, _) => Look();
    }

    public static void Set(bool on)
    {
        AppSettings.Current.LiveEffects = on;
        AppSettings.Current.SaveSoon();
        Update();
    }

    private static void Update()
    {
        Timer.IsEnabled = On && windowInUse;
        if (Timer.IsEnabled) Watch.Start();
        else Watch.Stop();
    }
}

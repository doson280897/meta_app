namespace MetaApp.Core;

/// <summary>Lets a tool fill the whole screen, such as for a video. The main window does the work.</summary>
public static class FullScreen
{
    public static bool On { get; private set; }
    public static event Action? Changed;

    public static void Set(bool on)
    {
        if (On == on) return;
        On = on;
        Changed?.Invoke();
    }
}

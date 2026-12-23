using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace MetaApp.Core;

/// <param name="Light">Used for text and marks on light backgrounds.</param>
/// <param name="Dark">Used for text and marks on dark backgrounds.</param>
/// <param name="Deep">Banner gradient start. White text must stay readable on it.</param>
/// <param name="Vivid">Banner gradient end. White text must stay readable on it.</param>
public sealed record Accent(string Name, string Light, string Dark, string Deep, string Vivid);

/// <summary>Applies the chosen theme and accent color to the whole app.</summary>
public static class Appearance
{
    public static IReadOnlyList<Accent> Accents { get; } =
    [
        new("Jade", "#0B7A5F", "#45D0A5", "#0A4F40", "#0F7F63"),
        new("Cobalt", "#2457C5", "#86AEFF", "#1B3A85", "#2F66D0"),
        new("Ember", "#B4431F", "#FF9B75", "#74280F", "#BA4A24"),
        new("Plum", "#8B3A86", "#E39ADC", "#532050", "#96428F"),
        new("Graphite", "#44515E", "#A9B8C6", "#262E36", "#50606D"),
    ];

    /// <summary>Whether the app is dark right now.</summary>
    public static bool IsDark { get; private set; }
    /// <summary>Raised after the theme or color was applied.</summary>
    public static event Action? Changed;

    public static void Start()
    {
        Apply();
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
                Application.Current?.Dispatcher.BeginInvoke(Apply);
        };
    }

    public static void Apply()
    {
        var settings = AppSettings.Current;
        var app = Application.Current;
        var mode = settings.Theme switch
        {
            AppTheme.Light => ThemeMode.Light,
            AppTheme.Dark => ThemeMode.Dark,
            _ => ThemeMode.System,
        };
        if (app.ThemeMode != mode) app.ThemeMode = mode;

        var dark = IsDark = settings.Theme == AppTheme.Dark
            || (settings.Theme == AppTheme.System && WindowsUsesDarkApps());
        var accent = Accents.FirstOrDefault(a => a.Name == settings.Accent) ?? Accents[0];
        var main = Parse(dark ? accent.Dark : accent.Light);

        app.Resources["AccentBrush"] = Solid(main);
        // Built-in controls such as sliders use these names.
        foreach (var key in new[] { "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush",
            "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
            "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed" })
            app.Resources[key] = Solid(main);
        app.Resources["AccentSoftBrush"] = Solid(Color.FromArgb(dark ? (byte)0x2B : (byte)0x1C, main.R, main.G, main.B));
        app.Resources["OnAccentBrush"] = Solid(dark ? Color.FromRgb(0x10, 0x16, 0x18) : Colors.White);
        app.Resources["PictureDim"] = dark ? 0.26 : 0.06;
        app.Resources["MutedBrush"] = Solid(Parse(dark ? "#B4BCC0" : "#566064"));
        var banner = new LinearGradientBrush(Parse(accent.Deep), Parse(accent.Vivid), 20);
        banner.Freeze();
        app.Resources["BannerBrush"] = banner;
        app.Resources["BannerTextBrush"] = Solid(Parse(accent.Deep));
        Changed?.Invoke();
    }

    public static SolidColorBrush Solid(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    public static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    private static bool WindowsUsesDarkApps() =>
        Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is 0;
}

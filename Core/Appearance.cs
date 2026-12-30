using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Tooliko.Core;

/// <summary>A theme: its colors, and the picture on the left side, which is App/themes/name.jpg.</summary>
/// <param name="Name">Also kept in the settings, so it stays the same.</param>
/// <param name="Light">Used for text and marks on light backgrounds.</param>
/// <param name="Dark">Used for text and marks on dark backgrounds.</param>
/// <param name="Deep">Banner gradient start. White text must stay readable on it.</param>
/// <param name="Vivid">Banner gradient end. White text must stay readable on it.</param>
public sealed record ColorTheme(string Name, string Light, string Dark, string Deep, string Vivid);

/// <summary>Applies the chosen theme, light or dark, to the whole app.</summary>
public static class Appearance
{
    public static IReadOnlyList<ColorTheme> Themes { get; } =
    [
        new("Jade", "#0B7A5F", "#45D0A5", "#0A4F40", "#0F7F63"),
        new("Cobalt", "#2457C5", "#86AEFF", "#1B3A85", "#2F66D0"),
        new("Plum", "#8B3A86", "#E39ADC", "#532050", "#96428F"),
        new("Ember", "#B4431F", "#FF9B75", "#74280F", "#BA4A24"),
    ];

    /// <summary>The theme that is shown right now.</summary>
    public static ColorTheme Current { get; private set; } = Themes[0];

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
        var accent = Current = Themes.FirstOrDefault(t => t.Name == settings.Accent) ?? Themes[0];
        var main = Parse(dark ? accent.Dark : accent.Light);

        app.Resources["AccentBrush"] = Solid(main);
        // Built-in controls such as sliders use these names.
        foreach (var key in new[] { "AccentFillColorDefaultBrush", "AccentFillColorSecondaryBrush", "AccentFillColorTertiaryBrush",
            "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
            "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed" })
            app.Resources[key] = Solid(main);
        app.Resources["AccentSoftBrush"] = Solid(Color.FromArgb(dark ? (byte)0x2B : (byte)0x1C, main.R, main.G, main.B));
        // Colors the whole window a little, more at the top.
        var tint = new LinearGradientBrush(Color.FromArgb(dark ? (byte)0x20 : (byte)0x22, main.R, main.G, main.B), Color.FromArgb(0x0A, main.R, main.G, main.B), 90);
        tint.Freeze();
        app.Resources["WindowTintBrush"] = tint;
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

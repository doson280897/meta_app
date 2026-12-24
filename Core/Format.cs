using System.Globalization;
using static MetaApp.Core.Texts;

namespace MetaApp.Core;

public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB"];

    public static string Percent(double? value) =>
        value is { } v ? v.ToString("0", CultureInfo.InvariantCulture) + "%" : "–";

    public static string Bytes(double bytes)
    {
        var unit = 0;
        while (bytes >= 1000 && unit < Units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }
        var format = unit < 2 || bytes >= 100 ? "0" : "0.0";
        return $"{bytes.ToString(format, CultureInfo.InvariantCulture)} {Units[unit]}";
    }

    public static string Rate(double bytesPerSecond) => Bytes(bytesPerSecond) + "/s";

    public static string Duration(TimeSpan time) =>
        time.Days > 0 ? F($"{time.Days} d {time.Hours} h {time.Minutes} min")
        : time.Hours > 0 ? F($"{time.Hours} h {time.Minutes} min")
        : F($"{time.Minutes} min");

    /// <summary>A place in a video or song, such as 3:07.</summary>
    public static string Clock(double seconds) => TimeSpan.FromSeconds(seconds) is var time && time.TotalHours >= 1 ? $"{(int)time.TotalHours}:{time:mm\\:ss}" : $"{time:m\\:ss}";
}

using Tooliko.Core;

namespace Tooliko.Tools.Monitor;

/// <summary>The options of the floating system monitor.</summary>
public sealed class MonitorSettings
{
    public static MonitorSettings Current => AppSettings.Current.Of<MonitorSettings>("Monitor");

    private double opacity = 0.9;
    private int intervalSeconds = 1;

    public bool AlwaysOnTop { get; set; } = true;
    public double Opacity { get => opacity; set => opacity = Math.Clamp(value, 0.2, 1); }
    public int IntervalSeconds { get => intervalSeconds; set => intervalSeconds = Math.Clamp(value, 1, 60); }
    public double? Left { get; set; }
    public double? Top { get; set; }

    /// <summary>Takes the options from a backup, except what belongs to one PC.</summary>
    public void Take(MonitorSettings other)
    {
        (AlwaysOnTop, Opacity, IntervalSeconds) = (other.AlwaysOnTop, other.Opacity, other.IntervalSeconds);
    }
}

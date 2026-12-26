using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MetaApp.Core;

namespace MetaApp;

/// <summary>The time and what this app uses. A fixed part of the sidebar.</summary>
public partial class AppStatus : UserControl
{
    private readonly AppUsage usage = new();
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background);
    private readonly TextBlock cpu, memory, gpu, videoMemory, down, up;
    private readonly TranslateTransform downArrow, upArrow;
    private readonly Queue<double> history = new(Enumerable.Repeat(0.0, Sparkline.HistoryLength));
    private bool first = true, readingGpu;
    private double updated;

    /// <summary>How busy the app is, from 0 to 1. Raised every second.</summary>
    public event Action<double>? Measured;

    public AppStatus()
    {
        InitializeComponent();
        Effects.Frame += Slide;
        (cpu, _) = AddRow("\uE950", "App CPU");
        (memory, _) = AddRow("\uE964", "App RAM");
        (gpu, _) = AddRow("\uE7F4", "App GPU");
        (videoMemory, _) = AddRow("\uE81E", "App VRAM");
        (down, downArrow) = AddRow("\uE74B", "Download");
        (up, upArrow) = AddRow("\uE74A", "Upload");
        timer.Tick += (_, _) => Update();
        Loaded += (_, _) => Update();
        Unloaded += (_, _) => timer.Stop();
    }

    private void Update()
    {
        // Just after the next full second, so the clock never skips one.
        timer.Interval = TimeSpan.FromMilliseconds(1005 - DateTime.Now.Millisecond);
        timer.Start();
        if (Window.GetWindow(this) is not { WindowState: not WindowState.Minimized }) return;
        var now = DateTime.Now;
        Time.Text = now.ToString("T");
        Date.Text = Texts.IsVietnamese ? now.ToString("ddd, d/M", Texts.Culture) : now.ToString("ddd d MMM");
        var processes = ToolModules.All.SelectMany(m => m.Processes).Append(Environment.ProcessId).ToHashSet();
        ShowGpu(processes);
        var (used, bytes) = usage.Read(processes);
        cpu.Text = Percent(used);
        memory.Text = Format.Bytes(bytes);
        var (received, sent) = usage.ReadNetwork();
        down.Text = Format.Rate(received);
        up.Text = Format.Rate(sent);

        // The first figure includes starting the app.
        history.Enqueue(first ? 0 : used);
        history.Dequeue();
        Chart.Update([.. history], Math.Max(4, history.Max() * 1.15));
        // Networks differ a lot, so every tenfold speed adds the same: 10 KB/s is a little and 10 MB/s is a lot.
        var network = received + sent < 1000 ? 0 : (Math.Log10(received + sent) - 3) / 4;
        Measured?.Invoke(first ? 0 : Math.Max(used / 25, network));
        first = false;
        updated = Effects.Time;
        Slide();
        if (!Effects.Running) return;
        if (received >= 1000) Nudge(downArrow, 3);
        if (sent >= 1000) Nudge(upArrow, -3);
    }

    private static string Percent(double value) => value is > 0.04 and < 10 ? $"{value:0.0}%" : $"{value:0}%";

    private async void ShowGpu(HashSet<int> processes)
    {
        if (readingGpu) return;
        readingGpu = true;
        try
        {
            var (percent, bytes) = await GpuUsage.ReadAsync(processes);
            gpu.Text = percent is { } used ? Percent(used) : "–";
            videoMemory.Text = bytes is { } size ? Format.Bytes(size) : "–";
        }
        finally { readingGpu = false; }
    }

    /// <summary>The new reading slides in during the next second, so the chart never stops.</summary>
    private void Slide() => ((TranslateTransform)Chart.RenderTransform).X =
        Effects.Running ? Chart.ActualWidth / (Sparkline.HistoryLength - 1) * Math.Max(0, 1 - (Effects.Time - updated)) : 0;

    /// <summary>Moves an arrow in its direction, twice in a second.</summary>
    private static void Nudge(TranslateTransform arrow, double distance) =>
        arrow.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-distance / 2, distance, TimeSpan.FromMilliseconds(240))
        {
            AutoReverse = true, RepeatBehavior = new RepeatBehavior(2), FillBehavior = FillBehavior.Stop, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        });

    private (TextBlock Value, TranslateTransform Icon) AddRow(string symbol, string name)
    {
        var row = Rows.RowDefinitions.Count;
        Rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        TextBlock Add(string text, int column, string? style)
        {
            var block = new TextBlock { Text = text, Margin = new Thickness(0, 2, 0, 2), VerticalAlignment = VerticalAlignment.Center };
            if (style is not null) block.SetResourceReference(StyleProperty, style);
            block.FontSize = 12.5;
            Grid.SetRow(block, row);
            Grid.SetColumn(block, column);
            Rows.Children.Add(block);
            return block;
        }
        var icon = Add(symbol, 0, "Muted");
        icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        icon.FontSize = 13;
        var move = new TranslateTransform();
        icon.RenderTransform = move;
        Texts.Set(Add("", 1, "Muted"), TextBlock.TextProperty, () => Texts.T(name));
        var value = Add("–", 2, null);
        value.FontWeight = FontWeights.SemiBold;
        value.HorizontalAlignment = HorizontalAlignment.Right;
        return (value, move);
    }
}

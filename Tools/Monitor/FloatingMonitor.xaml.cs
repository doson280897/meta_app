using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.Monitor;

/// <summary>The small draggable window. At most one is open.</summary>
public partial class FloatingMonitor : Window
{
    private static FloatingMonitor? current;
    private readonly Row cpu, memory, gpu, videoMemory, down, up;
    private readonly List<Row> disks = [];
    private List<string> shownDisks = [];

    /// <summary>Raised when the window opens or closes, or its pin changes.</summary>
    public static event Action? Changed;
    public static bool IsOpen => current is not null;

    public static void Toggle()
    {
        if (current is not null)
        {
            current.Close();
            return;
        }
        current = new FloatingMonitor();
        ApplySettings();
        current.Show();
        Changed?.Invoke();
    }

    public static void CloseIfOpen() => current?.Close();

    public static void ApplySettings()
    {
        if (current is null) return;
        var settings = MonitorSettings.Current;
        current.Topmost = settings.AlwaysOnTop;
        current.Pin.IsChecked = settings.AlwaysOnTop;
        current.Back.Opacity = settings.Opacity;
    }

    private FloatingMonitor()
    {
        InitializeComponent();
        cpu = AddRow(Rows, "CPU", meter: true);
        memory = AddRow(Rows, "RAM", meter: true);
        gpu = AddRow(Rows, "GPU", meter: true);
        videoMemory = AddRow(Rows, "VRAM", meter: true);
        down = AddRow(NetworkRows, "↓ Down", meter: false);
        up = AddRow(NetworkRows, "↑ Up", meter: false);

        // Not Click: accessibility tools change the switch without clicking.
        Pin.Checked += (_, _) => SetAlwaysOnTop(true);
        Pin.Unchecked += (_, _) => SetAlwaysOnTop(false);
        Loaded += (_, _) =>
        {
            Place();
            SystemSampler.Subscribe(Update);
            Texts.Changed += NameDisks;
        };
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed) return;
            DragMove();
            (MonitorSettings.Current.Left, MonitorSettings.Current.Top) = (Left, Top);
            AppSettings.Current.SaveSoon();
        };
        Closed += (_, _) =>
        {
            SystemSampler.Unsubscribe(Update);
            Texts.Changed -= NameDisks;
            current = null;
            Changed?.Invoke();
        };
    }

    /// <summary>Restores the last position, or uses the top right corner if that is off screen.</summary>
    private void Place()
    {
        var settings = MonitorSettings.Current;
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (settings is { Left: { } left, Top: { } top }
            && screens.Contains(new Rect(left, top, ActualWidth, ActualHeight)))
        {
            (Left, Top) = (left, top);
            return;
        }
        Left = SystemParameters.WorkArea.Right - ActualWidth - 16;
        Top = SystemParameters.WorkArea.Top + 16;
    }

    /// <summary>The next reading adds the disks again, in the other language.</summary>
    private void NameDisks() => shownDisks = [];

    private void Update(Snapshot s)
    {
        cpu.Show(Format.Percent(s.Cpu), s.Cpu);
        memory.Show(Format.Percent(s.Memory), s.Memory);
        gpu.Show(Format.Percent(s.Gpu), s.Gpu);
        videoMemory.Show(s.GpuMemory is null && s.GpuMemoryUsed is { } used ? Format.Bytes(used) : Format.Percent(s.GpuMemory), s.GpuMemory);
        if (!shownDisks.SequenceEqual(s.Disks.Select(d => d.Id)))
        {
            shownDisks = [.. s.Disks.Select(d => d.Id)];
            DiskRows.Children.Clear();
            disks.Clear();
            disks.AddRange(s.Disks.Select(d => AddRow(DiskRows, d.ShortTitle, meter: true, d.Title)));
        }
        for (var i = 0; i < disks.Count; i++) disks[i].Show(Format.Percent(s.Disks[i].Active), s.Disks[i].Active);
        down.Show(Format.Rate(s.Download));
        up.Show(Format.Rate(s.Upload));
    }

    private Row AddRow(Panel rows, string name, bool meter, string? toolTip = null)
    {
        var label = new TextBlock
        {
            ToolTip = toolTip, Style = (Style)FindResource("Muted"), Width = 56,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Texts.Set(label, TextBlock.TextProperty, () => T(name));
        var value = new TextBlock
        {
            Text = "–", MinWidth = 44, TextAlignment = TextAlignment.Right, FontWeight = FontWeights.SemiBold,
            Style = (Style)FindResource("Body"), FontSize = 13,
        };
        value.SetValue(System.Windows.Documents.Typography.NumeralAlignmentProperty, FontNumeralAlignment.Tabular);
        var panel = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        DockPanel.SetDock(value, Dock.Right);
        panel.Children.Add(value);
        panel.Children.Add(label);
        ProgressBar? bar = null;
        if (meter)
        {
            bar = new ProgressBar { Style = (Style)FindResource("Meter"), VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(bar, toolTip ?? name);
        }
        panel.Children.Add(bar ?? (UIElement)new Border());
        rows.Children.Add(panel);
        return new Row(value, bar);
    }

    private void CloseClicked(object sender, RoutedEventArgs e) => Close();

    private static void SetAlwaysOnTop(bool value)
    {
        if (MonitorSettings.Current.AlwaysOnTop == value) return;
        MonitorSettings.Current.AlwaysOnTop = value;
        ApplySettings();
        Changed?.Invoke();
        AppSettings.Current.SaveSoon();
    }

    private sealed record Row(TextBlock Value, ProgressBar? Meter)
    {
        public void Show(string text, double? percent = null)
        {
            Value.Text = text;
            if (Meter is not null) Meter.Value = percent ?? 0;
        }
    }
}

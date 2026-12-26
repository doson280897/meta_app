using System.Windows;
using System.Windows.Controls;
using MetaApp.Core;
using Microsoft.Win32;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Monitor;

public partial class MonitorView : UserControl
{
    private static Task<HardwareInfo> hardwareInfo = Task.Run(() => new HardwareInfo());
    private List<string> shownDisks = [];
    private readonly List<DeviceRow> disks = [];

    public MonitorView()
    {
        InitializeComponent();
        PcName.Text = Environment.MachineName;
        WindowsVersion.Text = ReadWindowsVersion();
        ShowHardware();
        SizeChanged += (_, e) => Devices.Columns = e.NewSize.Width < 620 ? 1 : e.NewSize.Width < 1080 ? 2 : 3;

        var settings = AppSettings.Current.Monitor;
        TopSwitch.IsChecked = settings.AlwaysOnTop;
        OpacitySlider.Value = settings.Opacity * 100;
        Speed.SelectedItem = Speed.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == settings.IntervalSeconds.ToString()) ?? Speed.Items[0];

        TopSwitch.Checked += (_, _) => Change(() => settings.AlwaysOnTop = true);
        TopSwitch.Unchecked += (_, _) => Change(() => settings.AlwaysOnTop = false);
        OpacitySlider.ValueChanged += (_, e) => Change(() => settings.Opacity = e.NewValue / 100);
        Speed.SelectionChanged += (_, _) =>
            Change(() => settings.IntervalSeconds = int.Parse((string)((ComboBoxItem)Speed.SelectedItem).Tag));

        Changed += () =>
        {
            // The descriptions have words in them, so they are made again. The live lines follow with the next reading.
            hardwareInfo = Task.Run(() => new HardwareInfo());
            ShowHardware();
            shownDisks = [];
            ShowFloatingState();
        };
        Loaded += (_, _) =>
        {
            SystemSampler.Subscribe(Update);
            FloatingMonitor.Changed += ShowFloatingState;
            ShowFloatingState();
        };
        Unloaded += (_, _) =>
        {
            SystemSampler.Unsubscribe(Update);
            FloatingMonitor.Changed -= ShowFloatingState;
        };
    }

    private static void Change(Action change)
    {
        change();
        FloatingMonitor.ApplySettings();
        AppSettings.Current.SaveSoon();
    }

    private void ToggleFloating(object sender, RoutedEventArgs e) => FloatingMonitor.Toggle();

    private void ShowFloatingState()
    {
        FloatButton.Content = FloatingMonitor.IsOpen ? T("Close pop-out") : T("Pop out");
        FloatButton.ToolTip = FloatingMonitor.IsOpen ? T("Close the floating monitor") : T("Show a small floating monitor on the desktop");
        TopSwitch.IsChecked = AppSettings.Current.Monitor.AlwaysOnTop;
    }

    private async void ShowHardware()
    {
        HardwareInfo hardware;
        try { hardware = await hardwareInfo; }
        catch (Exception) { return; } // The live readings still work without the model names.
        Cpu.Describe(hardware.Cpu);
        Memory.Describe(hardware.Memory);
        if (hardware.Gpus.Count > 0)
        {
            var (device, memory) = hardware.Gpus[0];
            VideoMemory.Describe(new Device(memory > 0 ? F($"{Format.Bytes(memory)} video memory") : T("Video memory"), device.Name));
            var others = string.Join(", ", hardware.Gpus.Skip(1).Select(g => g.Device.Name));
            Gpu.Describe(others.Length > 0 ? device with { Specs = F($"{device.Specs}. Also: {others}") } : device);
        }
        Motherboard.Text = hardware.Motherboard;
        Bios.Text = hardware.Bios;
    }

    private void Update(Snapshot s)
    {
        if (Window.GetWindow(this) is not { WindowState: not WindowState.Minimized }) return;

        double[] History(Func<Snapshot, double?> pick) => [.. s.History.Select(h => pick(h) ?? 0)];

        Cpu.Update(Format.Percent(s.Cpu),
            (s.CpuGhz is { } ghz ? F($"Now {ghz:0.00} GHz, ") : "") + F($"{s.Processes} processes, {s.Threads} threads running"),
            History(h => h.Cpu));
        Memory.Update(Format.Percent(s.Memory),
            F($"{Format.Bytes(s.MemoryUsed)} in use, {Format.Bytes(s.MemoryTotal - s.MemoryUsed)} available, {Format.Bytes(s.MemoryCached)} cached"),
            History(h => h.Memory));
        Gpu.Update(Format.Percent(s.Gpu),
            s.Gpu is null ? "" : F($"3D {Format.Percent(s.Gpu3D ?? 0)}, video {Format.Percent(s.GpuVideo ?? 0)}"), History(h => h.Gpu));
        VideoMemory.Visibility = s.GpuMemoryUsed is null ? Visibility.Collapsed : Visibility.Visible;
        if (s.GpuMemoryUsed is { } used)
        {
            // Without the size of the memory, the chart shows how the use changes.
            var amounts = History(h => h.GpuMemoryUsed);
            if (s.GpuMemory is { } part) VideoMemory.Update(Format.Percent(part), F($"{Format.Bytes(used)} in use, {Format.Bytes(Math.Max(0, s.GpuMemoryTotal - used))} available"), History(h => h.GpuMemory));
            else VideoMemory.Update(Format.Bytes(used), "", amounts, Math.Max(1, amounts.Max() * 1.2));
        }
        UpdateDisks(s);

        var down = History(h => h.Download);
        var up = History(h => h.Upload);
        var adapter = s.Adapters.FirstOrDefault();
        Network.Describe(adapter is null ? new Device(T("Not connected"), "") : new Device(adapter.Model,
            string.Join(", ", new[] { adapter.Name, LinkSpeed(adapter.LinkSpeed), adapter.Address }.Where(t => t.Length > 0))));
        Network.Update($"↓ {Format.Rate(s.Download)}",
            F($"Download {Format.Rate(s.Download)}, upload {Format.Rate(s.Upload)}"),
            down, Math.Max(100_000, Math.Max(down.Max(), up.Max()) * 1.1), up);

        Uptime.Text = Format.Duration(TimeSpan.FromMilliseconds(Environment.TickCount64));
    }

    private static string LinkSpeed(long bits) => bits switch
    {
        >= 1_000_000_000 => $"{bits / 1e9:0.#} Gbps",
        > 0 => $"{bits / 1e6:0} Mbps",
        _ => "",
    };

    private void UpdateDisks(Snapshot s)
    {
        if (!shownDisks.SequenceEqual(s.Disks.Select(d => d.Id)))
        {
            shownDisks = [.. s.Disks.Select(d => d.Id)];
            foreach (var old in disks) Devices.Children.Remove(old);
            disks.Clear();
            foreach (var disk in s.Disks)
            {
                var row = new DeviceRow { Title = disk.Title, Icon = "\uEDA2" };
                row.Describe(HardwareInfo.ReadDisk(disk.Number));
                disks.Add(row);
                Devices.Children.Add(row);
            }
        }
        for (var i = 0; i < s.Disks.Count; i++)
        {
            var disk = s.Disks[i];
            var row = disks[i];
            var drives = s.Drives.Where(d => disk.Letters.Split(' ').Contains(d.Name)).ToList();
            var free = string.Join(", ", drives.Select(d =>
                (drives.Count > 1 ? $"{d.Name} " : "") + F($"{Format.Bytes(d.Total - d.Used)} free")));
            row.Update(Format.Percent(disk.Active),
                F($"Read {Format.Rate(disk.Read)}, write {Format.Rate(disk.Write)}") + (free.Length > 0 ? $", {free}" : ""),
                [.. s.History.Select(h => h.Disks.FirstOrDefault(d => d.Id == disk.Id)?.Active ?? 0)]);
            if (drives.Count > 0) row.ShowUsage(100.0 * drives.Sum(d => d.Used) / drives.Sum(d => d.Total));
        }
    }

    private static string ReadWindowsVersion()
    {
        const string key = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var version = Environment.OSVersion.Version;
        return $"Windows {(version.Build >= 22000 ? 11 : 10)} {Registry.GetValue(key, "DisplayVersion", "")} (build {version.Build})";
    }
}

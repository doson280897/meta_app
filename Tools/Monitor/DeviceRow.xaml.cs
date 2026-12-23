using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static MetaApp.Core.Texts;

namespace MetaApp.Tools.Monitor;

public partial class DeviceRow : UserControl
{
    public DeviceRow() => InitializeComponent();

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(DeviceRow),
        new PropertyMetadata("", (row, e) => ((DeviceRow)row).TitleText.Text = (string)e.NewValue));

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Icon { get => IconText.Text; set => IconText.Text = value; }

    public void Describe(Device device)
    {
        NameText.Text = device.Name;
        SpecsText.Text = device.Specs;
        // Long texts are cut to keep the cards equal.
        NameText.ToolTip = SpecsText.ToolTip = device.Specs.Length > 0 ? $"{device.Name}\n{device.Specs}" : device.Name;
    }

    public void Update(string value, string live, double[] history, double max = 100, double[]? second = null)
    {
        ValueText.Text = value;
        LiveText.Text = live;
        Chart.Update(history, max, second);
    }

    /// <summary>Shows how full a disk is.</summary>
    public void ShowUsage(double percent)
    {
        Usage.Visibility = Visibility.Visible;
        Usage.Value = percent;
        AutomationProperties.SetName(Usage, F($"{Title} space used"));
    }
}

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko;

/// <summary>The name and symbol of a group of the user.</summary>
public partial class GroupWindow : Window
{
    private GroupWindow(string title, string name, string icon)
    {
        InitializeComponent();
        Title = title;
        NameBox.Text = name;
        NameBox.TextChanged += (_, _) => SaveButton.IsEnabled = NameBox.Text.Trim().Length > 0;
        SaveButton.IsEnabled = name.Length > 0;
        foreach (var symbol in HomeGroups.Icons.Contains(icon) ? HomeGroups.Icons : [icon, .. HomeGroups.Icons.SkipLast(1)])
        {
            var choice = new RadioButton { Style = (Style)Resources["IconChoice"], Tag = symbol, IsChecked = symbol == icon };
            AutomationProperties.SetName(choice, F($"Symbol {IconList.Children.Count + 1}"));
            IconList.Children.Add(choice);
        }
        Loaded += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
    }

    /// <returns>Null when the user changed their mind.</returns>
    public static (string Name, string Icon)? Ask(Window owner, OwnGroup? group = null)
    {
        var window = new GroupWindow(group is null ? T("New group") : T("Change group"), group is null ? "" : T(group.Name), group?.Icon ?? HomeGroups.Icons[0]) { Owner = owner };
        return window.ShowDialog() == true ? (window.NameBox.Text.Trim(), (string)window.IconList.Children.Cast<RadioButton>().First(c => c.IsChecked == true).Tag) : null;
    }

    private void Save(object sender, RoutedEventArgs e) => DialogResult = true;
}

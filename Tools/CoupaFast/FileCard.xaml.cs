using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Tooliko.Tables;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.CoupaFast;

/// <summary>One of the three steps: a file that has to be opened.</summary>
public partial class FileCard : UserControl
{
    public FileCard() => InitializeComponent();

    public event Action? Open;

    internal void Show(ListKind kind, DataList? list, bool canOpen, bool isReading)
    {
        var name = DataList.NameOf(kind);
        Title.Text = name;
        Mark.Text = list is null ? $"{(int)kind + 1}" : "\uE73E";
        if (list is null) Mark.ClearValue(TextBlock.FontFamilyProperty);
        else Mark.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        Remark.Text = isReading ? T("Reading…")
            : list is null ? kind switch { ListKind.Customers => T("Coupa code and customer code"), ListKind.Coupa => T("Invoices from Coupa"), _ => T("Purchase invoices from Fast") }
            : $"{(kind == ListKind.Customers ? F($"{list.Count:N0} customers") : F($"{list.Count:N0} invoices"))}  ·  {Path.GetFileName(list.Path)}";
        Remark.ToolTip = list?.Path;
        Period.Text = list is null || isReading ? "" : list.Kind == ListKind.Customers ? F($"Saved on {Values.Day(File.GetLastWriteTime(list.Path))}") : Values.Days(list.Period);
        Period.ToolTip = kind switch { ListKind.Coupa => T("When the invoices were last changed in Coupa"), ListKind.Fast => T("When the invoices were recorded in Fast"), _ => null };
        // All three cards keep the same height.
        Period.Visibility = Period.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        // The next step stands out.
        OpenButton.SetResourceReference(StyleProperty, list is null && canOpen ? "PrimaryButton" : "SecondaryButton");
        // Once it is open, the names need the room.
        OpenButton.Content = list is null ? T("Open…") : "\uE8E5";
        if (list is null) OpenButton.ClearValue(FontFamilyProperty);
        else OpenButton.SetResourceReference(FontFamilyProperty, "IconFont");
        OpenButton.ToolTip = list is null ? null : T("Open another file");
        OpenButton.IsEnabled = canOpen && !isReading;
        Opacity = canOpen ? 1 : 0.55;
        AutomationProperties.SetName(OpenButton, $"{T("Open…")} {name}");
    }

    private void OpenPressed(object sender, RoutedEventArgs e) => Open?.Invoke();
}

using System.Windows;
using System.Windows.Controls;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.Invoices;

/// <summary>For the settings page: how many invoices are remembered, and a button to forget them.</summary>
public partial class MemoryCard : UserControl
{
    public MemoryCard()
    {
        InitializeComponent();
        InvoiceMemory.Changed += ShowMemory;
        ShowMemory();
    }

    private void ShowMemory()
    {
        var count = InvoiceMemory.Count;
        Set(MemoryText, TextBlock.TextProperty, () => count == 1 ? T("1 invoice") : F($"{count:N0} invoices"));
        ForgetButton.IsEnabled = count > 0;
    }

    private async void ForgetInvoices(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(Window.GetWindow(this)!, T("Forget which invoices were renamed and saved to Excel? The files themselves stay. You won't be told anymore when one of these invoices comes back."),
            T("Remembered invoices"), MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK) await InvoiceMemory.ForgetAsync();
    }
}

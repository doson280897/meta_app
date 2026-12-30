using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko.InvoiceFiles;

/// <summary>The part of all invoice tools where files are opened.</summary>
public partial class InvoiceSource : UserControl
{
    public InvoiceSource()
    {
        InitializeComponent();
        InvoiceSession.Changed += Update;
        Changed += Update;
        InvoiceSession.Progress += (done, all) =>
        {
            Bar.Value = all == 0 ? 0 : 100.0 * done / all;
            Headline.Text = F($"Reading {done:N0} of {all:N0} files");
        };
        SizeChanged += (_, _) => Tile.Visibility = ActualWidth < 480 ? Visibility.Collapsed : Visibility.Visible;
        Update();
    }

    /// <summary>Lets the user drop files and folders anywhere on a page.</summary>
    public static void AcceptDrops(UIElement page)
    {
        page.AllowDrop = true;
        page.PreviewDragOver += (_, e) =>
        {
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = InvoiceSession.IsLoading ? DragDropEffects.None : DragDropEffects.Copy;
            e.Handled = true;
        };
        page.PreviewDrop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths) return;
            e.Handled = true;
            await InvoiceSession.AddAsync(paths);
        };
    }

    private void Update()
    {
        var (files, loading) = (InvoiceSession.Files, InvoiceSession.IsLoading);
        Bar.Visibility = StopButton.Visibility = loading ? Visibility.Visible : Visibility.Collapsed;
        FilesButton.Visibility = FolderButton.Visibility = loading ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = !loading && files.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Bar.Value = 0;
        if (loading) Headline.Text = T("Looking for invoices…");
        else if (files.Count == 0) Headline.Text = T("Open or drop your invoices here");
        else Headline.Text = string.Join("  ·  ", files.GroupBy(f => f.Kind).OrderBy(g => g.Key).Select(g => $"{g.Count():N0} {g.Key.ToString().ToUpperInvariant()}"));
        Remark.Text = InvoiceSession.Remark.Length > 0 && !loading ? InvoiceSession.Remark
            : files.Count == 0 ? T("XML, HTML, PDF and ZIP, with all folders inside. Nothing leaves this PC.") : ToolModules.All.OfType<InvoiceModule>().Count() > 1 ? T("All invoice tools use these files.") : "";
    }

    private async void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = T("Choose a folder with invoices") };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await InvoiceSession.AddAsync([dialog.FolderName]);
    }

    private async void ChooseFiles(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = T("Choose invoices"), Filter = T("Invoices|*.xml;*.html;*.htm;*.pdf;*.zip"), Multiselect = true };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await InvoiceSession.AddAsync(dialog.FileNames);
    }

    private void ClearFiles(object sender, RoutedEventArgs e) => InvoiceSession.Clear();
    private void StopLoading(object sender, RoutedEventArgs e) => InvoiceSession.Stop();
}

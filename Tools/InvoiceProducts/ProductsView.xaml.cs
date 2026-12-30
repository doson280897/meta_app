using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tooliko.Core;
using Tooliko.InvoiceFiles;
using static Tooliko.Core.Texts;

namespace Tooliko.Tools.InvoiceProducts;

/// <summary>The products of all invoices in one list, with the details the user wants to see.</summary>
public partial class ProductsView : UserControl
{
    private readonly DispatcherTimer typing = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private static readonly CellText Cell = new();
    private List<ProductRow> rows = [];
    /// <summary>What the list shows now, and all rows that fit, also those of folded invoices.</summary>
    private ObservableCollection<ProductRow> shown = [];
    private List<ProductRow> found = [];
    private ILookup<ProductGroup, ProductRow> products = Array.Empty<ProductRow>().ToLookup(r => r.Group);
    /// <summary>Invoices that were clicked, so they aren't like the others. A search opens all, until one is clicked.</summary>
    private readonly HashSet<InvoiceFile> clicked = [], clickedInSearch = [];
    private int repeated, build;
    private Func<string> message = () => "";

    public ProductsView()
    {
        InitializeComponent();
        InvoiceSource.AcceptDrops(this);
        ShowSettings();
        typing.Tick += (_, _) => { typing.Stop(); Filter(); };
        InvoiceSession.Changed += async () => await Build();
        AppSettings.Replaced += () => { ShowSettings(); ShowRows(); };
        SizeChanged += (_, _) =>
        {
            Heading.Visibility = ActualHeight < 430 ? Visibility.Collapsed : Visibility.Visible;
            SearchBar.Width = Math.Clamp(ActualWidth - 450, 140, 420);
        };
        Products.SizeChanged += (_, _) => FitName();
        Changed += ShowRows;
        // A click on the button while the menu is open closes it, and must not open it again.
        ColumnsButton.Checked += (_, _) => { ShowChoices(); ColumnsPopup.IsOpen = true; };
        ColumnsButton.Unchecked += (_, _) => ColumnsPopup.IsOpen = false;
        _ = Build();
    }

    private void ShowSettings()
    {
        var (group, fold) = (!InvoiceSettings.Current.ProductsInOneList, InvoiceSettings.Current.ProductsFolded);
        (GroupButton.IsChecked, FoldButton.IsChecked) = (group, fold);
    }

    private async Task Build()
    {
        if (InvoiceSession.IsLoading) return;
        var (number, files) = (++build, InvoiceSession.Files);
        var made = await Task.Run(() => ProductColumns.Rows(files));
        if (number != build) return;
        (rows, repeated) = made;
        if (rows.Count == 0) CheckButton.IsChecked = false;
        ShowRows();
    }

    // ---- List

    private bool IsGrouped => GroupButton.IsChecked == true;

    private void ShowRows()
    {
        ShowColumns();
        FoldButton.Visibility = IsGrouped ? Visibility.Visible : Visibility.Collapsed;
        var doubtful = rows.Select(r => r.Group).Distinct().Count(g => !g.IsSure);
        CheckButton.Visibility = doubtful > 0 ? Visibility.Visible : Visibility.Collapsed;
        CheckButton.Content = F($"To check  {doubtful:N0}");
        if (doubtful == 0) CheckButton.IsChecked = false;
        Filter();
    }

    private string[] words = [];

    /// <summary>Makes the list that is shown. The invoices are rows of it, because groups of a DataGrid take seconds to appear.</summary>
    private void Filter()
    {
        found = [.. rows.Where(r => (CheckButton.IsChecked != true || !r.Group.IsSure) && words.All(r.Search.Contains))];
        var column = Products.Columns.FirstOrDefault(c => c.SortDirection is not null);
        var order = column is null ? null : new Order(column.SortMemberPath, column.SortDirection == ListSortDirection.Descending);
        if (order is not null) found = [.. found.Order(order)];
        products = found.Where(r => r.Product is not null).ToLookup(r => r.Group);
        shown = !IsGrouped ? [.. found] : [.. found.GroupBy(r => r.Group).OrderBy(g => g.Min(r => r.Order)).SelectMany(g =>
        {
            var heading = new ProductRow(g.Key, null, -1) { IsHeading = true, IsOpen = IsOpen(g.Key) };
            return heading.IsOpen ? products[g.Key].Prepend(heading) : [heading];
        })];
        Products.ItemsSource = shown;
        Products.Visibility = shown.Count > 0 ? Visibility.Visible : Visibility.Hidden;
        Empty.Text = shown.Count > 0 ? "" : rows.Count == 0 ? T("Open your invoices to see all their products here.") : T("Nothing found");
        SelectionMoved();
    }

    private HashSet<InvoiceFile> Clicked => words.Length > 0 ? clickedInSearch : clicked;
    private bool IsOpen(ProductGroup group) => (words.Length == 0 && FoldButton.IsChecked == true) == Clicked.Contains(group.File);

    /// <summary>Shows or hides the products of one invoice. Only their rows change, so the list doesn't move.</summary>
    private void Fold(ProductRow heading)
    {
        if (!heading.CanFold || shown.IndexOf(heading) is not (>= 0 and var at)) return;
        if (!Clicked.Remove(heading.Group.File)) Clicked.Add(heading.Group.File);
        heading.IsOpen = !heading.IsOpen;
        if (heading.IsOpen) foreach (var row in products[heading.Group]) shown.Insert(++at, row);
        else for (var last = at + products[heading.Group].Count(); last > at; last--) shown.RemoveAt(last);
    }

    private void FoldPressed(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ProductRow row) Fold(row);
    }

    private void FoldClicked(object sender, MouseButtonEventArgs e) => FoldPressed(sender, e);

    private void FoldAllChanged(object sender, RoutedEventArgs e)
    {
        clicked.Clear();
        clickedInSearch.Clear();
        // While searching, "only invoices" folds what was found.
        if (words.Length > 0 && FoldButton.IsChecked == true) clickedInSearch.UnionWith(found.Select(r => r.Group.File));
        if (InvoiceSettings.Current.ProductsFolded != (FoldButton.IsChecked == true))
        {
            InvoiceSettings.Current.ProductsFolded = FoldButton.IsChecked == true;
            AppSettings.Current.SaveSoon();
        }
        Filter();
    }

    private void SelectionMoved(object? sender = null, SelectionChangedEventArgs? e = null)
    {
        var chosen = Products.SelectedItems.Count > 1 ? Products.SelectedItems : null;
        var counted = chosen?.OfType<ProductRow>().ToList() ?? found;
        var goods = counted.Where(r => r.Product is not null).ToList();
        var sums = goods.GroupBy(r => r.Group.Invoice!.Currency).OrderBy(g => g.Key != "VND").Select(g => $"{ProductColumns.Text(g.Sum(r => ProductColumns.Amount(r.Product!)))} {g.Key}").ToList();
        var (count, invoices) = (goods.Count, counted.Select(r => r.Group).Distinct().Count());
        message = () => count == 0 ? "" : string.Join("  ·  ", new[]
        {
            chosen is null ? F($"{count:N0} products in {invoices:N0} files") : F($"{count:N0} selected"),
            string.Join(" + ", sums), chosen is null && repeated > 0 && words.Length == 0 && CheckButton.IsChecked != true ? F($"{repeated:N0} repeated files shown once") : "",
        }.Where(t => t.Length > 0));
        Message.Text = message();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Search.Text.Trim().Length == 0) clickedInSearch.Clear();
        words = Piece.Fold(Search.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        typing.Stop();
        typing.Start();
    }

    private void FilterChanged(object sender, RoutedEventArgs e) => Filter();

    private void GroupChanged(object sender, RoutedEventArgs e)
    {
        if (InvoiceSettings.Current.ProductsInOneList == !IsGrouped) return;
        InvoiceSettings.Current.ProductsInOneList = !IsGrouped;
        AppSettings.Current.SaveSoon();
        ShowRows();
    }

    private void OpenFile(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ProductRow row) Open(row.Group.File);
    }

    private void OpenRow(object sender, MouseButtonEventArgs e)
    {
        // Not for a double-click on a title or the scroll bar.
        for (var at = e.OriginalSource as DependencyObject; at is Visual; at = VisualTreeHelper.GetParent(at))
            if (at is DataGridRow { Item: ProductRow { IsHeading: false } row }) { Open(row.Group.File); return; }
    }

    private void CopyRow(object? sender, DataGridRowClipboardEventArgs e)
    {
        if (e.Item is not ProductRow { IsHeading: true, Group: var group }) return;
        for (var i = 0; i < e.ClipboardRowContent.Count; i++)
            e.ClipboardRowContent[i] = new(e.Item, e.ClipboardRowContent[i].Column, i == 0 ? $"{group.Number} · {group.Date} · {group.Seller}" : "");
    }

    private async void Open(InvoiceFile file)
    {
        try { AppInfo.Open(file.Entry is null ? file.Path : await Task.Run(() => InvoiceSession.Unpack(file))); }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidDataException or UnauthorizedAccessException) { Message.Text = F($"The file can't be opened. {error.Message}"); }
    }

    // ---- Columns

    private static List<string> Chosen => InvoiceSettings.Current.ProductColumns is { Count: > 0 } columns ? columns : [.. ProductColumns.Default];

    private void ShowColumns()
    {
        var columns = Chosen;
        // In one long list, a product needs to say which invoice it is from.
        if (!IsGrouped && !columns.Contains(ProductColumns.Number) && !columns.Contains(ProductColumns.File))
            columns = [.. new[] { ProductColumns.Number, ProductColumns.Date }.Except(columns), .. columns, .. new[] { ProductColumns.Seller }.Except(columns)];
        var sorted = Products.Columns.FirstOrDefault(c => c.SortDirection is not null);
        Products.Columns.Clear();
        foreach (var id in columns)
        {
            var isNumber = ProductColumns.IsNumber(id);
            Products.Columns.Add(new DataGridTextColumn
            {
                Header = ProductColumns.LabelOf(id), SortMemberPath = id, Binding = new Binding { Converter = Cell, ConverterParameter = id, Mode = BindingMode.OneWay },
                HeaderStyle = (Style)Resources[isNumber ? "NumberHeading" : "Heading"], ElementStyle = (Style)Resources[isNumber ? "Number" : "Text"],
                Width = ProductColumns.WidthOf(id), MinWidth = id == ProductTable.Name ? 160 : 40,
                SortDirection = sorted?.SortMemberPath == id ? sorted.SortDirection : null,
            });
        }
        FitName();
    }

    /// <summary>The name of the product gets the room that the other columns leave.</summary>
    private void FitName()
    {
        if (Products.Columns.FirstOrDefault(c => c.SortMemberPath == ProductTable.Name) is not { } name || Products.ActualWidth < 100) return;
        var others = Products.Columns.Where(c => c != name).Sum(c => c.Width.IsAbsolute ? c.Width.Value : c.ActualWidth);
        name.Width = Math.Max(160, Products.ActualWidth - others - 14); // Without the scroll bar.
    }

    private sealed class CellText : IValueConverter
    {
        public object Convert(object value, Type target, object parameter, CultureInfo culture) => value is ProductRow row ? ProductColumns.Text(row[(string)parameter]) : "";
        public object ConvertBack(object value, Type target, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    private void Use(List<string>? columns)
    {
        InvoiceSettings.Current.ProductColumns = columns is null || columns.SequenceEqual(ProductColumns.Default) ? null : columns;
        AppSettings.Current.SaveSoon();
        ShowColumns();
        OriginalButton.IsEnabled = InvoiceSettings.Current.ProductColumns is not null;
    }

    private void ShowChoices()
    {
        var others = ProductColumns.Others(rows).Union(Chosen.Except(ProductColumns.OfProduct).Except(ProductColumns.OfInvoice)).ToList();
        Fill(ProductChoices, ProductColumns.OfProduct);
        Fill(InvoiceChoices, ProductColumns.OfInvoice);
        Fill(OtherChoices, others);
        OtherTitle.Visibility = others.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        OriginalButton.IsEnabled = InvoiceSettings.Current.ProductColumns is not null;

        void Fill(Panel panel, IReadOnlyList<string> columns)
        {
            panel.Children.Clear();
            foreach (var id in columns)
            {
                var label = ProductColumns.LabelOf(id);
                var box = new CheckBox { Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = label }, IsChecked = Chosen.Contains(id), Style = (Style)Resources["Choice"] };
                System.Windows.Automation.AutomationProperties.SetName(box, label);
                box.Checked += (_, _) =>
                {
                    var chosen = Chosen.ToList();
                    if (chosen.Contains(id)) return;
                    chosen.Insert(PlaceFor(id, chosen), id);
                    Use(chosen);
                };
                box.Unchecked += (_, _) =>
                {
                    var chosen = Chosen.ToList();
                    if (chosen.Count > 1 && chosen.Remove(id)) Use(chosen);
                    else box.IsChecked = true; // An empty list would show nothing.
                };
                panel.Children.Add(box);
            }
        }
    }

    /// <summary>A new column goes behind the one it usually follows. Details of the invoice go last.</summary>
    private static int PlaceFor(string id, List<string> chosen)
    {
        var usual = ProductColumns.OfProduct;
        for (var i = Array.IndexOf(usual, id) - 1; i >= 0; i--)
            if (chosen.IndexOf(usual[i]) is >= 0 and var at) return at + 1;
        return usual.Contains(id) ? 0 : chosen.Count;
    }

    private void ColumnsClosed(object? sender, EventArgs e) => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => ColumnsButton.IsChecked = false);

    private void UseOriginal(object sender, RoutedEventArgs e)
    {
        Use(null);
        ShowChoices();
    }

    private void Reordered(object? sender, DataGridColumnEventArgs e)
    {
        var order = Products.Columns.OrderBy(c => c.DisplayIndex).Select(c => c.SortMemberPath).Where(Chosen.Contains).ToList();
        InvoiceSettings.Current.ProductColumns = order.SequenceEqual(ProductColumns.Default) ? null : order;
        AppSettings.Current.SaveSoon();
    }

    // ---- Order

    private void SortBy(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        // Up, down, and back to the order of the invoice.
        ListSortDirection? next = e.Column.SortDirection switch { null => ListSortDirection.Ascending, ListSortDirection.Ascending => ListSortDirection.Descending, _ => null };
        foreach (var column in Products.Columns) column.SortDirection = null;
        e.Column.SortDirection = next;
        Filter();
    }

    private sealed class Order(string column, bool isDown) : IComparer<ProductRow>
    {
        private readonly Dictionary<ProductRow, object?> values = [];
        public int Compare(ProductRow? a, ProductRow? b)
        {
            var (one, other) = (Value(a!), Value(b!));
            // Empty cells go last, both ways.
            var result = one is null || other is null ? (one is null ? 1 : 0) - (other is null ? 1 : 0)
                : (one is IComparable first && one.GetType() == other.GetType() && one is not string ? first.CompareTo(other) : StringComparer.CurrentCultureIgnoreCase.Compare(one.ToString(), other.ToString())) * (isDown ? -1 : 1);
            return result != 0 ? result : a!.Order.CompareTo(b!.Order);
        }
        private object? Value(ProductRow row) => values.TryGetValue(row, out var value) ? value : values[row] = row[column] is "" ? null : row[column];
    }
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Tooliko.Core;
using static Tooliko.Core.Texts;

namespace Tooliko;

/// <summary>Arranging the user's own groups with the mouse, or with menus.</summary>
public partial class HomeView
{
    private sealed record ShownGroup(HomeGroup Group, Border Card, StackPanel Rows);

    /// <summary>What the mouse holds: a tool or a whole group.</summary>
    private sealed record Held(FrameworkElement Element, Tool? Tool, OwnGroup? Group, Point From);

    /// <param name="Group">Null for a new group.</param>
    private sealed record Target(ShownGroup? Group, int Index);

    private readonly List<ShownGroup> shown = [];
    private Held? pressed, dragged;
    private Point grip;
    private Target? drop;
    private readonly DispatcherTimer scrolling = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };

    /// <summary>A press that moves takes the tool or group along. Otherwise it stays a click.</summary>
    private void LetDrag(FrameworkElement element, Tool? tool, OwnGroup? group)
    {
        element.PreviewMouseLeftButtonDown += (_, e) => pressed = new(element, tool, group, e.GetPosition(this));
        element.PreviewMouseLeftButtonUp += (_, _) => pressed = null;
        element.PreviewMouseMove += (_, e) =>
        {
            if (dragged is not null || pressed is null || pressed.Element != element || e.LeftButton != MouseButtonState.Pressed) return;
            var way = e.GetPosition(this) - pressed.From;
            if (Math.Abs(way.X) < SystemParameters.MinimumHorizontalDragDistance * 1.5 && Math.Abs(way.Y) < SystemParameters.MinimumVerticalDragDistance * 1.5) return;
            StartDrag(pressed, e.GetPosition(this));
            e.Handled = true;
        };
    }

    /// <summary>Follows the mouse for the whole page while something is held.</summary>
    private void LetDrop()
    {
        PreviewMouseMove += (_, e) => { if (dragged is not null) MoveTo(e.GetPosition(this)); };
        PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (dragged is null) return;
            e.Handled = true;
            FinishDrag();
        };
        LostMouseCapture += (_, e) => { if (e.OriginalSource == this) EndDrag(); };
        PreviewKeyDown += (_, e) =>
        {
            if (dragged is null || e.Key != Key.Escape) return;
            e.Handled = true;
            EndDrag();
        };
        scrolling.Tick += (_, _) =>
        {
            var at = Mouse.GetPosition(Body);
            var step = at.Y < 44 ? -14 : at.Y > Body.ActualHeight - 44 ? 14 : 0;
            if (step == 0 || dragged is null || drop is { Group: null }) return;
            Body.ScrollToVerticalOffset(Body.VerticalOffset + step);
            MoveTo(Mouse.GetPosition(this));
        };
    }

    private void StartDrag(Held held, Point at)
    {
        // A whole group moves as its card.
        var picture = held.Group is null ? held.Element : shown.First(s => s.Group.Own == held.Group).Card;
        var size = new Size(picture.ActualWidth, Math.Min(picture.ActualHeight, 220));
        var scale = VisualTreeHelper.GetDpi(this);
        var image = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(size.Width * scale.DpiScaleX)), Math.Max(1, (int)Math.Ceiling(size.Height * scale.DpiScaleY)), 96 * scale.DpiScaleX, 96 * scale.DpiScaleY, PixelFormats.Pbgra32);
        // The cards let the page through, so the picture gets a ground of its own.
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            var area = new Rect(new(), size);
            context.DrawRoundedRectangle((Brush)FindResource("SolidBackgroundFillColorBaseBrush"), new Pen((Brush)FindResource("AccentBrush"), 1.5), Rect.Inflate(area, -1, -1), 10, 10);
            context.DrawRectangle(new VisualBrush(picture) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = area }, null, area);
        }
        image.Render(drawing);
        (Ghost.Source, Ghost.Width, Ghost.Height) = (image, size.Width, size.Height);
        grip = held.From - (Vector)picture.TranslatePoint(new(), this);
        (dragged, pressed) = (held, null);
        picture.Opacity = 0.35;
        DropLine.Visibility = Visibility.Collapsed;
        DragLayer.Visibility = Visibility.Visible;
        NewGroupPlace.Visibility = held.Tool is null ? Visibility.Collapsed : Visibility.Visible;
        Mouse.OverrideCursor = Cursors.SizeAll;
        CaptureMouse(); // The button lets go of it, so it isn't clicked.
        scrolling.Start();
        MoveTo(at);
    }

    private Rect PlaceOf(FrameworkElement element) => new(element.TranslatePoint(new(), this), new Size(element.ActualWidth, element.ActualHeight));

    private void MoveTo(Point at)
    {
        Canvas.SetLeft(Ghost, at.X - grip.X);
        Canvas.SetTop(Ghost, at.Y - grip.Y);
        Mark(null);
        drop = Find(at);
        Mark(drop);
    }

    /// <summary>Where it would go when the mouse lets go now.</summary>
    private Target? Find(Point at)
    {
        if (dragged!.Tool is not null && PlaceOf(NewGroupPlace).Contains(at)) return new(null, 0);
        if (!PlaceOf(Body).Contains(at)) return null;
        // Beside a card counts for the nearest one.
        static double Away(Rect area, Point at) => new Vector(Math.Max(0, Math.Max(area.Left - at.X, at.X - area.Right)), Math.Max(0, Math.Max(area.Top - at.Y, at.Y - area.Bottom))).Length;
        var target = shown.Where(s => dragged.Tool is not null || s.Group.Own is not null).MinBy(s => Away(PlaceOf(s.Card), at));
        if (target is null || Away(PlaceOf(target.Card), at) > 80) return null;
        if (dragged.Tool is not null)
        {
            if (target.Group.Own is null || target.Group.Closed) return new(target, int.MaxValue);
            return new(target, RowsOf(target).Count(r => PlaceOf(r) is var row && at.Y > row.Top + row.Height / 2));
        }
        var own = shown.Where(s => s.Group.Own is not null && s.Group.Own != dragged.Group).ToList();
        if (target.Group.Own == dragged.Group) return null;
        var area = PlaceOf(target.Card);
        // With one column, groups are above each other; otherwise the next one is on the right.
        var after = Groups.ColumnDefinitions.Count == 1 ? at.Y > area.Top + area.Height / 2 : at.X > area.Left + area.Width / 2;
        return new(target, own.IndexOf(target) + (after ? 1 : 0));
    }

    /// <summary>The tools of a group without the one that is held.</summary>
    private List<FrameworkElement> RowsOf(ShownGroup group) => [.. group.Rows.Children.OfType<Grid>().Where(r => r.Children[0] != dragged!.Element)];

    private void Mark(Target? where)
    {
        if (where is null)
        {
            DropLine.Visibility = Visibility.Collapsed;
            NewGroupPlace.SetResourceReference(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");
            foreach (var group in shown) group.Card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            return;
        }
        if (where.Group is not { } target)
        {
            NewGroupPlace.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            return;
        }
        var card = PlaceOf(target.Card);
        if (dragged!.Tool is null)
        {
            // An upright or flat line beside the group that it goes next to.
            var others = shown.Where(s => s.Group.Own is not null && s.Group.Own != dragged.Group).ToList();
            var after = where.Index > others.IndexOf(target);
            if (Groups.ColumnDefinitions.Count == 1) Line(card.Left, after ? card.Bottom + 6 : card.Top - 6, card.Width, 3);
            else Line(after ? card.Right + 5 : card.Left - 8, card.Top, 3, card.Height);
            return;
        }
        target.Card.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
        var rows = RowsOf(target);
        if (target.Group.Own is null || target.Group.Closed || rows.Count == 0) return;
        var line = where.Index < rows.Count ? PlaceOf(rows[where.Index]).Top : PlaceOf(rows[^1]).Bottom;
        Line(card.Left + 14, line, card.Width - 28, 3);

        void Line(double left, double top, double width, double height)
        {
            // Not over the search when the page is scrolled.
            var body = PlaceOf(Body);
            if (top + height < body.Top || top > body.Bottom) return;
            (DropLine.Width, DropLine.Height, DropLine.Visibility) = (width, height, Visibility.Visible);
            Canvas.SetLeft(DropLine, left);
            Canvas.SetTop(DropLine, top - (height < 4 ? 1.5 : 0));
        }
    }

    private void FinishDrag()
    {
        var (held, where) = (dragged!, drop);
        EndDrag();
        if (where is null) return;
        if (held.Group is { } group) HomeGroups.Move(group, where.Index);
        else if (where.Group is null) AskNewGroup(held.Tool);
        else HomeGroups.Move(held.Tool!, where.Group.Group.Own, where.Index);
        Settle(held);
    }

    /// <summary>Shows for a moment where it went.</summary>
    private void Settle(Held held)
    {
        if (!Effects.On) return;
        UIElement? moved = held.Group is not null ? shown.FirstOrDefault(s => s.Group.Own == held.Group)?.Card
            : shown.SelectMany(s => s.Rows.Children.OfType<Grid>()).FirstOrDefault(r => (r.Children[0] as Button)?.Content is CardData card && card.Tool == held.Tool);
        moved?.BeginAnimation(OpacityProperty, new DoubleAnimation(0.15, 1, TimeSpan.FromMilliseconds(320)) { FillBehavior = FillBehavior.Stop });
    }

    private void EndDrag()
    {
        pressed = null;
        if (dragged is not { } held) return;
        (dragged, drop) = (null, null);
        scrolling.Stop();
        Mark(null);
        held.Element.Opacity = 1;
        foreach (var group in shown) group.Card.Opacity = 1;
        (DragLayer.Visibility, NewGroupPlace.Visibility, Ghost.Source) = (Visibility.Collapsed, Visibility.Collapsed, null);
        Mouse.OverrideCursor = null;
        ReleaseMouseCapture();
    }

    // ---- The same with menus, which also work with the keyboard

    private void AddGroup(object sender, RoutedEventArgs e) => AskNewGroup(null);

    private void AskNewGroup(Tool? first)
    {
        if (GroupWindow.Ask(Window.GetWindow(this)!) is { } made) HomeGroups.Add(made.Name, made.Icon, first);
    }

    private static MenuItem Item(string text, string icon, Action action, bool enabled = true)
    {
        var item = new MenuItem { Header = text, IsEnabled = enabled, Icon = new TextBlock { Text = icon, FontFamily = (FontFamily)Application.Current.FindResource("IconFont") } };
        item.Click += (_, _) => action();
        return item;
    }

    private ContextMenu ToolMenu(Tool tool)
    {
        var move = new MenuItem { Header = T("Move to"), Icon = new TextBlock { Text = "\uE8DE", FontFamily = (FontFamily)FindResource("IconFont") } };
        foreach (var group in groups.Where(g => g.Own is not null)) move.Items.Add(Item(group.Title, group.Icon, () => HomeGroups.Move(tool, group.Own), !group.Tools.Contains(tool)));
        if (move.Items.Count > 0) move.Items.Add(new Separator());
        move.Items.Add(Item(T("New group…"), "\uE710", () => AskNewGroup(tool)));
        return new() { Items = { Item(T("Open"), "\uE8A7", () => Open(tool)), move, Item(T("Take out of its group"), "\uE738", () => HomeGroups.Move(tool, null), groups.Any(g => g.Own is not null && g.Tools.Contains(tool))) } };
    }

    private ContextMenu GroupMenu(OwnGroup group)
    {
        var all = AppSettings.Current.OwnGroups!;
        var at = all.IndexOf(group);
        return new()
        {
            Items =
            {
                Item(T("Name and symbol…"), "\uE70F", () =>
                {
                    // Only a new symbol leaves the name as it is, so it still follows the language.
                    if (GroupWindow.Ask(Window.GetWindow(this)!, group) is { } made) HomeGroups.Rename(group, made.Name == T(group.Name) ? group.Name : made.Name, made.Icon);
                }),
                Item(T("Move forward"), "\uE72B", () => HomeGroups.Move(group, at - 1), at > 0),
                Item(T("Move back"), "\uE72A", () => HomeGroups.Move(group, at + 1), at < all.Count - 1),
                Item(T("Delete group"), "\uE74D", () =>
                {
                    if (group.Tools.Count == 0 || MessageBox.Show(Window.GetWindow(this)!, F($"Delete the group “{T(group.Name)}”? Its tools stay on the main page."), T("Delete group"), MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK) HomeGroups.Delete(group);
                }),
            },
        };
    }
}

/// <summary>A width without what else has to fit into it.</summary>
public sealed class LessConverter : IValueConverter
{
    public static readonly LessConverter Instance = new();
    public object Convert(object value, Type target, object parameter, CultureInfo culture) => Math.Max(40, (double)value - double.Parse((string)parameter, CultureInfo.InvariantCulture));
    public object ConvertBack(object value, Type target, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

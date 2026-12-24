using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using MetaApp.Core;
using static MetaApp.Core.Texts;

namespace MetaApp;

/// <summary>
/// The tools that go on in the background, each as a bubble at the bottom of the main page. A bubble opens
/// a small popup that can be moved, and that pauses, opens or closes the tool.
/// </summary>
public partial class RunningTools : UserControl
{
    private const double CardWidth = 372, CardHeight = 68, Gap = 10, BubbleRow = 72;

    /// <summary>What belongs to one running tool.</summary>
    private sealed class Item
    {
        public required Tool Tool;
        public required RunningWork Work;
        public required Button Bubble, PauseButton;
        /// <summary>The bubble together with its close button.</summary>
        public required Grid Holder;
        public required Border Card;
        public required TextBlock Title, Line, Badge;
        public required Ring[] Rings;
        /// <summary>Where the user put the popup.</summary>
        public Point? Place;
    }

    private readonly List<Item> items = [];
    /// <summary>The tools whose popup is open.</summary>
    private readonly HashSet<Tool> open = [];
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private bool looking;

    /// <summary>How much of the bottom of the page the bubbles need.</summary>
    public event Action<double>? RoomChanged;

    public RunningTools()
    {
        InitializeComponent();
        timer.Tick += (_, _) => Look();
        Loaded += (_, _) => // Each time the main page opens.
        {
            open.Clear(); // Only the bubbles, until the user clicks one.
            PlaceCards();
            timer.Start();
            Look();
        };
        Unloaded += (_, _) => timer.Stop();
        SizeChanged += (_, _) => PlaceCards();
        Changed += () =>
        {
            foreach (var item in items) Show(item);
        };
    }

    /// <summary>Asks the tools what they do now.</summary>
    private async void Look()
    {
        if (looking || Window.GetWindow(this) is not { WindowState: not WindowState.Minimized }) return;
        looking = true;
        try
        {
            foreach (var tool in ToolCatalog.Tools.Where(t => t.Work is not null))
            {
                RunningWork? work;
                try { work = await tool.Work!(); }
                catch (Exception e) // One tool must not hide the others.
                {
                    ErrorLog.Write(e, $"{tool.Title} didn't tell what it does");
                    work = null;
                }
                var item = items.Find(i => i.Tool == tool);
                if (work is null)
                {
                    if (item is not null) Remove(item);
                    continue;
                }
                if (item is null) items.Add(item = Add(tool, work));
                item.Work = work;
                Show(item);
            }
        }
        finally { looking = false; }
    }

    private Item Add(Tool tool, RunningWork work)
    {
        TextBlock Icon(double size) => new() { Text = tool.Icon, Style = (Style)FindResource("Glyph"), FontSize = size };
        var badge = new TextBlock { FontFamily = (FontFamily)FindResource("IconFont"), FontSize = 9, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        badge.SetResourceReference(TextBlock.ForegroundProperty, "OnAccentBrush");
        var badgeBack = new Border { Width = 18, Height = 18, CornerRadius = new(9), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Child = badge };
        badgeBack.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        var bubbleRing = new Ring();
        var bubble = new Button { Style = (Style)Resources["Bubble"], Content = new Grid { Children = { Icon(20), bubbleRing, badgeBack } } };
        var quickClose = new Button { Style = (Style)Resources["BubbleClose"] };
        var holder = new Grid { Margin = new(6, 0, 6, 0), Background = Brushes.Transparent, Children = { bubble, quickClose } };

        Button CardButton(string icon) => new() { Style = (Style)Resources["CardButton"], Content = icon };
        var (pause, reopen, fold, close) = (CardButton(""), CardButton("\uE8A7"), CardButton("\uE921"), CardButton("\uE711"));
        var title = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        var line = new TextBlock { Style = (Style)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis };
        var cardRing = new Ring();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { pause, reopen, fold, close } };
        DockPanel.SetDock(buttons, Dock.Right);
        var inside = new DockPanel
        {
            Children =
            {
                buttons,
                new Grid { Width = 42, Height = 42, Children = { Icon(17), cardRing } },
                new StackPanel { Margin = new(12, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Children = { title, line } },
            },
        };
        var front = new Border { CornerRadius = new(12), BorderThickness = new(1), Padding = new(12, 0, 8, 0), Child = inside };
        front.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        front.SetResourceReference(Border.BorderBrushProperty, "ControlStrokeColorDefaultBrush");
        // The color of cards lets the page through, so there is a solid one behind it.
        var card = new Border { Width = CardWidth, Height = CardHeight, CornerRadius = new(12), Cursor = Cursors.SizeAll, Child = front, Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 5, Direction = 270, Opacity = 0.4 } };
        card.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");

        var item = new Item { Tool = tool, Work = work, Bubble = bubble, Holder = holder, PauseButton = pause, Card = card, Title = title, Line = line, Badge = badge, Rings = [bubbleRing, cardRing] };
        Set(fold, ToolTipProperty, () => T("Make it a bubble"));
        Set(fold, AutomationProperties.NameProperty, () => F($"Make {T(tool.Title)} a bubble"));
        Set(reopen, ToolTipProperty, () => F($"Open {T(tool.Title)}"));
        Set(reopen, AutomationProperties.NameProperty, () => F($"Open {T(tool.Title)}"));
        foreach (var button in new[] { close, quickClose })
        {
            Set(button, ToolTipProperty, () => F($"Close {T(tool.Title)}"));
            Set(button, AutomationProperties.NameProperty, () => F($"Close {T(tool.Title)}"));
            button.Click += (_, _) =>
            {
                Remove(item);
                item.Work.Close();
            };
        }
        Set(bubble, AutomationProperties.NameProperty, () => F($"{T(tool.Title)} is running"));
        bubble.Click += (_, _) =>
        {
            if (!open.Remove(tool)) open.Add(tool);
            PlaceCards();
        };
        fold.Click += (_, _) =>
        {
            open.Remove(tool);
            PlaceCards();
        };
        reopen.Click += (_, _) => (Window.GetWindow(this) as MainWindow)?.OpenTool(tool);
        pause.Click += async (_, _) =>
        {
            if (item.Work.Pause is not { } change) return;
            item.Work = item.Work with { Paused = !item.Work.Paused }; // Answers at once. The tool confirms it with the next look.
            Show(item);
            await change(item.Work.Paused);
        };
        LetMove(item);
        Bubbles.Children.Add(holder);
        Cards.Children.Add(card);
        Dispatcher.BeginInvoke(PlaceCards);
        RoomChanged?.Invoke(BubbleRow);
        return item;
    }

    private void Remove(Item item)
    {
        if (!items.Remove(item)) return;
        open.Remove(item.Tool);
        Bubbles.Children.Remove(item.Holder);
        Cards.Children.Remove(item.Card);
        PlaceCards();
        if (items.Count == 0) RoomChanged?.Invoke(0);
    }

    private static void Show(Item item)
    {
        var work = item.Work;
        item.Title.Text = work.Title;
        item.Line.Text = work.Paused ? string.Join("  ·  ", new[] { T("Paused"), work.Line }.Where(t => t.Length > 0)) : work.Line;
        item.Title.ToolTip = work.Title;
        item.Bubble.ToolTip = $"{work.Title}\n{item.Line.Text}".Trim();
        item.PauseButton.Visibility = work.Pause is null ? Visibility.Collapsed : Visibility.Visible;
        item.PauseButton.Content = work.Paused ? "\uE768" : "\uE769";
        item.PauseButton.ToolTip = work.Paused ? T("Resume") : T("Pause");
        AutomationProperties.SetName(item.PauseButton, F($"{(work.Paused ? T("Resume") : T("Pause"))} {T(item.Tool.Title)}"));
        // The badge says what it does now, and the button what it would do.
        item.Badge.Text = work.Paused ? "\uE769" : "\uE768";
        ((UIElement)item.Badge.Parent).Visibility = work.Pause is null ? Visibility.Collapsed : Visibility.Visible;
        foreach (var ring in item.Rings) ring.Part = work.Progress;
    }

    // ---- The place of the popups

    /// <summary>Popups that weren't moved are side by side above the bubbles, and above each other when there is no room.</summary>
    private void PlaceCards()
    {
        foreach (var item in items) item.Card.Visibility = open.Contains(item.Tool) ? Visibility.Visible : Visibility.Collapsed;
        if (ActualWidth < 1) return;
        var fixedOnes = items.Where(i => open.Contains(i.Tool) && i.Place is null).ToList();
        var inLine = Math.Max(1, (int)((ActualWidth + Gap) / (CardWidth + Gap)));
        for (var i = 0; i < fixedOnes.Count; i++)
        {
            var (line, column) = (i / inLine, i % inLine);
            var count = Math.Min(inLine, fixedOnes.Count - line * inLine);
            var left = (ActualWidth - count * CardWidth - (count - 1) * Gap) / 2;
            Put(fixedOnes[i], new(left + column * (CardWidth + Gap), ActualHeight - BubbleRow - (line + 1) * (CardHeight + Gap)));
        }
        foreach (var item in items) if (item.Place is { } place) Put(item, place);
    }

    /// <summary>Keeps the popup inside the page, also after the window became smaller.</summary>
    private Point Put(Item item, Point at)
    {
        item.Card.Width = Math.Min(CardWidth, Math.Max(220, ActualWidth));
        at = new(Math.Clamp(at.X, 0, Math.Max(0, ActualWidth - item.Card.Width)), Math.Clamp(at.Y, 0, Math.Max(0, ActualHeight - CardHeight)));
        Canvas.SetLeft(item.Card, at.X);
        Canvas.SetTop(item.Card, at.Y);
        return at;
    }

    private void LetMove(Item item)
    {
        var card = item.Card;
        Point? grip = null;
        card.MouseLeftButtonDown += (_, e) => // Not raised for the buttons.
        {
            foreach (UIElement other in Cards.Children) Panel.SetZIndex(other, other == card ? 1 : 0);
            grip = e.GetPosition(card);
            card.CaptureMouse();
            e.Handled = true;
        };
        card.MouseMove += (_, e) =>
        {
            if (grip is not { } from) return;
            var at = e.GetPosition(Cards);
            item.Place = Put(item, new(at.X - from.X, at.Y - from.Y));
        };
        card.MouseLeftButtonUp += (_, _) => card.ReleaseMouseCapture();
        card.LostMouseCapture += (_, _) => grip = null;
    }

    /// <summary>A circle that shows how far something is.</summary>
    private sealed class Ring : FrameworkElement
    {
        private double part;

        public double Part
        {
            get => part;
            set
            {
                value = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0;
                if (Math.Abs(part - value) < 0.002) return;
                part = value;
                InvalidateVisual();
            }
        }

        public Ring() => IsHitTestVisible = false;

        protected override void OnRender(DrawingContext drawing)
        {
            var radius = Math.Min(ActualWidth, ActualHeight) / 2 - 1.5;
            if (radius <= 0) return;
            var center = new Point(ActualWidth / 2, ActualHeight / 2);
            Pen Line(string brush) => new((Brush)FindResource(brush), 2.5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            drawing.DrawEllipse(null, Line("ControlStrokeColorDefaultBrush"), center, radius, radius);
            if (part >= 0.998) drawing.DrawEllipse(null, Line("AccentBrush"), center, radius, radius);
            else if (part > 0)
            {
                var angle = 2 * Math.PI * part;
                var shape = new StreamGeometry();
                using (var context = shape.Open())
                {
                    context.BeginFigure(new(center.X, center.Y - radius), false, false);
                    context.ArcTo(new(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle)), new(radius, radius), 0, part > 0.5, SweepDirection.Clockwise, true, false);
                }
                drawing.DrawGeometry(null, Line("AccentBrush"), shape);
            }
        }
    }
}

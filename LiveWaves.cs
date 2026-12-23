using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MetaApp.Core;

namespace MetaApp;

/// <summary>Soft waves behind the sidebar. They are higher while the app is busy, and rest when nobody can see them.</summary>
public sealed class LiveWaves : Canvas
{
    /// <param name="Length">Length of one wave, as a part of the width.</param>
    /// <param name="Seconds">Time to move by one wave.</param>
    private sealed record Layer(double Length, double Height, double Top, double Seconds, byte Alpha, bool Left);

    private static readonly Layer[] Layers =
    [
        new(1.55, 7, 0.24, 17, 0x14, true),
        new(1.15, 6, 0.36, 12, 0x18, false),
        new(0.85, 5, 0.50, 9, 0x1C, true),
    ];

    public static readonly DependencyProperty ColorProperty = DependencyProperty.Register(nameof(Color), typeof(Brush), typeof(LiveWaves),
        new PropertyMetadata(null, (waves, _) => ((LiveWaves)waves).Build()));

    public Brush? Color { get => (Brush?)GetValue(ColorProperty); set => SetValue(ColorProperty, value); }

    private readonly List<(Layer Layer, double Length, TranslateTransform Move)> moves = [];
    private readonly List<ScaleTransform> heights = [];
    private double activity, shown;

    public LiveWaves()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        SizeChanged += (_, _) => Build();
        Effects.Frame += Move;
    }

    /// <param name="value">From 0, calm, to 1, busy.</param>
    public void SetActivity(double value) => activity = Math.Clamp(value, 0, 1);

    private void Move()
    {
        // Reaches a new height in about two seconds.
        shown += (activity - shown) * 0.08;
        foreach (var height in heights) height.ScaleY = 1 + shown * 2.4;
        foreach (var (layer, length, move) in moves)
        {
            var part = (Effects.Time / layer.Seconds + layer.Top) % 1;
            move.X = -length * (layer.Left ? part : 1 - part);
        }
    }

    private void Build()
    {
        moves.Clear();
        heights.Clear();
        Children.Clear();
        var (width, height) = (ActualWidth, ActualHeight);
        if (width < 1 || height < 1 || Color is not SolidColorBrush { Color: var color }) return;
        foreach (var layer in Layers)
        {
            var length = width * layer.Length;
            var fill = new LinearGradientBrush(System.Windows.Media.Color.FromArgb(layer.Alpha, color.R, color.G, color.B),
                System.Windows.Media.Color.FromArgb(0, color.R, color.G, color.B), 90);
            fill.GradientStops[1].Offset = 0.75;
            fill.Freeze();
            // One wave longer than the sidebar, so that moving by one wave looks endless.
            var shape = new StreamGeometry();
            using (var context = shape.Open())
            {
                context.BeginFigure(new Point(0, height), true, true);
                for (double x = 0; x <= width + length + 6; x += 6)
                    context.LineTo(new Point(x, layer.Height * Math.Sin(2 * Math.PI * x / length)), false, true);
                context.LineTo(new Point(width + length + 6, height), false, false);
            }
            shape.Freeze();
            var tall = new ScaleTransform();
            var move = new TranslateTransform();
            var path = new Path { Data = shape, Fill = fill, RenderTransform = new TransformGroup { Children = { tall, move } },
                CacheMode = new BitmapCache(1.5) }; // Drawn once. Moving the picture is almost free.
            SetTop(path, height * layer.Top);
            Children.Add(path);
            heights.Add(tall);
            moves.Add((layer, length, move));
        }
        Move();
    }
}

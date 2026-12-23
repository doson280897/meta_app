using System.Windows;
using System.Windows.Media;

namespace MetaApp.Core;

/// <summary>A small line chart. The newest reading is at the right edge.</summary>
public sealed class Sparkline : FrameworkElement
{
    /// <summary>The number of readings that fill the chart.</summary>
    public const int HistoryLength = 60;

    private static DependencyProperty Brush(string name) => DependencyProperty.Register(name, typeof(Brush),
        typeof(Sparkline), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = Brush(nameof(Stroke));
    public static readonly DependencyProperty BaselineProperty = Brush(nameof(Baseline));
    public static readonly DependencyProperty SecondStrokeProperty = Brush(nameof(SecondStroke));

    public Brush? Stroke { get => (Brush?)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }
    /// <summary>The line at zero.</summary>
    public Brush? Baseline { get => (Brush?)GetValue(BaselineProperty); set => SetValue(BaselineProperty, value); }
    public Brush? SecondStroke { get => (Brush?)GetValue(SecondStrokeProperty); set => SetValue(SecondStrokeProperty, value); }

    private double[] values = [], second = [];
    private double max = 100;
    private Brush? fill, fillSource;

    public void Update(double[] newValues, double newMax, double[]? newSecond = null)
    {
        (values, max, second) = (newValues, newMax, newSecond ?? []);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Baseline, null, new Rect(0, ActualHeight - 1, ActualWidth, 1));
        if (second.Length > 1) dc.DrawGeometry(null, Line(SecondStroke), Shape(second, closed: false));
        if (values.Length < 2) return;
        dc.DrawGeometry(Fade(), null, Shape(values, closed: true));
        dc.DrawGeometry(null, Line(Stroke), Shape(values, closed: false));
    }

    /// <summary>The color of the line, getting lighter towards zero.</summary>
    private Brush? Fade()
    {
        if (fillSource == Stroke || Stroke is not SolidColorBrush { Color: var color }) return fill;
        fill = new LinearGradientBrush(Color.FromArgb(0x60, color.R, color.G, color.B), Color.FromArgb(0x06, color.R, color.G, color.B), 90);
        fill.Freeze();
        fillSource = Stroke;
        return fill;
    }

    private static Pen Line(Brush? brush) => new(brush, 1.75) { LineJoin = PenLineJoin.Round };

    private StreamGeometry Shape(double[] data, bool closed)
    {
        var step = ActualWidth / (HistoryLength - 1);
        Point At(int i) => new(
            ActualWidth - (data.Length - 1 - i) * step,
            1 + (ActualHeight - 2) * (1 - Math.Clamp(data[i] / max, 0, 1)));

        var shape = new StreamGeometry();
        using (var context = shape.Open())
        {
            context.BeginFigure(closed ? new Point(At(0).X, ActualHeight) : At(0), closed, closed);
            for (var i = closed ? 0 : 1; i < data.Length; i++) context.LineTo(At(i), true, true);
            if (closed) context.LineTo(new Point(ActualWidth, ActualHeight), true, false);
        }
        shape.Freeze();
        return shape;
    }
}

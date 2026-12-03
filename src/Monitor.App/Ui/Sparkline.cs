using System.Windows;
using System.Windows.Media;

namespace PcHeatMonitor.App.Ui;

/// <summary>A tiny line graph of a tip's evidence over its time range (no axes: the numbers are in the text).</summary>
public sealed class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values),
        typeof(IReadOnlyList<double>), typeof(Sparkline), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke),
        typeof(Brush), typeof(Sparkline), new FrameworkPropertyMetadata(Brushes.SteelBlue, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<double>? Values { get => (IReadOnlyList<double>?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var v = Values;
        if (v is null || v.Count < 2 || ActualWidth < 4 || ActualHeight < 4) return;
        // At most ~120 points: enough detail for a sparkline, cheap to draw.
        var step = Math.Max(1, v.Count / 120);
        var pts = v.Where((_, i) => i % step == 0).ToList();
        double lo = pts.Min(), hi = pts.Max();
        if (hi - lo < 1) { lo -= 0.5; hi += 0.5; }
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            for (var i = 0; i < pts.Count; i++)
            {
                var p = new Point(i * (ActualWidth - 2) / (pts.Count - 1) + 1, ActualHeight - 1 - (pts[i] - lo) / (hi - lo) * (ActualHeight - 2));
                if (i == 0) ctx.BeginFigure(p, false, false); else ctx.LineTo(p, true, false);
            }
        }
        g.Freeze();
        var pen = new Pen(Stroke, 1.5) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
}

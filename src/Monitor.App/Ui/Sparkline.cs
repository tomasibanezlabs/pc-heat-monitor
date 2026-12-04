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

    /// <summary>Optional floor (e.g. 0 for a percentage) and smallest range shown, so a small wobble stays a small wobble.</summary>
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(nameof(Minimum),
        typeof(double), typeof(Sparkline), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MinRangeProperty = DependencyProperty.Register(nameof(MinRange),
        typeof(double), typeof(Sparkline), new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double MinRange { get => (double)GetValue(MinRangeProperty); set => SetValue(MinRangeProperty, value); }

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
        if (!double.IsNaN(Minimum)) { lo = Math.Min(lo, Minimum); hi = Math.Max(hi, lo + MinRange); }
        else if (hi - lo < MinRange) { var mid = (hi + lo) / 2; lo = mid - MinRange / 2; hi = mid + MinRange / 2; }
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

using System.Globalization;
using System.Windows;
using System.Windows.Media;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.Core.History;

namespace PcHeatMonitor.App.Ui;

/// <summary>What a history chart plots: temperature (°C/°F, with the part's limit) or use in % (parts without a
/// temperature sensor, e.g. memory, or a CPU before its driver is installed).</summary>
public enum ChartMetric { Temperature, Percent }

/// <summary>The chart's numbers, kept apart from drawing so they can be tested.</summary>
public static class ChartScale
{
    /// <summary>The points in the chart's unit: display temperature (°C or °F), or load % in Min/Avg/Max.</summary>
    public static List<HistoryPoint> Series(IEnumerable<HistoryPoint>? points, ChartMetric metric) => (points ?? []).Select(p =>
        metric == ChartMetric.Percent
            ? p with { Min = p.Load, Avg = p.Load, Max = p.Load }
            : p with { Min = Conv(p.Min), Avg = Conv(p.Avg), Max = Conv(p.Max) }).ToList();

    private static double? Conv(double? v) => v is { } x ? Format.ToDisplay(x) : null;

    /// <summary>Y range and grid step. Percent is always 0–100; temperature fits data and limit, rounded to 10.</summary>
    public static (double Lo, double Hi, double Step) Axis(IReadOnlyCollection<double> values, ChartMetric metric)
    {
        if (metric == ChartMetric.Percent) return (0, 100, 25);
        var lo = values.Count > 0 ? Math.Floor((values.Min() - 3) / 10) * 10 : 20;
        var hi = values.Count > 0 ? Math.Ceiling((values.Max() + 3) / 10) * 10 : 100;
        if (hi - lo < 20) hi = lo + 20;
        return (lo, hi, (hi - lo) > 60 ? 20 : 10);
    }

    /// <summary>A y-axis label in the chart's unit.</summary>
    public static string AxisLabel(double v, ChartMetric metric, IFormatProvider culture) =>
        v.ToString("0", culture) + (metric == ChartMetric.Percent ? "%" : Format.Nb + Format.Unit);

    /// <summary>Gaps wide enough to label "Monitor was off": (start x, end x) between drawn segments, in pixels.</summary>
    public static IEnumerable<(double From, double To)> LabelledGaps(IReadOnlyList<(double First, double Last)> segments, double minWidth)
    {
        for (var i = 1; i < segments.Count; i++)
            if (segments[i].First - segments[i - 1].Last >= minWidth) yield return (segments[i - 1].Last, segments[i].First);
    }
}

/// <summary>
/// History chart (temperature or use %): average line, min–max band, dashed limit line, time axis. Drawn directly with WPF
/// (no charting dependency: ScottPlot's WPF view needed SkiaSharp's .NET Framework-only package).
/// Gaps in the data (service stopped, PC asleep) are left as gaps.
/// </summary>
public sealed class HistoryChart : FrameworkElement
{
    public static readonly DependencyProperty PointsProperty = DependencyProperty.Register(nameof(Points),
        typeof(IReadOnlyList<HistoryPoint>), typeof(HistoryChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LimitProperty = DependencyProperty.Register(nameof(Limit),
        typeof(double?), typeof(HistoryChart), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RangeProperty = DependencyProperty.Register(nameof(Range),
        typeof(HistoryRange), typeof(HistoryChart), new FrameworkPropertyMetadata(HistoryRange.Hour, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MetricProperty = DependencyProperty.Register(nameof(Metric),
        typeof(ChartMetric), typeof(HistoryChart), new FrameworkPropertyMetadata(ChartMetric.Temperature, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty EndProperty = DependencyProperty.Register(nameof(End),
        typeof(DateTimeOffset), typeof(HistoryChart), new FrameworkPropertyMetadata(DateTimeOffset.MinValue, FrameworkPropertyMetadataOptions.AffectsRender));

    public IReadOnlyList<HistoryPoint>? Points { get => (IReadOnlyList<HistoryPoint>?)GetValue(PointsProperty); set => SetValue(PointsProperty, value); }
    public double? Limit { get => (double?)GetValue(LimitProperty); set => SetValue(LimitProperty, value); }
    public ChartMetric Metric { get => (ChartMetric)GetValue(MetricProperty); set => SetValue(MetricProperty, value); }
    public HistoryRange Range { get => (HistoryRange)GetValue(RangeProperty); set => SetValue(RangeProperty, value); }
    /// <summary>Right edge of the time axis (the service's "now").</summary>
    public DateTimeOffset End { get => (DateTimeOffset)GetValue(EndProperty); set => SetValue(EndProperty, value); }

    private const double PadLeft = 54, PadRight = 10, PadTop = 10, PadBottom = 24;

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth; var h = ActualHeight;
        if (w < PadLeft + PadRight + 20 || h < PadTop + PadBottom + 20) return;
        Brush B(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;
        var text = B("Text", Brushes.White); var muted = B("Muted", Brushes.Gray); var grid = B("Border", Brushes.DimGray);
        var accent = B("Accent", Brushes.SteelBlue); var critical = B("Critical", Brushes.Red);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var culture = Loc.Instance.Culture;

        var plot = new Rect(PadLeft, PadTop, w - PadLeft - PadRight, h - PadTop - PadBottom);
        var span = Range switch { HistoryRange.Hour => TimeSpan.FromHours(1), HistoryRange.Day => TimeSpan.FromDays(1), _ => TimeSpan.FromDays(7) };
        var step = Range switch { HistoryRange.Hour => 1, HistoryRange.Day => 60, _ => 600 };
        // Plot in the display unit (°C/°F, or %) so the grid lands on round numbers. Only temperature has a limit.
        var metric = Metric;
        var pts = ChartScale.Series(Points, metric);
        var limitDisplay = metric == ChartMetric.Temperature && Limit is { } l ? Format.ToDisplay(l) : (double?)null;
        var end = End != DateTimeOffset.MinValue ? End : pts.Count > 0 ? pts[^1].Time : DateTimeOffset.UtcNow;
        var start = end - span;

        var values = pts.SelectMany(p => new[] { p.Min, p.Max, p.Avg }).Where(v => v is not null).Select(v => v!.Value).ToList();
        if (limitDisplay is { } lim) values.Add(lim);
        var (lo, hi, yStep) = ChartScale.Axis(values, metric);
        double Y(double v) => plot.Bottom - (v - lo) / (hi - lo) * plot.Height;
        double X(DateTimeOffset t) => plot.Left + (t - start).TotalSeconds / span.TotalSeconds * plot.Width;

        var gridPen = new Pen(grid, 1); gridPen.Freeze();
        for (var v = lo; v <= hi + 0.1; v += yStep)
        {
            var y = Math.Round(Y(v)) + 0.5;
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var ft = Label(ChartScale.AxisLabel(v, metric, culture), muted);
            dc.DrawText(ft, new Point(plot.Left - ft.Width - 6, y - ft.Height / 2));
        }
        for (var i = 0; i <= 4; i++)
        {
            var t = start + span * (i / 4.0);
            var ft = Label(Range == HistoryRange.Week ? t.ToLocalTime().ToString("ddd HH:mm", culture) : t.ToLocalTime().ToString("HH:mm", culture), muted);
            var x = X(t) - (i == 0 ? 0 : i == 4 ? ft.Width : ft.Width / 2);
            dc.DrawText(ft, new Point(x, plot.Bottom + 5));
        }

        dc.PushClip(new RectangleGeometry(plot));
        // Split into continuous segments (a gap = more than 3 expected steps without data).
        var segments = new List<List<HistoryPoint>>();
        List<HistoryPoint>? cur = null;
        HistoryPoint? prev = null;
        foreach (var p in pts)
        {
            if (p.Avg is null) { cur = null; prev = null; continue; }
            if (cur is null || prev is null || (p.Time - prev.Time).TotalSeconds > step * 3) segments.Add(cur = []);
            cur.Add(p); prev = p;
        }

        var band = accent.Clone(); band.Opacity = 0.22; band.Freeze();
        var linePen = new Pen(accent, 2) { LineJoin = PenLineJoin.Round }; linePen.Freeze();
        foreach (var seg in segments)
        {
            if (Range != HistoryRange.Hour && seg.Count > 1)
            {
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(new Point(X(seg[0].Time), Y(seg[0].Max!.Value)), true, true);
                    foreach (var p in seg.Skip(1)) ctx.LineTo(new Point(X(p.Time), Y(p.Max!.Value)), false, false);
                    foreach (var p in Enumerable.Reverse(seg)) ctx.LineTo(new Point(X(p.Time), Y(p.Min!.Value)), false, false);
                }
                g.Freeze();
                dc.DrawGeometry(band, null, g);
            }
            var line = new StreamGeometry();
            using (var ctx = line.Open())
            {
                ctx.BeginFigure(new Point(X(seg[0].Time), Y(seg[0].Avg!.Value)), false, false);
                foreach (var p in seg.Skip(1)) ctx.LineTo(new Point(X(p.Time), Y(p.Avg!.Value)), true, false);
            }
            line.Freeze();
            dc.DrawGeometry(null, linePen, line);
            if (seg.Count == 1) dc.DrawEllipse(accent, null, new Point(X(seg[0].Time), Y(seg[0].Avg!.Value)), 2.5, 2.5);
        }

        // Gaps (service stopped, PC off or asleep): say so instead of leaving an unexplained hole.
        var spans = segments.Select(sg => (X(sg[0].Time), X(sg[^1].Time))).ToList();
        foreach (var (from, to) in ChartScale.LabelledGaps(spans, 90))
        {
            var ft = Label(Loc.T("History.Gap"), muted);
            if (ft.Width + 8 <= to - from)
                dc.DrawText(ft, new Point(from + (to - from - ft.Width) / 2, plot.Bottom - ft.Height - 4));
        }

        if (metric == ChartMetric.Temperature && Limit is { } limit && limitDisplay is { } limitY)
        {
            var limitPen = new Pen(critical, 1.5) { DashStyle = new DashStyle([4, 3], 0) }; limitPen.Freeze();
            var y = Y(limitY);
            dc.DrawLine(limitPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var ft = Label(Loc.T("History.Limit", Format.Temp(limit)), critical);
            dc.DrawText(ft, new Point(plot.Right - ft.Width - 4, y - ft.Height - 2));
        }
        dc.Pop();

        if (segments.Count == 0)
        {
            var ft = Label(Loc.T("History.Empty"), muted, 13);
            dc.DrawText(ft, new Point(plot.Left + (plot.Width - ft.Width) / 2, plot.Top + (plot.Height - ft.Height) / 2));
        }

        FormattedText Label(string s, Brush brush, double size = 11) =>
            new(s, culture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), size, brush, dpi);
    }
}

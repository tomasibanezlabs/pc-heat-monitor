using System.Windows;
using System.Windows.Media;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.App.Ui;

/// <summary>Plain-language formatting of values, statuses and colours. One place, so the UI stays consistent.</summary>
public static class Format
{
    private static System.Globalization.CultureInfo C => Loc.Instance.Culture;

    /// <summary>Non-breaking space between a number and its unit, so "1.449 RPM" never wraps apart.</summary>
    public const string Nb = "\u00A0";

    /// <summary>Show temperatures in °F (setting). Everything inside the app stays in °C; only display converts.</summary>
    public static bool Fahrenheit { get; set; }

    public static string Unit => Fahrenheit ? "°F" : "°C";

    /// <summary>A temperature (°C in, display unit out).</summary>
    public static double ToDisplay(double celsius) => Fahrenheit ? celsius * 9 / 5 + 32 : celsius;

    /// <summary>A temperature: "72 °C" / "162 °F".</summary>
    public static string Temp(double? t) => t is { } v ? $"{ToDisplay(v).ToString("0", C)}{Nb}{Unit}" : "—";

    /// <summary>A temperature difference (gap, rise, headroom): no +32 offset. "8 °C" / "14 °F".</summary>
    public static string Delta(double d) => $"{(Math.Abs(d) * (Fahrenheit ? 1.8 : 1)).ToString("0", C)}{Nb}{Unit}";

    public static string StatusWord(HeatStatus s) => Loc.T($"Status.{s}");
    public static string KindWord(ComponentKind k) => Loc.T($"Kind.{k}");

    public static string? ReasonNote(StatusReason r) => r switch
    {
        StatusReason.AtDesignLimit or StatusReason.ClockDropAtLimit or StatusReason.AboveLimit or StatusReason.NoTemperature => Loc.T($"Reason.{r}"),
        _ => null,
    };

    /// <summary>Brush resource key for a status (Fine/Warm/Hot/Critical; Throttling uses Critical red; Unknown is muted).</summary>
    public static string StatusBrushKey(HeatStatus s) => s switch
    {
        HeatStatus.Fine => "Fine",
        HeatStatus.Warm => "Warm",
        HeatStatus.Hot => "Hot",
        HeatStatus.Throttling or HeatStatus.Critical => "Critical",
        _ => "Muted",
    };

    public static Brush StatusBrush(HeatStatus s) =>
        Application.Current?.TryFindResource(StatusBrushKey(s)) as Brush ?? Brushes.Gray;

    public static string Clock(double? mhz) => mhz switch
    {
        null => "",
        >= 1000 => $"{(mhz.Value / 1000).ToString("0.00", C)}{Nb}GHz",
        _ => $"{mhz.Value.ToString("0", C)}{Nb}MHz",
    };

    public static string Sensor(SensorKind kind, double? value)
    {
        if (value is not { } v) return "—";
        return kind switch
        {
            SensorKind.Temperature => $"{ToDisplay(v).ToString("0.0", C)}{Nb}{Unit}",
            SensorKind.Load or SensorKind.Control => $"{v.ToString("0", C)}{Nb}%",
            SensorKind.Clock => $"{v.ToString("0", C)}{Nb}MHz",
            SensorKind.Power => $"{v.ToString("0.0", C)}{Nb}W",
            SensorKind.Fan => $"{v.ToString("0", C)}{Nb}RPM",
            SensorKind.Voltage => $"{v.ToString("0.000", C)}{Nb}V",
            SensorKind.Data => $"{v.ToString("0.0", C)}{Nb}GB",
            SensorKind.SmallData => $"{v.ToString("#,0", C)}{Nb}MB",
            SensorKind.Throughput => $"{(v / 1048576).ToString("0.0", C)}{Nb}MB/s",
            _ => v.ToString("0.##", C),
        };
    }

    /// <summary>"Load 45 % · 4.20 GHz · 65 W · Fan 1,200 RPM" (only what exists).</summary>
    public static string Metrics(ComponentStatus s)
    {
        var parts = new List<string>();
        // Each "label value unit" group stays on one line: only the separators may wrap.
        if (s.Load is { } l) parts.Add(Loc.T("Metric.Load", $"{l.ToString("0", C)}{Nb}%").Replace(" ", Nb));
        if (s.Clock is { } c and > 0) parts.Add(Clock(c));
        if (s.Power is { } p and > 0) parts.Add($"{p.ToString("0", C)}{Nb}W");
        if (s.Fan is { } f) parts.Add(Loc.T("Metric.Fan", $"{f.ToString("N0", C)}{Nb}RPM").Replace(" ", Nb));
        return string.Join("  ·  ", parts);
    }

    public static string Duration(TimeSpan d) =>
        d.TotalMinutes >= 1 ? Loc.T("Duration.Minutes", Math.Round(d.TotalMinutes).ToString("0", C)) : Loc.T("Duration.Seconds", ((int)d.TotalSeconds).ToString(C));

    public static string Time(DateTimeOffset t) => t.ToLocalTime().ToString("HH:mm", C);
    public static string DayTime(DateTimeOffset t) => t.ToLocalTime().ToString("ddd HH:mm", C);
}

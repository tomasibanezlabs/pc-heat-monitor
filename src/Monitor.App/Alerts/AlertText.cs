using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.Alerts;
using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.App.Alerts;

/// <summary>Plain-words title and one line of evidence for an alert, in the current language.</summary>
public static class AlertText
{
    public static string Part(ComponentKind kind) => Loc.T(kind switch
    {
        ComponentKind.Cpu => "AlertKind.Cpu",
        ComponentKind.Gpu => "AlertKind.Gpu",
        ComponentKind.Storage => "AlertKind.Storage",
        _ => "AlertKind.Other",
    });

    /// <summary>"CPU", "GPU"… or "Internet" for the connection's alerts (task 11).</summary>
    public static string PartOf(AlertItem i) => i.IsNetwork ? Loc.T("AlertKind.Network") : Part(i.Kind);

    public static string Title(Alert a)
    {
        var parts = string.Join(", ", a.Items.Select(PartOf).Distinct());
        if (a.HeldSummary) return Loc.T("Alert.Title.Held", parts);
        if (a.Items.Count > 1)
            return a.Items.All(i => i.IsNetwork) ? Loc.T("Alert.Title.NetworkSeveral")
                : a.Items.Any(i => i.IsNetwork) ? Loc.T("Alert.Title.Mixed", parts)
                : Loc.T("Alert.Title.Several", parts);
        var i = a.Items[0];
        return Loc.T($"Alert.Title.{i.Type}", Part(i.Kind));
    }

    /// <summary>One line per item, e.g. "87 °C for 2 min · limit 90 °C · hotspot 25 °C above core".</summary>
    public static IEnumerable<string> Evidence(Alert a) => a.Items.Select(i =>
    {
        var prefix = a.Items.Count > 1 ? PartOf(i) + ": " : "";
        return prefix + Line(i);
    });

    public static string Line(AlertItem i)
    {
        var t = Format.Temp(i.Temperature);
        var limit = i.Limit is { } l ? Format.Temp(l) : "—";
        var d = Format.Duration(i.Duration);
        var parts = new List<string>
        {
            i.Type switch
            {
                AlertType.Hot => Loc.T("Alert.Evidence.Hot", t, d, limit),
                AlertType.Critical => Loc.T("Alert.Evidence.Critical", t, limit),
                AlertType.Throttling => Loc.T("Alert.Evidence.Throttling", t, d),
                AlertType.FastHeatUp => Loc.T("Alert.Evidence.FastHeatUp", Format.Delta(i.Rise ?? 0), d, t, limit),
                AlertType.ServiceLost => Loc.T("Alert.Evidence.ServiceLost", d),
                AlertType.SensorLost => Loc.T("Alert.Evidence.SensorLost", d),
                AlertType.ConnectionLost => Loc.T("Alert.Evidence.ConnectionLost", d),
                AlertType.ConnectionBack => Loc.T("Alert.Evidence.ConnectionBack", d),
                AlertType.WeakWifi => Loc.T("Alert.Evidence.WeakWifi", Pct(i.Value), d),
                AlertType.PoorConnection => Loc.T("Alert.Evidence.PoorConnection", Pct(i.Value), Ms(i.Value2), d),
                AlertType.RepeatedDrops => Loc.T("Alert.Evidence.RepeatedDrops", (i.Count ?? 0).ToString(Loc.Instance.Culture)),
                _ => "",
            },
        };
        if (i.ClockDropPercent is { } drop and >= 5) parts.Add(Loc.T("Alert.Evidence.ClockDrop", drop.ToString("0", Loc.Instance.Culture)));
        // A notable GPU hotspot gap (≥ 15 °C) is worth mentioning; task 04 turns it into a tip.
        if (i.HotspotGap is { } gap and >= 15) parts.Add(Loc.T("Alert.Evidence.HotspotGap", Format.Delta(gap)));
        return string.Join(" · ", parts);
    }

    private static string Pct(double? v) => v is { } x ? $"{x.ToString("0", Loc.Instance.Culture)}{Format.Nb}%" : "—";
    private static string Ms(double? v) => v is { } x ? $"{x.ToString("0", Loc.Instance.Culture)}{Format.Nb}ms" : "—";
}

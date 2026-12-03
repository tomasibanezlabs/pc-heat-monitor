using System.Text.Json;
using PcHeatMonitor.App.Alerts;
using PcHeatMonitor.Core;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;
using PcHeatMonitor.Ipc;

namespace PcHeatMonitor.App.Services;

/// <summary>
/// "Export a report" for support: an anonymised JSON of the current session. Parts are named only by type and
/// number ("Gpu 1"); no model names, no program or process names, no file paths, no user or PC names; text
/// values inside tip evidence are dropped (numbers kept).
/// </summary>
public static class ReportExporter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Build(SnapshotPayload? latest, IReadOnlyList<HeatEpisode> episodes, IReadOnlyList<Finding> tips,
        IReadOnlyList<AlertRecord> alerts, AppSettings settings, DateTimeOffset now)
    {
        // Stable anonymous names per component: "Cpu 1", "Gpu 1", "Storage 2"…
        var refs = new Dictionary<string, string>();
        var counters = new Dictionary<ComponentKind, int>();
        string Ref(string id, ComponentKind kind)
        {
            if (refs.TryGetValue(id, out var r)) return r;
            counters[kind] = counters.GetValueOrDefault(kind) + 1;
            return refs[id] = $"{kind} {counters[kind]}";
        }

        var report = new
        {
            product = AppInfo.Name,
            version = AppInfo.Version,
            createdUtc = now.UtcDateTime.ToString("yyyy-MM-dd HH:mm"),
            windows = Environment.OSVersion.Version.ToString(),
            logicalCpus = Environment.ProcessorCount,
            service = latest is null ? null : new
            {
                provider = latest.Service.Provider.StartsWith("Synthetic", StringComparison.Ordinal) ? "synthetic"
                         : latest.Service.Provider.StartsWith("Replay", StringComparison.Ordinal) ? "replay" : "real",
                latest.Service.Elevated,
                latest.Service.Warnings,
                latest.Service.RetentionDays,
            },
            components = latest?.Statuses.Select(s => new
            {
                part = Ref(s.ComponentId, s.Kind),
                s.Kind, s.Status, s.Reason,
                s.Temperature, limit = s.Limit?.Warning, limitSource = s.Limit?.Source,
                limitingRole = s.LimitedByOtherSensor ? s.LimitingRole.ToString() : null,
                s.Headroom, s.Load, s.Clock, s.Power, s.Fan,
                sensorRoles = latest.Snapshot.Components.FirstOrDefault(c => c.Id == s.ComponentId)?.Sensors
                    .Where(x => x.Role != SensorRole.None && x.Value is not null).Select(x => x.Role.ToString()).Distinct().ToList(),
            }).ToList(),
            hotEpisodesLast24h = episodes.Where(e => now - e.End < TimeSpan.FromDays(1)).Select(e => new
            {
                part = Ref(e.ComponentId, e.Kind), e.Start, e.End, e.PeakTemperature, e.PeakStatus, e.ThrottledSeconds, e.CriticalSeconds, e.Open,
            }).ToList(),
            tips = tips.Select(f => new
            {
                f.RuleId, part = Ref(f.ComponentId, f.Kind), f.Severity, f.Safety, f.From, f.To,
                evidence = f.Evidence.Select(e => new { e.Key, values = e.Args.Where(a => a.Unit != EvidenceUnit.Text).Select(a => a.Number).ToList() }).ToList(),
            }).ToList(),
            alertsLast24h = alerts.Where(a => now - a.Alert.Time < TimeSpan.FromDays(1)).Select(a => new
            {
                a.Alert.Time, a.Alert.Severity, a.Alert.HeldSummary, a.Snoozed, a.Feedback,
                items = a.Alert.Items.Select(i => new { i.Type, part = i.ComponentId.Length > 0 ? Ref(i.ComponentId, i.Kind) : null, i.Temperature, i.Limit }).ToList(),
            }).ToList(),
            settings = new { units = settings.Fahrenheit ? "F" : "C", alerts = settings.Alerts, tipThresholds = settings.Tips },
        };
        return JsonSerializer.Serialize(report, Json);
    }
}

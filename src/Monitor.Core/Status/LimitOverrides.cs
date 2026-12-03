using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Status;

/// <summary>
/// Configurable replacements for <em>default</em> limits (never for limits the hardware reports), e.g. an
/// AMD CPU whose real Tjmax is 90 °C instead of the 95 °C default. Read by the service from its
/// admin-only config file (the pipe stays read-only). Applied before status evaluation.
/// </summary>
public sealed record LimitOverrides
{
    /// <summary>Role → limit warning temperature in °C (e.g. CpuPackageTemp → 90).</summary>
    public Dictionary<SensorRole, double> Warning { get; init; } = new();

    public bool IsEmpty => Warning.Count == 0;

    public Snapshot Apply(Snapshot snapshot)
    {
        if (IsEmpty) return snapshot;
        return snapshot with
        {
            Components = snapshot.Components.Select(c => c with
            {
                Sensors = c.Sensors.Select(s =>
                    s.Limit is { Source: LimitSource.Default } l && Warning.TryGetValue(s.Role, out var w) && w is > 20 and < 150
                        ? s with { Limit = l with { Warning = w, Critical = l.Critical is { } cr ? Math.Max(cr, w) : null, Source = LimitSource.Configured } }
                        : s).ToList(),
            }).ToList(),
        };
    }
}

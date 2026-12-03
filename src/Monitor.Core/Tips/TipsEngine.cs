using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using static PcHeatMonitor.Core.Tips.EvidenceArg;

namespace PcHeatMonitor.Core.Tips;

/// <summary>
/// Runs every rule over the context. Enforces "evidence first": a finding without evidence is dropped
/// (and counted, so tests can prove no rule ever produces one). Results: most severe first.
/// </summary>
public sealed class TipsEngine(TipSettings? settings = null, IReadOnlyList<ITipRule>? rules = null)
{
    public static IReadOnlyList<ITipRule> AllRules { get; } =
    [
        new ThrottlingRule(), new CpuBottleneckRule(), new GpuBoundRule(), new HotspotGapRule(), new HotIdleRule(),
        new FastHeatUpRule(), new SsdHotRule(), new RamPressureRule(), new WhoHeatedItUpRule(), new PowerPlanRule(),
        new VramPressureRule(), new HeatCreepRule(),
    ];

    public TipSettings Settings { get; set; } = settings ?? TipSettings.Recommended;
    public IReadOnlyList<ITipRule> Rules { get; } = rules ?? AllRules;

    /// <summary>Findings dropped because they had no evidence (should always stay 0).</summary>
    public int DroppedWithoutEvidence { get; private set; }

    public IReadOnlyList<Finding> Evaluate(RuleContext context)
    {
        var all = new List<Finding>();
        foreach (var rule in Rules)
            foreach (var f in rule.Evaluate(context, Settings))
            {
                if (f.Evidence.Count == 0 || f.Evidence.Any(e => e.Args.Count == 0 && !e.Key.StartsWith("Note", StringComparison.Ordinal)))
                {
                    DroppedWithoutEvidence++;
                    continue;
                }
                all.Add(f);
            }
        return all.OrderByDescending(f => f.Severity).ThenBy(f => f.RuleId, StringComparer.Ordinal).ThenBy(f => f.ComponentId, StringComparer.Ordinal).ToList();
    }
}

/// <summary>One row of "Most stressed components", with the reasons behind its score.</summary>
public sealed record StressEntry(string ComponentId, string Name, ComponentKind Kind, double Score, IReadOnlyList<EvidenceItem> Reasons);

/// <summary>
/// "Most stressed" score: explainable sum over the chosen window.
///   1 point per minute Hot (within the Hot band of its limit) · 0.25 per minute Warm ·
///   3 per minute throttled + 1 per throttling episode · 5 per minute Critical ·
///   (20 − current headroom) × 0.5 when closer than 20 °C now.
/// Deterministic: ties broken by name. Reasons list every term that contributed.
/// </summary>
public static class StressScore
{
    public static IReadOnlyList<StressEntry> Rank(
        IReadOnlyList<ComponentStatus> current,
        IReadOnlyDictionary<string, IReadOnlyList<HistoryPoint>> history,
        IReadOnlyList<HeatEpisode> episodes,
        DateTimeOffset from,
        double secondsPerPoint)
    {
        var result = new List<StressEntry>();
        foreach (var st in current.Where(s => s.Temperature is not null && s.Status != HeatStatus.Unknown))
        {
            var points = history.GetValueOrDefault(st.ComponentId) ?? [];
            var hotMin = points.Count(p => p.Worst is HeatStatus.Hot or HeatStatus.Throttling) * secondsPerPoint / 60;
            var warmMin = points.Count(p => p.Worst == HeatStatus.Warm) * secondsPerPoint / 60;
            var eps = episodes.Where(e => e.ComponentId == st.ComponentId && e.End >= from).ToList();
            var throttleMin = eps.Sum(e => e.ThrottledSeconds) / 60.0;
            var throttleEvents = eps.Count(e => e.ThrottledSeconds > 0);
            var criticalMin = eps.Sum(e => e.CriticalSeconds) / 60.0;
            var headroomTerm = st.Headroom is { } h && h < 20 ? (20 - h) * 0.5 : 0;
            var peak = points.Select(p => p.Max).Where(v => v is not null).Select(v => v!.Value).DefaultIfEmpty(st.Temperature!.Value).Max();

            var score = hotMin + warmMin * 0.25 + throttleMin * 3 + throttleEvents + criticalMin * 5 + headroomTerm;
            var reasons = new List<EvidenceItem>();
            if (hotMin >= 1) reasons.Add(new("Stress.NearLimit", [Min(hotMin)]));
            if (throttleEvents > 0) reasons.Add(new("Stress.Throttle", [N(throttleEvents), Min(throttleMin)]));
            if (criticalMin > 0) reasons.Add(new("Stress.Critical", [Min(Math.Max(1, criticalMin))]));
            if (warmMin >= 1) reasons.Add(new("Stress.Warm", [Min(warmMin)]));
            // Compare the rounded value that's shown: never "0 °C above its limit".
            if (st.Headroom is { } hr)
                reasons.Add(Math.Round(hr) switch
                {
                    0 => new("Stress.AtLimitNow", [C(st.LimitingLimit?.Warning ?? st.Limit?.Warning ?? 0)]),
                    > 0 => new("Stress.Headroom", [D(hr)]),
                    _ => new("Stress.OverNow", [D(-hr)]),
                });
            reasons.Add(new("Stress.Peak", [C(peak)]));
            result.Add(new StressEntry(st.ComponentId, st.Name, st.Kind, Math.Round(score, 1), reasons));
        }
        // A part with score 0 wasn't stressed at all in the window: it isn't ranked (the dashboard then says so).
        return result.Where(e => e.Score > 0).OrderByDescending(e => e.Score).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
    }
}

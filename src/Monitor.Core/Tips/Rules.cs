using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using static PcHeatMonitor.Core.Tips.EvidenceArg;

namespace PcHeatMonitor.Core.Tips;

/// <summary>Helpers shared by the rules: time slices of the window and per-component series.</summary>
internal static class W
{
    public static IReadOnlyList<RuleSample> Last(RuleContext c, double seconds) =>
        c.Window.Where(s => (c.Now - s.Time).TotalSeconds <= seconds).ToList();

    /// <summary>True when the samples cover at least 80 % of the period (enough data to judge).</summary>
    public static bool Covers(IReadOnlyList<RuleSample> s, double seconds) =>
        s.Count >= 2 && (s[^1].Time - s[0].Time).TotalSeconds >= seconds * 0.8;

    public static ComponentStatus? Status(RuleSample s, string id) => s.Statuses.FirstOrDefault(x => x.ComponentId == id);
    public static ComponentSnapshot? Comp(RuleSample s, string id) => s.Snapshot.Components.FirstOrDefault(x => x.Id == id);

    public static IEnumerable<string> Components(RuleContext c, ComponentKind kind) =>
        c.Window.Count == 0 ? [] : c.Window[^1].Statuses.Where(s => s.Kind == kind).Select(s => s.ComponentId);

    public static List<double> Values(IEnumerable<RuleSample> s, string id, Func<ComponentStatus, double?> f) =>
        s.Select(x => Status(x, id)).Where(x => x is not null).Select(x => f(x!)).Where(v => v is not null).Select(v => v!.Value).ToList();

    public static double Avg(IReadOnlyCollection<double> v) => v.Count == 0 ? double.NaN : v.Average();

    public static string Name(RuleContext c, string id) =>
        c.Window.Count > 0 && Status(c.Window[^1], id) is { } s ? s.Name : id;

    /// <summary>Top programs from the most recent sample, using at least <paramref name="minCpu"/> %.</summary>
    public static IEnumerable<EvidenceItem> TopPrograms(RuleContext c, double minCpu = 2, int max = 3) =>
        (c.Window.LastOrDefault()?.TopPrograms ?? [])
            .Where(p => p.CpuPercent >= minCpu || p.GpuPercent >= minCpu)
            .Take(max)
            .Select(p => new EvidenceItem("TopProgram", [T(p.Program), Pct(p.CpuPercent)]));
}

// ---------------------------------------------------------------- 1
/// <summary>Thermal throttling: the part slowed itself down at its limit (from status + clocks, AMD-safe).</summary>
public sealed class ThrottlingRule : ITipRule
{
    public string Id => "Throttling";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        var window = W.Last(c, 600);
        var live = new HashSet<string>();
        foreach (var id in window.LastOrDefault()?.Statuses.Select(x => x.ComponentId) ?? [])
        {
            var states = window.Select(x => (x.Time, St: W.Status(x, id))).Where(x => x.St is not null).ToList();
            var throttled = states.Where(x => x.St!.Status == HeatStatus.Throttling).ToList();
            if (throttled.Count < 2 || (throttled[^1].Time - throttled[0].Time).TotalSeconds < s.ThrottleSeconds) continue;
            if ((c.Now - throttled[^1].Time).TotalSeconds > 60) continue;   // not current any more: episodes cover it

            var before = states.Where(x => x.Time < throttled[0].Time && x.St!.Clock is > 0).Select(x => x.St!.Clock!.Value).ToList();
            var during = throttled.Where(x => x.St!.Clock is > 0).Select(x => x.St!.Clock!.Value).ToList();
            var last = throttled[^1].St!;
            var evidence = new List<EvidenceItem>
            {
                new("ThrottleTime", [Sec((throttled[^1].Time - throttled[0].Time).TotalSeconds)]),
                new("AtLimit", [C(last.LimitingTemperature ?? last.Temperature ?? 0), C((last.LimitingLimit ?? last.Limit)?.Warning ?? 0)]),
            };
            if (before.Count > 0 && during.Count > 0)
                evidence.Add(new("ClockDrop", [MHz(before.Max()), MHz(during.Average()), Pct((1 - during.Average() / before.Max()) * 100)]));
            if (last.Load is { } load) evidence.Add(new("LoadDuring", [Pct(load)]));
            live.Add(id);
            yield return new Finding(Id, id, last.Kind, TipSeverity.Warning, TipSafety.SafeForAnyone, throttled[0].Time, throttled[^1].Time,
                evidence, [T(last.Name)], W.Values(window, id, x => x.Temperature));
        }

        // Recent episodes with real throttling (the user may have been away: overnight jobs).
        foreach (var e in c.Episodes.Where(e => e.ThrottledSeconds >= s.ThrottleSeconds && (c.Now - e.End).TotalHours <= 24 && !live.Contains(e.ComponentId))
                                     .GroupBy(e => e.ComponentId).Select(g => g.OrderByDescending(e => e.End).First()))
        {
            yield return new Finding(Id, e.ComponentId, e.Kind, TipSeverity.Warning, TipSafety.SafeForAnyone, e.Start, e.End,
                [new("ThrottleEpisode", [Sec(e.ThrottledSeconds), Sec(e.Duration.TotalSeconds), C(e.PeakTemperature)])],
                [T(e.ComponentName)]);
        }
    }
}

// ---------------------------------------------------------------- 2 + 3
/// <summary>Live bottleneck verdict for the dashboard card.</summary>
public enum BottleneckKind { None, CpuLimited, GpuLimited, Balanced }

public sealed record BottleneckVerdict(BottleneckKind Kind, double GpuLoad, double CpuTotal, double BusiestCore, string? BusiestCoreName);

public static class Bottleneck
{
    /// <summary>Classifies the last <paramref name="seconds"/> (CPU-limited, GPU-limited, balanced, or nothing running).</summary>
    public static BottleneckVerdict Classify(RuleContext c, TipSettings s, double seconds)
    {
        var window = W.Last(c, seconds);
        var cpu = window.LastOrDefault()?.Snapshot.First(ComponentKind.Cpu);
        var gpu = window.LastOrDefault()?.Snapshot.Components.Where(x => x.Kind == ComponentKind.Gpu)
            .OrderByDescending(x => x.Get(SensorRole.GpuLoad) ?? 0).FirstOrDefault();
        if (cpu is null || gpu is null || !W.Covers(window, seconds)) return new(BottleneckKind.None, 0, 0, 0, null);

        var gpuLoads = window.Select(x => W.Comp(x, gpu.Id)?.Get(SensorRole.GpuLoad)).Where(v => v is not null).Select(v => v!.Value).ToList();
        var totals = window.Select(x => W.Comp(x, cpu.Id)?.Get(SensorRole.CpuTotalLoad)).Where(v => v is not null).Select(v => v!.Value).ToList();
        // Average per core over the window, then the busiest core (games are often limited by one main thread).
        var perCore = window.SelectMany(x => W.Comp(x, cpu.Id)?.Sensors.Where(r => r.Role == SensorRole.CpuCoreLoad && r.Value is not null) ?? [])
            .GroupBy(r => r.Id).Select(g => (Name: g.First().Name, Avg: g.Average(r => r.Value!.Value))).OrderByDescending(x => x.Avg).ToList();
        var gpuAvg = W.Avg(gpuLoads);
        var totalAvg = W.Avg(totals);
        var busiest = perCore.FirstOrDefault();
        if (double.IsNaN(gpuAvg) || double.IsNaN(totalAvg)) return new(BottleneckKind.None, 0, 0, 0, null);

        var kind = gpuAvg < s.BottleneckMinGpuLoad ? BottleneckKind.None
                 : gpuAvg >= s.GpuBoundAtLeast ? BottleneckKind.GpuLimited
                 : gpuAvg < s.CpuBoundGpuBelow && (busiest.Avg >= s.CpuBoundCoreAtLeast || totalAvg >= s.CpuBoundTotalAtLeast) ? BottleneckKind.CpuLimited
                 : BottleneckKind.Balanced;
        return new(kind, Math.Round(gpuAvg), Math.Round(totalAvg), Math.Round(busiest.Avg), busiest.Name);
    }
}

/// <summary>CPU bottleneck: GPU waiting while the CPU (often one core) is maxed.</summary>
public sealed class CpuBottleneckRule : ITipRule
{
    public string Id => "CpuBottleneck";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        var v = Bottleneck.Classify(c, s, s.BottleneckSeconds);
        if (v.Kind != BottleneckKind.CpuLimited) yield break;
        var cpu = c.Window[^1].Snapshot.First(ComponentKind.Cpu)!;
        yield return new Finding(Id, cpu.Id, ComponentKind.Cpu, TipSeverity.Advice, TipSafety.SafeForAnyone,
            c.Now.AddSeconds(-s.BottleneckSeconds), c.Now,
            [
                new("BusiestCore", [T(v.BusiestCoreName ?? "?"), Pct(v.BusiestCore)]),
                new("CpuTotal", [Pct(v.CpuTotal)]),
                new("GpuLoad", [Pct(v.GpuLoad)]),
                .. W.TopPrograms(c, minCpu: 5),
            ]);
    }
}

/// <summary>GPU-bound: GPU near 100 % is expected; if it's also hot, capping FPS helps.</summary>
public sealed class GpuBoundRule : ITipRule
{
    public string Id => "GpuBound";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        var v = Bottleneck.Classify(c, s, s.BottleneckSeconds);
        if (v.Kind != BottleneckKind.GpuLimited) yield break;
        var gpu = c.Window[^1].Statuses.Where(x => x.Kind == ComponentKind.Gpu).OrderByDescending(x => x.Load ?? 0).First();
        var hot = gpu.Status >= HeatStatus.Warm;
        var evidence = new List<EvidenceItem> { new("GpuLoad", [Pct(v.GpuLoad)]) };
        if (gpu.Temperature is { } t) evidence.Add(new("TempNow", [C(t), C(gpu.Limit?.Warning ?? 0)]));
        yield return new Finding(Id, gpu.ComponentId, ComponentKind.Gpu, hot ? TipSeverity.Advice : TipSeverity.Info, TipSafety.SafeForAnyone,
            c.Now.AddSeconds(-s.BottleneckSeconds), c.Now, evidence, [T(gpu.Name)]);
    }
}

// ---------------------------------------------------------------- 4
/// <summary>Large GPU hotspot-to-core gap under load: a hint about cooler contact, not a diagnosis.</summary>
public sealed class HotspotGapRule : ITipRule
{
    public string Id => "HotspotGap";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        var window = W.Last(c, 120);
        foreach (var id in W.Components(c, ComponentKind.Gpu))
        {
            var gaps = new List<double>(); double core = 0, hs = 0, load = 0;
            foreach (var x in window)
            {
                var comp = W.Comp(x, id);
                if (comp?.Get(SensorRole.GpuHotspotTemp) is not { } h || comp.Get(SensorRole.GpuCoreTemp) is not { } k) continue;
                if ((comp.Get(SensorRole.GpuLoad) ?? 0) < s.HotspotGapMinLoad) continue;
                gaps.Add(h - k); core += k; hs += h; load += comp.Get(SensorRole.GpuLoad) ?? 0;
            }
            if (gaps.Count < 30 || gaps.Average() < s.HotspotGapAtLeast) continue;
            var n = gaps.Count;
            yield return new Finding(Id, id, ComponentKind.Gpu, TipSeverity.Advice, TipSafety.Careful, window[0].Time, c.Now,
                [
                    new("HotspotGap", [D(gaps.Average()), C(hs / n), C(core / n)]),
                    new("LoadDuring", [Pct(load / n)]),
                ],
                [T(W.Name(c, id))], gaps);
        }
    }
}

// ---------------------------------------------------------------- 5
/// <summary>Hot while (almost) idle: a background program, dust, fan curve or room temperature.</summary>
public sealed class HotIdleRule : ITipRule
{
    public string Id => "HotIdle";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        var window = W.Last(c, s.HotIdleSeconds);
        if (!W.Covers(window, s.HotIdleSeconds)) yield break;
        foreach (var id in window[^1].Statuses.Where(x => x.Kind is ComponentKind.Cpu or ComponentKind.Gpu).Select(x => x.ComponentId))
        {
            var heads = W.Values(window, id, x => x.Headroom);
            var loads = W.Values(window, id, x => x.Load);
            var temps = W.Values(window, id, x => x.Temperature);
            if (heads.Count < window.Count * 0.8 || loads.Count == 0) continue;
            if (heads.Max() > s.HotIdleHeadroom || loads.Average() > s.HotIdleMaxLoad) continue;
            var st = W.Status(window[^1], id)!;
            yield return new Finding(Id, id, st.Kind, TipSeverity.Advice, TipSafety.SafeForAnyone, window[0].Time, c.Now,
                [
                    new("TempWhileIdle", [C(temps.Average()), C(st.Limit?.Warning ?? 0), Pct(loads.Average()), Min(s.HotIdleSeconds / 60)]),
                    .. W.TopPrograms(c),
                ],
                [T(st.Name)], temps);
        }
    }
}

// ---------------------------------------------------------------- 6
/// <summary>Temperature rising unusually fast and ending near the limit: cooler or pump hint.</summary>
public sealed class FastHeatUpRule : ITipRule
{
    public string Id => "FastHeatUp";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        var window = W.Last(c, s.FastRiseSeconds);
        if (window.Count < 5) yield break;
        foreach (var id in window[^1].Statuses.Where(x => x.Kind is ComponentKind.Cpu or ComponentKind.Gpu).Select(x => x.ComponentId))
        {
            var temps = W.Values(window, id, x => x.Temperature);
            var st = W.Status(window[^1], id);
            if (temps.Count < 5 || st?.Temperature is not { } now || st.Headroom is not { } h) continue;
            var rise = now - temps.Min();
            if (rise < s.FastRiseDegrees || h > s.FastRiseNearLimit) continue;
            yield return new Finding(Id, id, st.Kind, TipSeverity.Warning, TipSafety.Careful, window[0].Time, c.Now,
                [
                    new("Rise", [D(rise), Sec((c.Now - window[0].Time).TotalSeconds), C(now), C(st.Limit?.Warning ?? 0)]),
                    .. st.Load is { } l ? [new EvidenceItem("LoadDuring", [Pct(l)])] : Array.Empty<EvidenceItem>(),
                ],
                [T(st.Name)], temps);
        }
    }
}

// ---------------------------------------------------------------- 7
/// <summary>SSD/NVMe above its own warning temperature.</summary>
public sealed class SsdHotRule : ITipRule
{
    public string Id => "SsdHot";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        var window = W.Last(c, s.SsdHotSeconds);
        if (!W.Covers(window, s.SsdHotSeconds)) yield break;
        foreach (var id in W.Components(c, ComponentKind.Storage))
        {
            var st = W.Status(window[^1], id);
            if (st?.Limit is not { } limit) continue;
            var temps = W.Values(window, id, x => x.Temperature);
            if (temps.Count < window.Count * 0.8 || temps.Count(t => t >= limit.Warning) < temps.Count * 0.9) continue;
            var evidence = new List<EvidenceItem> { new("AboveOwnLimit", [C(temps.Average()), C(limit.Warning), Sec(s.SsdHotSeconds)]) };
            var activity = W.Values(window, id, x => x.Load);
            if (activity.Count > 0) evidence.Add(new("DiskActivity", [Pct(activity.Average())]));
            yield return new Finding(Id, id, ComponentKind.Storage, TipSeverity.Advice, TipSafety.SafeForAnyone, window[0].Time, c.Now,
                evidence, [T(st.Name)], temps);
        }
    }
}

// ---------------------------------------------------------------- 8
/// <summary>RAM nearly full (and paging): programs slow down; close some or add RAM.</summary>
public sealed class RamPressureRule : ITipRule
{
    public string Id => "RamPressure";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        var window = W.Last(c, s.RamPressureSeconds);
        if (!W.Covers(window, s.RamPressureSeconds)) yield break;
        var ram = window[^1].Snapshot.Components.FirstOrDefault(x => x.Kind == ComponentKind.Memory && x.Get(SensorRole.MemoryLoad) is not null);
        if (ram is null) yield break;
        var loads = window.Select(x => W.Comp(x, ram.Id)?.Get(SensorRole.MemoryLoad)).Where(v => v is not null).Select(v => v!.Value).ToList();
        if (loads.Count == 0 || loads.Average() < s.RamPressureAtLeast) yield break;
        var used = ram.Get(SensorRole.MemoryUsed) ?? 0;
        var free = ram.Get(SensorRole.MemoryAvailable) ?? 0;
        var evidence = new List<EvidenceItem> { new("RamUsed", [Pct(loads.Average()), Gb(used), Gb(used + free)]) };
        var pageFile = window[^1].Snapshot.Components.Select(x => x.Get(SensorRole.VirtualMemoryLoad)).FirstOrDefault(v => v is not null);
        if (pageFile is >= 50) evidence.Add(new("PageFile", [Pct(pageFile.Value)]));
        evidence.AddRange(W.TopPrograms(c));
        yield return new Finding(Id, ram.Id, ComponentKind.Memory, TipSeverity.Advice, TipSafety.SafeForAnyone, window[0].Time, c.Now,
            evidence, Series: loads);
    }
}

// ---------------------------------------------------------------- 9
/// <summary>Who heated it up: the programs (with what they launched) that used the most during a hot episode.</summary>
public sealed class WhoHeatedItUpRule : ITipRule
{
    public string Id => "WhoHeatedItUp";

    /// <summary>PC Heat Monitor's own app and service ("PcHeatMonitor.exe", "PcHeatMonitor.Service.exe", "PC Heat Monitor").</summary>
    internal static bool IsOwnProcess(string name) =>
        name.StartsWith("PcHeatMonitor", StringComparison.OrdinalIgnoreCase)
        || name.Equals("PC Heat Monitor", StringComparison.OrdinalIgnoreCase);

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        var latest = c.Episodes.Where(e => (c.Now - e.End).TotalHours <= 24 && e.TopPrograms is { Count: > 0 })
            .GroupBy(e => e.ComponentId).Select(g => g.OrderByDescending(e => e.End).First());
        foreach (var e in latest)
        {
            // Never blame ourselves: drop the monitor's own processes, and a "program" that is only the monitor.
            var programs = e.TopPrograms!
                .Where(p => (e.Kind == ComponentKind.Gpu ? p.GpuPercent ?? p.CpuPercent : p.CpuPercent) >= s.WhoMinSharePercent)
                .Select(p => p with { Processes = [.. p.Processes.Where(x => !IsOwnProcess(x))] })
                .Where(p => p.Processes.Count > 0 && !IsOwnProcess(p.Program))
                .Take(3).ToList();
            if (programs.Count == 0) continue;
            var evidence = new List<EvidenceItem> { new("Episode", [Sec(e.Duration.TotalSeconds), C(e.PeakTemperature)]) };
            foreach (var p in programs)
                evidence.Add(new("ProgramShare", [T(p.Program), Pct(e.Kind == ComponentKind.Gpu ? p.GpuPercent ?? p.CpuPercent : p.CpuPercent),
                    T(string.Join(", ", p.Processes.Take(4)))]));
            yield return new Finding(Id, e.ComponentId, e.Kind, TipSeverity.Info, TipSafety.SafeForAnyone, e.Start, e.End,
                evidence, [T(e.ComponentName), T(programs[0].Program)]);
        }
    }
}

// ---------------------------------------------------------------- 10
/// <summary>Laptop on battery (or a power saver plan) while something is hot: power plan hint. Silent on desktops.</summary>
public sealed class PowerPlanRule : ITipRule
{
    public string Id => "PowerPlan";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        if (!c.OnBattery || c.Window.Count == 0) yield break;
        var hot = c.Window[^1].Statuses.Where(x => x.Status >= HeatStatus.Hot && x.Temperature is not null).OrderByDescending(x => x.Temperature).FirstOrDefault();
        if (hot is null) yield break;
        yield return new Finding(Id, hot.ComponentId, hot.Kind, TipSeverity.Advice, TipSafety.SafeForAnyone, c.Now, c.Now,
            [new("HotOnBattery", [T(hot.Name), C(hot.Temperature!.Value)])], [T(hot.Name)]);
    }
}

// ---------------------------------------------------------------- AI / heavy work
/// <summary>VRAM nearly full during GPU work: the job may spill into system RAM and slow down a lot.</summary>
public sealed class VramPressureRule : ITipRule
{
    public string Id => "VramPressure";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        var window = W.Last(c, 60);
        if (!W.Covers(window, 60)) yield break;
        foreach (var id in W.Components(c, ComponentKind.Gpu))
        {
            var comp = W.Comp(window[^1], id);
            // Integrated GPUs (e.g. this test PC's Radeon) report a small carve-out and use shared RAM: skip.
            if (comp?.Get(SensorRole.GpuVramTotal) is not { } total || total < 2048) continue;
            var pct = window.Select(x => W.Comp(x, id)).Where(x => x?.Get(SensorRole.GpuVramUsed) is not null)
                .Select(x => x!.Get(SensorRole.GpuVramUsed)!.Value / total * 100).ToList();
            var load = window.Select(x => W.Comp(x, id)?.Get(SensorRole.GpuLoad)).Where(v => v is not null).Select(v => v!.Value).ToList();
            if (pct.Count == 0 || pct.Average() < s.VramPressureAtLeast || W.Avg(load) < s.VramPressureMinGpuLoad) continue;
            yield return new Finding(Id, id, ComponentKind.Gpu, TipSeverity.Warning, TipSafety.SafeForAnyone, window[0].Time, c.Now,
                [
                    new("Vram", [Gb(comp.Get(SensorRole.GpuVramUsed)!.Value / 1024), Gb(total / 1024), Pct(pct.Average())]),
                    new("LoadDuring", [Pct(load.Average())]),
                ],
                [T(comp.Name)], pct);
        }
    }
}

/// <summary>Heat creep: temperature slowly rising through a long steady job (room heat, dust, fan curve).</summary>
public sealed class HeatCreepRule : ITipRule
{
    public string Id => "HeatCreep";

    public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s)
    {
        if (c.DayHistory is null) yield break;
        foreach (var (id, points) in c.DayHistory)
        {
            // The most recent run of steady heavy load (consecutive minutes with load ≥ threshold), ending now-ish.
            var run = new List<History.HistoryPoint>();
            foreach (var p in points.Reverse())
            {
                if ((c.Now - p.Time).TotalMinutes > (run.Count == 0 ? 10 : double.MaxValue)) break;
                if (p.Load is not { } l || l < s.HeatCreepMinLoad || p.Avg is null) { if (run.Count > 0) break; continue; }
                if (run.Count > 0 && (run[^1].Time - p.Time).TotalMinutes > 3) break;   // a gap ends the run
                run.Add(p);
            }
            run.Reverse();
            if (run.Count < 2 || (run[^1].Time - run[0].Time).TotalMinutes < s.HeatCreepMinutes) continue;

            // Least-squares slope of temperature over time, so a few noisy minutes don't decide it.
            var t0 = run[0].Time;
            var xs = run.Select(p => (p.Time - t0).TotalMinutes).ToList();
            var ys = run.Select(p => p.Avg!.Value).ToList();
            double mx = xs.Average(), my = ys.Average();
            var slope = xs.Zip(ys).Sum(q => (q.First - mx) * (q.Second - my)) / Math.Max(1e-9, xs.Sum(x => (x - mx) * (x - mx)));
            var minutes = xs[^1];
            var rise = slope * minutes;
            if (rise < s.HeatCreepDegrees) continue;
            var startTemp = my - slope * mx;
            yield return new Finding(Id, id, KindOf(c, id), TipSeverity.Advice, TipSafety.SafeForAnyone, run[0].Time, run[^1].Time,
                [new("Creep", [C(startTemp), C(startTemp + rise), Min(minutes), Pct(run.Average(p => p.Load!.Value))])],
                [T(W.Name(c, id))], ys);
        }
    }

    private static ComponentKind KindOf(RuleContext c, string id) =>
        c.Window.LastOrDefault()?.Statuses.FirstOrDefault(x => x.ComponentId == id)?.Kind ?? ComponentKind.Other;
}

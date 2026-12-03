using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.Tests;

/// <summary>Builds rule contexts by running a scenario through the real status evaluator and episode detector.</summary>
internal static class Ctx
{
    public static readonly DateTimeOffset T0 = new(2026, 3, 1, 21, 0, 0, TimeSpan.Zero);

    public static RuleContext Run(SyntheticScenario scenario, int seconds, Func<int, IReadOnlyList<ProgramUsage>>? programs = null,
        bool onBattery = false, IReadOnlyDictionary<string, IReadOnlyList<HistoryPoint>>? day = null)
    {
        var p = new SyntheticProvider(scenario);
        return Run(t => p.At(t, T0.AddSeconds(t)), seconds, programs, onBattery, day);
    }

    public static RuleContext Run(Func<int, Snapshot> at, int seconds, Func<int, IReadOnlyList<ProgramUsage>>? programs = null,
        bool onBattery = false, IReadOnlyDictionary<string, IReadOnlyList<HistoryPoint>>? day = null)
    {
        var ev = new StatusEvaluator();
        var ep = new EpisodeDetector();
        var window = new List<RuleSample>();
        var episodes = new List<HeatEpisode>();
        for (var t = 0; t < seconds; t++)
        {
            var snap = at(t);
            var st = ev.Evaluate(snap);
            episodes.AddRange(ep.Update(snap.Timestamp, st));
            window.Add(new RuleSample(snap.Timestamp, snap, st, programs?.Invoke(t)));
            if (window.Count > 900) window.RemoveAt(0);
        }
        return new RuleContext(T0.AddSeconds(seconds - 1), window, [.. episodes, .. ep.OpenEpisodes()], day, onBattery);
    }

    public static IReadOnlyList<Finding> Tips(RuleContext c) => new TipsEngine().Evaluate(c);

    /// <summary>A one-GPU snapshot with core/hotspot temps and load.</summary>
    public static Snapshot Gpu(int t, double core, double hotspot, double load, double vramUsed = 4000, double vramTotal = 16384) =>
        new(T0.AddSeconds(t),
        [
            new("/gpu/0", "Test GPU", ComponentKind.Gpu,
            [
                new("/gpu/0/t/0", "GPU Core", SensorKind.Temperature, core, SensorRole.GpuCoreTemp, new SensorLimit(90, null, LimitSource.Default)),
                new("/gpu/0/t/1", "GPU Hot Spot", SensorKind.Temperature, hotspot, SensorRole.GpuHotspotTemp, new SensorLimit(110, null, LimitSource.Default)),
                new("/gpu/0/l/0", "GPU Core", SensorKind.Load, load, SensorRole.GpuLoad),
                new("/gpu/0/c/0", "GPU Core", SensorKind.Clock, 2500, SensorRole.GpuCoreClock),
                new("/gpu/0/d/0", "GPU Memory Used", SensorKind.SmallData, vramUsed, SensorRole.GpuVramUsed),
                new("/gpu/0/d/1", "GPU Memory Total", SensorKind.SmallData, vramTotal, SensorRole.GpuVramTotal),
            ]),
        ]);
}

public class TipsRuleTests
{
    private static IEnumerable<Finding> Of(IReadOnlyList<Finding> f, string rule) => f.Where(x => x.RuleId == rule);

    [Fact]
    public void Throttling_gpu_gives_a_throttling_tip_with_the_clock_drop()
    {
        var f = Of(Ctx.Tips(Ctx.Run(SyntheticScenario.ThrottlingGpu, 400)), "Throttling").Single();
        Assert.Equal(ComponentKind.Gpu, f.Kind);
        var drop = f.Evidence.Single(e => e.Key == "ClockDrop");
        Assert.True(drop.Args[0].Number - drop.Args[1].Number >= 400, "clock before vs during");
        Assert.True(drop.Args[2].Number >= 15, "% lost");
        Assert.Equal(TipSeverity.Warning, f.Severity);
        Assert.NotNull(f.Series);
    }

    [Fact]
    public void Cpu_bound_game_gives_a_cpu_bottleneck_tip_naming_the_busy_core()
    {
        var tips = Ctx.Tips(Ctx.Run(SyntheticScenario.CpuBoundGame, 180));
        var f = Of(tips, "CpuBottleneck").Single();
        var core = f.Evidence.Single(e => e.Key == "BusiestCore");
        Assert.Equal("CPU Core #1", core.Args[0].Text);
        Assert.True(core.Args[1].Number >= 95);
        Assert.InRange(f.Evidence.Single(e => e.Key == "GpuLoad").Args[0].Number!.Value, 45, 65);
        Assert.Empty(Of(tips, "GpuBound"));
    }

    [Fact]
    public void Gpu_at_full_load_is_gpu_bound_not_cpu_bound()
    {
        var tips = Ctx.Tips(Ctx.Run(SyntheticScenario.AiJob, 180));
        Assert.Single(Of(tips, "GpuBound"));
        Assert.Empty(Of(tips, "CpuBottleneck"));
        var v = Bottleneck.Classify(Ctx.Run(SyntheticScenario.AiJob, 180), TipSettings.Recommended, 60);
        Assert.Equal(BottleneckKind.GpuLimited, v.Kind);
    }

    [Fact]
    public void Idle_pc_has_no_bottleneck_verdict()
    {
        Assert.Equal(BottleneckKind.None, Bottleneck.Classify(Ctx.Run(SyntheticScenario.HealthyIdle, 120), TipSettings.Recommended, 60).Kind);
    }

    [Fact]
    public void Large_hotspot_gap_under_load_is_a_careful_hint()
    {
        var f = Of(Ctx.Tips(Ctx.Run(t => Ctx.Gpu(t, 75, 103, 98), 120)), "HotspotGap").Single();
        Assert.Equal(TipSafety.Careful, f.Safety);
        Assert.Equal(28, f.Evidence.Single(e => e.Key == "HotspotGap").Args[0].Number);
    }

    [Fact]
    public void Hotspot_gap_is_ignored_at_low_load_or_when_normal()
    {
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(t => Ctx.Gpu(t, 45, 73, 20), 120)), "HotspotGap"));
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(t => Ctx.Gpu(t, 75, 88, 98), 120)), "HotspotGap"));
    }

    [Fact]
    public void Hot_idle_cpu_names_the_top_background_programs()
    {
        var programs = new ProgramUsage[] { new("Windows Update", ["TiWorker.exe"], 9), new("Chrome", ["chrome.exe"], 1) };
        var f = Of(Ctx.Tips(Ctx.Run(SyntheticScenario.HotIdle, 200, _ => programs)), "HotIdle").Single();
        Assert.Equal(ComponentKind.Cpu, f.Kind);
        Assert.Contains(f.Evidence, e => e.Key == "TopProgram" && e.Args[0].Text == "Windows Update");
        Assert.DoesNotContain(f.Evidence, e => e.Key == "TopProgram" && e.Args[0].Text == "Chrome");   // below 2 %
    }

    [Fact]
    public void Hot_but_busy_is_not_hot_idle()
    {
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(SyntheticScenario.CpuBoundGame, 300)), "HotIdle"));
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(SyntheticScenario.HealthyIdle, 300)), "HotIdle"));
    }

    [Fact]
    public void Fast_heat_up_near_the_limit_is_flagged_but_a_slow_rise_is_not()
    {
        var fast = Ctx.Tips(Ctx.Run(t => Ctx.Gpu(t, t < 100 ? 50 : Math.Min(50 + (t - 100) * 1.5, 80), 0, 99), 125));
        Assert.Single(Of(fast, "FastHeatUp"));
        var slow = Ctx.Tips(Ctx.Run(t => Ctx.Gpu(t, 50 + t * 0.1, 0, 99), 300));
        Assert.Empty(Of(slow, "FastHeatUp"));
    }

    [Fact]
    public void Nvme_above_its_own_warning_temperature()
    {
        var f = Of(Ctx.Tips(Ctx.Run(SyntheticScenario.HotNvme, 600)), "SsdHot").Single();
        var e = f.Evidence.Single(x => x.Key == "AboveOwnLimit");
        Assert.True(e.Args[0].Number > e.Args[1].Number);
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(SyntheticScenario.HealthyIdle, 120)), "SsdHot"));
    }

    [Fact]
    public void Ai_job_flags_ram_and_vram_pressure()
    {
        var tips = Ctx.Tips(Ctx.Run(SyntheticScenario.AiJob, 180));
        Assert.Single(Of(tips, "RamPressure"));
        var vram = Of(tips, "VramPressure").Single();
        Assert.True(vram.Evidence.Single(e => e.Key == "Vram").Args[2].Number >= 95);
    }

    [Fact]
    public void Integrated_gpu_with_a_small_carve_out_never_gets_a_vram_tip()
    {
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(t => Ctx.Gpu(t, 60, 70, 90, vramUsed: 500, vramTotal: 512), 120)), "VramPressure"));
    }

    [Fact]
    public void Who_heated_it_up_names_the_program_behind_a_hot_episode()
    {
        // Claude Code running a build: dotnet + node, grouped under the program that started them.
        var claude = new ProgramUsage("Claude Code", ["node.exe", "dotnet.exe", "MSBuild.exe"], 70, 5);
        var tips = Ctx.Tips(Ctx.Run(SyntheticScenario.ThrottlingGpu, 400, _ => [claude]) with { });
        // Episodes come from the service with programs attached; simulate one.
        var ctx = Ctx.Run(SyntheticScenario.HealthyIdle, 60) with
        {
            Episodes = [new HeatEpisode("/cpu/0", "Ryzen 5 5600GT", ComponentKind.Cpu, Ctx.T0.AddMinutes(-20), Ctx.T0.AddMinutes(-5), 92, HeatStatus.Hot, 0, 0,
                TopPrograms: [claude, new ProgramUsage("Chrome", ["chrome.exe"], 6)])],
        };
        var f = Of(Ctx.Tips(ctx), "WhoHeatedItUp").Single();
        Assert.Equal("Claude Code", f.TitleArgs![1].Text);
        var share = f.Evidence.Single(e => e.Key == "ProgramShare");    // Chrome (6 %) is below the 10 % share
        Assert.Equal(70, share.Args[1].Number);
        Assert.Contains("dotnet.exe", share.Args[2].Text);
        Assert.NotNull(tips);
    }

    [Fact]
    public void Gpu_episodes_rank_programs_by_gpu_share()
    {
        var ctx = Ctx.Run(SyntheticScenario.HealthyIdle, 60) with
        {
            Episodes = [new HeatEpisode("/gpu/0", "GPU", ComponentKind.Gpu, Ctx.T0.AddMinutes(-30), Ctx.T0.AddMinutes(-1), 88, HeatStatus.Hot, 0, 0,
                TopPrograms: [new ProgramUsage("Ollama", ["ollama.exe"], 4, 92)])],
        };
        var f = Of(Ctx.Tips(ctx), "WhoHeatedItUp").Single();
        Assert.Equal(92, f.Evidence.Single(e => e.Key == "ProgramShare").Args[1].Number);
    }

    [Fact]
    public void Power_plan_hint_only_on_battery_and_only_when_hot()
    {
        Assert.Single(Of(Ctx.Tips(Ctx.Run(SyntheticScenario.HotNvme, 600, onBattery: true)), "PowerPlan"));
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(SyntheticScenario.HotNvme, 600, onBattery: false)), "PowerPlan"));
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(SyntheticScenario.HealthyIdle, 60, onBattery: true)), "PowerPlan"));
    }

    private static Dictionary<string, IReadOnlyList<HistoryPoint>> Day(Func<int, double> temp, double load, int minutes = 60) => new()
    {
        ["/gpu/0"] = Enumerable.Range(0, minutes).Select(m =>
            new HistoryPoint(Ctx.T0.AddMinutes(-minutes + m + 1), temp(m) - 1, temp(m), temp(m) + 1, load, HeatStatus.Warm)).ToList(),
    };

    [Fact]
    public void Heat_creep_over_a_long_steady_job()
    {
        var ctx = Ctx.Run(t => Ctx.Gpu(t, 80, 95, 99), 30, day: Day(m => 74 + m * 0.12, 97));
        var f = Of(Ctx.Tips(ctx), "HeatCreep").Single();
        var e = f.Evidence.Single(x => x.Key == "Creep");
        Assert.InRange(e.Args[1].Number!.Value - e.Args[0].Number!.Value, 6.5, 7.5);
        Assert.True(e.Args[2].Number >= 55);
    }

    [Fact]
    public void No_heat_creep_when_flat_short_or_not_loaded()
    {
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(t => Ctx.Gpu(t, 80, 95, 99), 30, day: Day(_ => 78, 97))), "HeatCreep"));
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(t => Ctx.Gpu(t, 80, 95, 99), 30, day: Day(m => 74 + m * 0.3, 97, minutes: 30))), "HeatCreep"));
        Assert.Empty(Of(Ctx.Tips(Ctx.Run(t => Ctx.Gpu(t, 80, 95, 99), 30, day: Day(m => 60 + m * 0.2, 20))), "HeatCreep"));
    }

    [Fact]
    public void Healthy_pc_gets_no_warnings_or_advice()
    {
        Assert.All(Ctx.Tips(Ctx.Run(SyntheticScenario.HealthyIdle, 600)), f => Assert.Equal(TipSeverity.Info, f.Severity));
    }
}

public class TipsEvidenceTests
{
    public static TheoryData<SyntheticScenario, int> Scenarios()
    {
        var d = new TheoryData<SyntheticScenario, int>();
        foreach (var s in Enum.GetValues<SyntheticScenario>())
            foreach (var t in new[] { 30, 150, 400, 900 }) d.Add(s, t);
        return d;
    }

    /// <summary>"No tip without the measurements behind it", checked for every rule on every scenario.</summary>
    [Theory]
    [MemberData(nameof(Scenarios))]
    public void Every_finding_has_evidence_with_values_and_a_time_range(SyntheticScenario scenario, int seconds)
    {
        var engine = new TipsEngine();
        var programs = new ProgramUsage[] { new("Claude Code", ["node.exe", "dotnet.exe"], 40, 3) };
        var ctx = Ctx.Run(scenario, seconds, _ => programs, onBattery: true);
        foreach (var f in engine.Evaluate(ctx))
        {
            Assert.NotEmpty(f.Evidence);
            Assert.All(f.Evidence, e => Assert.NotEmpty(e.Args));
            Assert.All(f.Evidence.SelectMany(e => e.Args), a => Assert.True(a.Number is not null || !string.IsNullOrEmpty(a.Text)));
            Assert.True(f.From <= f.To);
        }
        Assert.Equal(0, engine.DroppedWithoutEvidence);
    }

    [Fact]
    public void A_rule_that_forgets_evidence_is_dropped()
    {
        var engine = new TipsEngine(rules: [new NoEvidenceRule()]);
        Assert.Empty(engine.Evaluate(Ctx.Run(SyntheticScenario.HealthyIdle, 5)));
        Assert.Equal(1, engine.DroppedWithoutEvidence);
    }

    private sealed class NoEvidenceRule : ITipRule
    {
        public string Id => "Broken";
        public IEnumerable<Finding> Evaluate(RuleContext c, TipSettings s) =>
            [new Finding(Id, "/x", ComponentKind.Cpu, TipSeverity.Warning, TipSafety.SafeForAnyone, c.Now, c.Now, [])];
    }

    private static Dictionary<string, string> Dict(string lang) => System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
        File.ReadAllText(Path.Combine(Repo.Root, "src", "Monitor.App", "Localization", $"Strings.{lang}.json")))!;

    /// <summary>Keys built at runtime (Tip.{rule}.*, Evidence.{key}, TipSetting.{name}) must exist in both languages.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    public void Every_rule_evidence_key_and_threshold_has_text(string lang)
    {
        var d = Dict(lang);
        foreach (var rule in TipsEngine.AllRules)
            foreach (var part in new[] { "Title", "Why", "Do" })
                Assert.True(d.ContainsKey($"Tip.{rule.Id}.{part}"), $"Tip.{rule.Id}.{part}");
        foreach (var p in typeof(TipSettings).GetProperties().Where(p => p.PropertyType == typeof(double)))
            Assert.True(d.ContainsKey($"TipSetting.{p.Name}"), $"TipSetting.{p.Name}");
        foreach (var s in Enum.GetValues<TipSafety>()) Assert.True(d.ContainsKey($"Safety.{s}"));

        // Evidence keys: collect everything the rules and the score produce over all scenarios and crafted cases.
        var keys = new HashSet<string>();
        var programs = new ProgramUsage[] { new("Claude Code", ["node.exe"], 40, 3) };
        foreach (var sc in Enum.GetValues<SyntheticScenario>())
            foreach (var t in new[] { 150, 400, 900 })
                foreach (var f in Ctx.Tips(Ctx.Run(sc, t, _ => programs, onBattery: true))) keys.UnionWith(f.Evidence.Select(e => e.Key));
        foreach (var f in Ctx.Tips(Ctx.Run(t => Ctx.Gpu(t, 75, 103, 98), 120))) keys.UnionWith(f.Evidence.Select(e => e.Key));
        var ep = Ctx.Run(SyntheticScenario.HealthyIdle, 60) with
        {
            Episodes = [new HeatEpisode("/c", "C", ComponentKind.Cpu, Ctx.T0.AddMinutes(-9), Ctx.T0, 90, HeatStatus.Throttling, 120, 5, TopPrograms: programs)],
        };
        foreach (var f in Ctx.Tips(ep)) keys.UnionWith(f.Evidence.Select(e => e.Key));
        keys.UnionWith(["Stress.NearLimit", "Stress.Throttle", "Stress.Critical", "Stress.Warm", "Stress.Headroom", "Stress.OverNow", "Stress.AtLimitNow", "Stress.Peak", "Creep"]);
        Assert.True(keys.Count >= 20, $"only {keys.Count} evidence keys exercised");
        foreach (var k in keys) Assert.True(d.ContainsKey($"Evidence.{k}"), $"Evidence.{k} missing in {lang}");
    }

    [Fact]
    public void Expert_actions_never_appear_without_saying_so()
    {
        // Only the hotspot rule mentions repasting, and its Do text must carry the warranty warning (checked in both languages).
        foreach (var lang in new[] { "en", "es" })
        {
            var dict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(Repo.Root, "src", "Monitor.App", "Localization", $"Strings.{lang}.json")))!;
            foreach (var (key, text) in dict.Where(kv => kv.Key.StartsWith("Tip.", StringComparison.Ordinal)))
            {
                // Actions ("What to do") that suggest repasting must carry the warranty warning; explanations may name the cause.
                var mentionsRepaste = text.Contains("paste", StringComparison.OrdinalIgnoreCase) || text.Contains("pasta", StringComparison.OrdinalIgnoreCase);
                if (mentionsRepaste && key.EndsWith(".Do", StringComparison.Ordinal)) Assert.Matches("(?i)warrant|garant", text);
                Assert.DoesNotMatch("(?i)overvolt|sobrevolt|disable .*protection|desactiv.*protecci", text);
            }
        }
    }
}

public class StressScoreTests
{
    [Fact]
    public void Throttling_gpu_ranks_first_with_reasons_that_match_the_numbers()
    {
        var p = new SyntheticProvider(SyntheticScenario.ThrottlingGpu);
        var ev = new StatusEvaluator();
        var ep = new EpisodeDetector();
        var history = new Dictionary<string, List<HistoryPoint>>();
        var episodes = new List<HeatEpisode>();
        IReadOnlyList<ComponentStatus> last = [];
        for (var t = 0; t < 1200; t++)
        {
            var snap = p.At(t, Ctx.T0.AddSeconds(t));
            last = ev.Evaluate(snap);
            episodes.AddRange(ep.Update(snap.Timestamp, last));
            foreach (var s in last)
            {
                if (!history.TryGetValue(s.ComponentId, out var list)) history[s.ComponentId] = list = [];
                list.Add(new HistoryPoint(snap.Timestamp, s.Temperature, s.Temperature, s.Temperature, s.Load, s.Status));
            }
        }
        episodes.AddRange(ep.OpenEpisodes());
        var ranked = StressScore.Rank(last, history.ToDictionary(k => k.Key, v => (IReadOnlyList<HistoryPoint>)v.Value), episodes, Ctx.T0, 1);

        Assert.Equal("/synthetic/gpu/0", ranked[0].ComponentId);
        var throttle = ranked[0].Reasons.Single(r => r.Key == "Stress.Throttle");
        Assert.Equal(1, throttle.Args[0].Number);                                                            // one episode
        Assert.Equal(Math.Round(episodes.Single(e => e.Kind == ComponentKind.Gpu).ThrottledSeconds / 60.0), throttle.Args[1].Number);
        Assert.All(ranked.Skip(1), r => Assert.True(ranked[0].Score > r.Score));
        Assert.All(ranked, r => Assert.True(r.Score > 0));                                                    // score 0: not ranked
        Assert.DoesNotContain(ranked, r => r.Kind == ComponentKind.Memory);                                   // no temperature: not ranked

        // Deterministic: same input, same order.
        var again = StressScore.Rank(last, history.ToDictionary(k => k.Key, v => (IReadOnlyList<HistoryPoint>)v.Value), episodes, Ctx.T0, 1);
        Assert.Equal(ranked.Select(r => r.ComponentId), again.Select(r => r.ComponentId));
    }
}

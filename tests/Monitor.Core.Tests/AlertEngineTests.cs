using PcHeatMonitor.Core.Alerts;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Tests;

/// <summary>Alert behaviour over synthetic timelines (one evaluation per second, like the app).</summary>
public class AlertEngineTests
{
    private static readonly DateTimeOffset T0 = new(2026, 2, 1, 20, 0, 0, TimeSpan.Zero);

    /// <summary>A GPU status with the given temperature against a 90 °C limit.</summary>
    private static ComponentStatus Gpu(double temp, HeatStatus? status = null, string id = "/gpu/0", ComponentKind kind = ComponentKind.Gpu,
        StatusReason reason = StatusReason.None, double clock = 2500, double limit = 90)
    {
        var st = status ?? (temp >= limit + 3 ? HeatStatus.Critical : limit - temp <= 8 ? HeatStatus.Hot : limit - temp <= 20 ? HeatStatus.Warm : HeatStatus.Fine);
        return new ComponentStatus(id, id, kind, st, reason, temp, "GPU Core", SensorRole.GpuCoreTemp,
            new SensorLimit(limit, null, LimitSource.Default), 99, clock, 250, 2000);
    }

    /// <summary>Runs <paramref name="seconds"/> evaluations; <paramref name="at"/> gives the statuses for second t.</summary>
    private static List<Alert> Run(AlertEngine e, int seconds, Func<int, IReadOnlyList<ComponentStatus>> at,
        Func<int, AlertContext>? ctx = null, int startAt = 0)
    {
        var alerts = new List<Alert>();
        for (var t = startAt; t < startAt + seconds; t++)
            alerts.AddRange(e.Evaluate(T0.AddSeconds(t), at(t), null, ctx?.Invoke(t) ?? new AlertContext()));
        return alerts;
    }

    [Fact]
    public void A_90_second_hot_spell_gives_exactly_one_alert()
    {
        var alerts = Run(new AlertEngine(), 400, t => [Gpu(t is >= 60 and < 150 ? 87 : 65)]);
        var a = Assert.Single(alerts);
        var item = Assert.Single(a.Items);
        Assert.Equal(AlertType.Hot, item.Type);
        Assert.Equal(87, item.Temperature);
        Assert.True(item.Duration >= TimeSpan.FromSeconds(60));
        Assert.Equal(T0.AddSeconds(60 + 60 + 5), a.Time);   // 60 s sustain + 5 s merge window
    }

    [Fact]
    public void A_short_hot_spell_gives_none()
    {
        Assert.Empty(Run(new AlertEngine(), 300, t => [Gpu(t is >= 60 and < 110 ? 88 : 65)]));
    }

    [Fact]
    public void Flapping_around_the_threshold_gives_one_alert_not_many()
    {
        // 84.5 / 85.5 every second around the 85 °C threshold (limit 90 − 5) for 30 minutes.
        var alerts = Run(new AlertEngine(), 1800, t => [Gpu(t % 2 == 0 ? 85.5 : 84.5)]);
        Assert.Single(alerts);
    }

    [Fact]
    public void Three_hours_at_the_limit_during_an_ai_job_alert_once()
    {
        var alerts = Run(new AlertEngine(), 3 * 3600, t => [Gpu(87)]);
        Assert.Single(alerts);
    }

    [Fact]
    public void After_cooling_down_it_can_alert_again_but_not_within_the_cooldown()
    {
        var e = new AlertEngine();
        // Hot 0–120, cool 120–300 (rearmed), hot again 300–420: still inside the 15-min cooldown → no 2nd alert.
        var early = Run(e, 600, t => [Gpu(t < 120 || t is >= 300 and < 420 ? 87 : 70)]);
        Assert.Single(early);
        // Hot again 20 minutes after the first alert → second alert.
        var later = Run(e, 300, t => [Gpu(87)], startAt: 1200);
        Assert.Single(later);
    }

    [Fact]
    public void Escalation_to_throttling_passes_the_cooldown_but_the_same_type_does_not()
    {
        var e = new AlertEngine();
        // Hot from 0 s; throttling from 200 s (still inside the 15-min cooldown of the Hot alert).
        var alerts = Run(e, 600, t => [t < 200 ? Gpu(87, clock: 2600) : Gpu(89.5, HeatStatus.Throttling, clock: 2100)]);
        Assert.Equal([AlertType.Hot, AlertType.Throttling], alerts.Select(a => Assert.Single(a.Items).Type));
    }

    [Fact]
    public void A_restart_during_an_ongoing_hot_spell_does_not_alert_again()
    {
        // First run alerts once; the "app restarts" (new engine) while the GPU is still hot.
        var first = Run(new AlertEngine(), 200, t => [Gpu(87)]);
        var alert = Assert.Single(first);
        var restarted = new AlertEngine();
        restarted.Seed([alert], T0.AddSeconds(200));
        Assert.Empty(Run(restarted, 600, t => [Gpu(87)], startAt: 200));
        // …but after cooling down and the cooldown, it can alert again as usual.
        Assert.Single(Run(restarted, 600, t => [Gpu(t < 1300 ? 70 : 87)], startAt: 1000));
    }

    [Fact]
    public void Hourly_cap_holds_across_components()
    {
        var e = new AlertEngine(AlertSettings.Recommended with { MaxPerHour = 2, CooldownMinutes = 0 });
        // Four GPUs get hot one after another, 3 minutes apart.
        IReadOnlyList<ComponentStatus> At(int t) =>
            Enumerable.Range(0, 4).Select(i => Gpu(t >= i * 180 ? 87 : 60, id: $"/gpu/{i}")).ToList();
        Assert.Equal(2, Run(e, 900, At).Count);
    }

    [Fact]
    public void Parts_that_heat_up_together_are_merged()
    {
        var alerts = Run(new AlertEngine(), 200, t =>
            [Gpu(t >= 10 ? 87 : 60), Gpu(t >= 12 ? 92 : 60, id: "/cpu/0", kind: ComponentKind.Cpu, limit: 95)]);
        var a = Assert.Single(alerts);
        Assert.Equal(2, a.Items.Count);
    }

    [Fact]
    public void Critical_is_immediate_and_bypasses_game_mode_pause_and_cooldown()
    {
        var e = new AlertEngine();
        var ctx = new AlertContext(FullscreenAppRunning: true, PausedUntil: T0.AddHours(1));
        var alerts = Run(e, 30, t => [Gpu(t >= 5 ? 94 : 80)], _ => ctx);
        var a = Assert.Single(alerts);
        Assert.Equal(AlertSeverity.Critical, a.Severity);
        Assert.Equal(T0.AddSeconds(5), a.Time);
    }

    [Fact]
    public void Critical_does_not_repeat_until_it_has_been_below_critical_for_a_minute()
    {
        var e = new AlertEngine();
        // Critical, dips for 20 s, critical again → one alert. Then 2 minutes cooler, critical → second alert.
        var alerts = Run(e, 400, t => [Gpu(t is (>= 10 and < 40) or (>= 60 and < 80) or >= 300 ? 94 : 85)]);
        Assert.Equal(2, alerts.Count(a => a.Severity == AlertSeverity.Critical));
    }

    [Fact]
    public void Game_mode_holds_warnings_and_summarises_them_after_the_game()
    {
        var e = new AlertEngine();
        var alerts = Run(e, 900, t => [Gpu(t is >= 30 and < 600 ? 87 : 70)], t => new AlertContext(FullscreenAppRunning: t < 700));
        var a = Assert.Single(alerts);
        Assert.True(a.HeldSummary);
        Assert.Equal(T0.AddSeconds(700), a.Time);
        Assert.Equal(AlertType.Hot, Assert.Single(a.Items).Type);
    }

    [Fact]
    public void Throttling_alerts_even_in_game_mode_with_clock_evidence()
    {
        var e = new AlertEngine();
        var alerts = Run(e, 200, t => [t < 60 ? Gpu(88, clock: 2600) : Gpu(89.5, HeatStatus.Throttling, clock: 2080)],
            _ => new AlertContext(FullscreenAppRunning: true));
        var item = Assert.Single(Assert.Single(alerts).Items);
        Assert.Equal(AlertType.Throttling, item.Type);
        Assert.Equal(20, item.ClockDropPercent);
    }

    [Fact]
    public void A_ryzen_at_its_design_limit_does_not_alert_unless_it_throttles()
    {
        var cpu = (int t) => new ComponentStatus("/amdcpu/0", "AMD Ryzen 9 7950X", ComponentKind.Cpu, HeatStatus.Hot, StatusReason.AtDesignLimit,
            95, "Core (Tctl/Tdie)", SensorRole.CpuPackageTemp, new SensorLimit(95, null, LimitSource.Default), 100, 5000, 200, null);
        Assert.Empty(Run(new AlertEngine(), 1800, t => [cpu(t)]));
    }

    [Fact]
    public void Fast_heat_up_near_the_limit_alerts_but_a_fast_rise_to_a_comfortable_temperature_does_not()
    {
        var near = Run(new AlertEngine(), 120, t => [Gpu(t < 30 ? 50 : Math.Min(50 + (t - 30) * 1.5, 80))]);
        Assert.Contains(near.SelectMany(a => a.Items), i => i.Type == AlertType.FastHeatUp && i.Rise >= 25);

        var comfy = Run(new AlertEngine(), 120, t => [Gpu(t < 30 ? 35 : Math.Min(35 + (t - 30) * 1.5, 65))]);
        Assert.Empty(comfy);
    }

    [Fact]
    public void Pause_and_disabled_kinds_and_alerts_off_are_respected()
    {
        Assert.Empty(Run(new AlertEngine(), 300, t => [Gpu(87)], _ => new AlertContext(PausedUntil: T0.AddHours(1))));
        Assert.Empty(Run(new AlertEngine(AlertSettings.Recommended with { Gpu = false }), 300, t => [Gpu(87)]));
        Assert.Empty(Run(new AlertEngine(AlertSettings.Recommended with { Enabled = false }), 300, t => [Gpu(95)]));
    }

    [Fact]
    public void Settings_changes_apply_live()
    {
        var e = new AlertEngine();
        Assert.Empty(Run(e, 200, t => [Gpu(82)]));                       // 8 °C below the limit: not hot by default (5)
        e.Settings = e.Settings with { HotHeadroom = 10 };
        Assert.Single(Run(e, 200, t => [Gpu(82)], startAt: 200));
    }

    [Fact]
    public void Service_lost_and_sensor_lost_are_reported_once()
    {
        var e = new AlertEngine();
        var alerts = Run(e, 300, t => t < 100 ? [Gpu(60)] : [], t => new AlertContext(ServiceConnected: t < 100));
        Assert.Single(alerts.SelectMany(a => a.Items), i => i.Type == AlertType.ServiceLost);

        var e2 = new AlertEngine();
        var lost = Run(e2, 300, t => [t < 100 ? Gpu(60) : Gpu(60) with { Temperature = null, Status = HeatStatus.Unknown }]);
        Assert.Single(lost.SelectMany(a => a.Items), i => i.Type == AlertType.SensorLost);
    }

    [Fact]
    public void Synthetic_throttling_gpu_through_the_real_status_evaluator_gives_one_or_two_alerts()
    {
        var p = new SyntheticProvider(SyntheticScenario.ThrottlingGpu);
        var ev = new StatusEvaluator();
        var e = new AlertEngine();
        var alerts = new List<Alert>();
        for (var t = 0; t < 3600; t++)
        {
            var snap = p.At(t);
            alerts.AddRange(e.Evaluate(snap.Timestamp, ev.Evaluate(snap), snap, new AlertContext()));
        }
        Assert.InRange(alerts.Count, 1, 2);
        var items = alerts.SelectMany(a => a.Items).ToList();
        Assert.Contains(items, i => i.Type == AlertType.Throttling && i.ClockDropPercent >= 15);
        Assert.All(items, i => Assert.Equal(ComponentKind.Gpu, i.Kind));
        Assert.Contains(items, i => i.HotspotGap >= 15);
    }

    [Fact]
    public void Replayed_gaming_session_gives_zero_to_two_alerts()
    {
        // Record 30 min of a CPU-bound game with the real recorder, then replay the file through the full
        // pipeline (replay → status → alerts). A real recorded session replaces this once sensors run elevated.
        var dir = Directory.CreateTempSubdirectory("phm-replay-").FullName;
        try
        {
            var path = Path.Combine(dir, "game.jsonl");
            var source = new SyntheticProvider(SyntheticScenario.CpuBoundGame);
            using (var rec = new SessionRecorder(path))
                for (var t = 0; t < 1800; t++) rec.Append(source.At(t));

            using var replay = new ReplayProvider(path, loop: false);
            var ev = new StatusEvaluator();
            var e = new AlertEngine();
            var alerts = new List<Alert>();
            while (!replay.Finished)
            {
                var snap = replay.Sample();
                alerts.AddRange(e.Evaluate(snap.Timestamp, ev.Evaluate(snap), snap, new AlertContext(FullscreenAppRunning: true)));
            }
            Assert.InRange(alerts.Count, 0, 2);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(SyntheticScenario.HealthyIdle)]
    [InlineData(SyntheticScenario.CpuBoundGame)]
    [InlineData(SyntheticScenario.HotIdle)]
    public void Normal_sessions_give_no_alerts(SyntheticScenario scenario)
    {
        var p = new SyntheticProvider(scenario);
        var ev = new StatusEvaluator();
        var e = new AlertEngine();
        var count = 0;
        for (var t = 0; t < 3600; t++)
        {
            var snap = p.At(t);
            count += e.Evaluate(snap.Timestamp, ev.Evaluate(snap), snap, new AlertContext()).Count;
        }
        Assert.Equal(0, count);
    }
}

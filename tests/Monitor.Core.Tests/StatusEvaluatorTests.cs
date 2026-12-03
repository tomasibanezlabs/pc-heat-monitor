using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Tests;

public class StatusEvaluatorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>A one-CPU snapshot with the given values (limit 95 °C, default source).</summary>
    internal static Snapshot Cpu(double t, double? temp, double clock = 4500, double load = 100,
        string name = "AMD Ryzen 9 7950X 16-Core Processor", SensorLimit? limit = null) =>
        new(T0.AddSeconds(t),
        [
            new("/amdcpu/0", name, ComponentKind.Cpu,
            [
                new("/amdcpu/0/temperature/2", "Core (Tctl/Tdie)", SensorKind.Temperature, temp, SensorRole.CpuPackageTemp,
                    limit ?? new SensorLimit(95, null, LimitSource.Default)),
                new("/amdcpu/0/load/0", "CPU Total", SensorKind.Load, load, SensorRole.CpuTotalLoad),
                new("/amdcpu/0/clock/1", "Core #1", SensorKind.Clock, clock, SensorRole.CpuCoreClock),
            ]),
        ]);

    private static ComponentStatus Run(StatusEvaluator ev, IEnumerable<Snapshot> snaps)
    {
        ComponentStatus? last = null;
        foreach (var s in snaps) last = ev.Evaluate(s)[0];
        return last!;
    }

    private static IReadOnlyList<ComponentStatus> RunScenario(SyntheticScenario sc, int seconds)
    {
        var p = new SyntheticProvider(sc);
        var ev = new StatusEvaluator();
        IReadOnlyList<ComponentStatus> last = [];
        for (var t = 0; t <= seconds; t++) last = ev.Evaluate(p.At(t));
        return last;
    }

    [Fact]
    public void Healthy_idle_is_fine_and_ram_has_no_status()
    {
        var s = RunScenario(SyntheticScenario.HealthyIdle, 120);
        Assert.Equal(HeatStatus.Fine, s.Single(x => x.Kind == ComponentKind.Cpu).Status);
        Assert.Equal(HeatStatus.Fine, s.Single(x => x.Kind == ComponentKind.Gpu).Status);
        Assert.Equal(HeatStatus.Fine, s.Single(x => x.Kind == ComponentKind.Storage).Status);
        var ram = s.Single(x => x.Kind == ComponentKind.Memory);
        Assert.Equal(HeatStatus.Unknown, ram.Status);
        Assert.NotNull(ram.Load);
    }

    [Fact]
    public void Gpu_throttling_is_detected_from_clock_drop_at_the_limit()
    {
        Assert.NotEqual(HeatStatus.Throttling, RunScenario(SyntheticScenario.ThrottlingGpu, 60).Single(x => x.Kind == ComponentKind.Gpu).Status);
        var gpu = RunScenario(SyntheticScenario.ThrottlingGpu, 400).Single(x => x.Kind == ComponentKind.Gpu);
        Assert.Equal(HeatStatus.Throttling, gpu.Status);
        Assert.Equal(StatusReason.ClockDropAtLimit, gpu.Reason);
    }

    [Fact]
    public void Long_throttling_does_not_disappear_after_the_lookback_window()
    {
        // Regression: the "recent peak clock" used to slide down to the throttled clock after 3 minutes.
        var gpu = RunScenario(SyntheticScenario.ThrottlingGpu, 2400).Single(x => x.Kind == ComponentKind.Gpu);
        Assert.Equal(HeatStatus.Throttling, gpu.Status);
    }

    [Fact]
    public void Status_comes_from_the_sensor_closest_to_its_limit_but_the_shown_temperature_stays_stable()
    {
        // Regression: when the GPU hotspot (110/110) overtook the core (90/90) as the limiting sensor, the card
        // and history jumped from 90 to 110 °C. Now: shown = core, status/headroom = limiting sensor.
        var early = RunScenario(SyntheticScenario.ThrottlingGpu, 120).Single(x => x.Kind == ComponentKind.Gpu);
        var late = RunScenario(SyntheticScenario.ThrottlingGpu, 900).Single(x => x.Kind == ComponentKind.Gpu);
        Assert.Equal(SensorRole.GpuCoreTemp, early.TemperatureRole);
        Assert.Equal(SensorRole.GpuCoreTemp, late.TemperatureRole);
        Assert.InRange(late.Temperature!.Value, 88, 91);
        Assert.Equal(SensorRole.GpuHotspotTemp, late.LimitingRole);
        Assert.True(late.LimitedByOtherSensor);
        Assert.True(late.Headroom <= 1);
        Assert.Equal(HeatStatus.Throttling, late.Status);
    }

    [Fact]
    public void Hot_nvme_is_hot_but_not_critical()
    {
        var nvme = RunScenario(SyntheticScenario.HotNvme, 600).Single(x => x.Kind == ComponentKind.Storage);
        Assert.Equal(HeatStatus.Hot, nvme.Status);
    }

    [Fact]
    public void Hot_idle_cpu_is_warm()
    {
        var cpu = RunScenario(SyntheticScenario.HotIdle, 120).Single(x => x.Kind == ComponentKind.Cpu);
        Assert.Equal(HeatStatus.Warm, cpu.Status);
        Assert.InRange(cpu.Headroom!.Value, 12, 20);
    }

    [Fact]
    public void Ryzen_at_its_design_limit_is_hot_and_explained_not_critical()
    {
        var s = Run(new StatusEvaluator(), Enumerable.Range(0, 60).Select(t => Cpu(t, 95)));
        Assert.Equal(HeatStatus.Hot, s.Status);
        Assert.Equal(StatusReason.AtDesignLimit, s.Reason);
    }

    [Fact]
    public void Above_the_limit_is_critical_immediately_and_needs_to_cool_to_leave()
    {
        var ev = new StatusEvaluator();
        Run(ev, Enumerable.Range(0, 20).Select(t => Cpu(t, 80)));
        Assert.Equal(HeatStatus.Critical, ev.Evaluate(Cpu(20, 98.5))[0].Status);       // 95 + 3
        Assert.Equal(HeatStatus.Critical, ev.Evaluate(Cpu(21, 96.5))[0].Status);       // hysteresis holds it
        Assert.NotEqual(HeatStatus.Critical, ev.Evaluate(Cpu(22, 94))[0].Status);
    }

    [Fact]
    public void A_one_second_spike_does_not_change_the_status()
    {
        var ev = new StatusEvaluator();
        Run(ev, Enumerable.Range(0, 30).Select(t => Cpu(t, 60, load: 30)));
        Assert.Equal(HeatStatus.Fine, ev.Evaluate(Cpu(30, 90, load: 30))[0].Status);
    }

    [Fact]
    public void Hovering_around_the_hot_threshold_does_not_flap()
    {
        var ev = new StatusEvaluator();
        Run(ev, Enumerable.Range(0, 30).Select(t => Cpu(t, 89)));     // headroom 6 → Hot
        var statuses = Enumerable.Range(30, 120)
            .Select(t => ev.Evaluate(Cpu(t, t % 2 == 0 ? 86.0 : 88.5))[0].Status)   // around 87 = Hot threshold
            .ToList();
        Assert.All(statuses, s => Assert.Equal(HeatStatus.Hot, s));
    }

    [Fact]
    public void Clock_drop_without_heat_or_without_load_is_not_throttling()
    {
        var cool = Run(new StatusEvaluator(), Enumerable.Range(0, 120).Select(t => Cpu(t, 70, clock: t < 60 ? 4500 : 3000)));
        Assert.NotEqual(HeatStatus.Throttling, cool.Status);
        var idle = Run(new StatusEvaluator(), Enumerable.Range(0, 120).Select(t => Cpu(t, 94, clock: t < 60 ? 4500 : 3000, load: 20)));
        Assert.NotEqual(HeatStatus.Throttling, idle.Status);
    }

    [Fact]
    public void Cpu_throttling_needs_to_be_sustained()
    {
        var ev = new StatusEvaluator();
        Run(ev, Enumerable.Range(0, 60).Select(t => Cpu(t, 94.5)));
        Assert.NotEqual(HeatStatus.Throttling, Run(ev, Enumerable.Range(60, 3).Select(t => Cpu(t, 94.5, clock: 3800))).Status);
        Assert.Equal(HeatStatus.Throttling, Run(ev, Enumerable.Range(63, 10).Select(t => Cpu(t, 94.5, clock: 3800))).Status);
    }

    [Fact]
    public void No_temperature_reading_is_unknown()
    {
        var s = new StatusEvaluator().Evaluate(Cpu(0, null))[0];
        Assert.Equal(HeatStatus.Unknown, s.Status);
        Assert.Equal(StatusReason.NoTemperature, s.Reason);
        Assert.Equal(100, s.Load);
    }

    [Fact]
    public void Overrides_replace_default_limits_only()
    {
        var o = new LimitOverrides { Warning = { [SensorRole.CpuPackageTemp] = 90 } };
        var def = o.Apply(Cpu(0, 80)).Components[0].Find(SensorRole.CpuPackageTemp)!.Limit!;
        Assert.Equal(90, def.Warning);
        Assert.Equal(LimitSource.Configured, def.Source);

        var hw = o.Apply(Cpu(0, 80, limit: new SensorLimit(100, null, LimitSource.Hardware))).Components[0].Find(SensorRole.CpuPackageTemp)!.Limit!;
        Assert.Equal(100, hw.Warning);
    }
}

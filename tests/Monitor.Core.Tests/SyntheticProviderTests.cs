using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;

namespace PcHeatMonitor.Tests;

public class SyntheticProviderTests
{
    private static Snapshot At(SyntheticScenario s, double seconds) => new SyntheticProvider(s).At(seconds);
    private static ComponentSnapshot Cpu(Snapshot s) => s.First(ComponentKind.Cpu)!;
    private static ComponentSnapshot Gpu(Snapshot s) => s.First(ComponentKind.Gpu)!;

    [Theory]
    [InlineData(SyntheticScenario.HealthyIdle)]
    [InlineData(SyntheticScenario.CpuBoundGame)]
    [InlineData(SyntheticScenario.ThrottlingGpu)]
    [InlineData(SyntheticScenario.HotIdle)]
    [InlineData(SyntheticScenario.HotNvme)]
    [InlineData(SyntheticScenario.AiJob)]
    public void Every_scenario_gives_plausible_values_for_an_hour(SyntheticScenario scenario)
    {
        for (var t = 0; t <= 3600; t += 7)
        {
            var snap = At(scenario, t);
            Assert.Equal(5, snap.Components.Count);
            foreach (var r in snap.Components.SelectMany(c => c.Sensors))
            {
                Assert.NotNull(r.Value);
                switch (r.Kind)
                {
                    case SensorKind.Temperature: Assert.InRange(r.Value!.Value, 20, 115); break;
                    case SensorKind.Load: Assert.InRange(r.Value!.Value, 0, 100); break;
                    default: Assert.True(r.Value >= 0, $"{r.Name} negative"); break;
                }
            }
        }
    }

    [Fact]
    public void Same_scenario_and_time_is_deterministic()
    {
        var a = At(SyntheticScenario.ThrottlingGpu, 123.4);
        var b = At(SyntheticScenario.ThrottlingGpu, 123.4);
        Assert.Equal(
            a.Components.SelectMany(c => c.Sensors).Select(s => s.Value),
            b.Components.SelectMany(c => c.Sensors).Select(s => s.Value));
    }

    [Fact]
    public void Healthy_idle_is_cool()
    {
        var s = At(SyntheticScenario.HealthyIdle, 300);
        Assert.All(s.Components, c => Assert.True((c.HottestTemperature() ?? 0) < 55));
        Assert.True(Cpu(s).Get(SensorRole.CpuTotalLoad) < 10);
    }

    [Fact]
    public void Cpu_bound_game_pins_one_core_while_gpu_waits()
    {
        var s = At(SyntheticScenario.CpuBoundGame, 300);
        var cores = Cpu(s).All(SensorRole.CpuCoreLoad).ToList();
        Assert.Equal(SyntheticProvider.CoreCount, cores.Count);
        Assert.True(cores.Max() >= 95, "one core near 100 %");
        Assert.True(Cpu(s).Get(SensorRole.CpuTotalLoad) < 60, "total CPU load is moderate");
        Assert.InRange(Gpu(s).Get(SensorRole.GpuLoad)!.Value, 45, 65);
    }

    [Fact]
    public void Throttling_gpu_sits_at_its_limit_and_loses_clock_and_power()
    {
        var before = Gpu(At(SyntheticScenario.ThrottlingGpu, 60));
        var after = Gpu(At(SyntheticScenario.ThrottlingGpu, 400));
        var limit = after.Find(SensorRole.GpuCoreTemp)!.Limit!.Warning;

        Assert.True(after.Get(SensorRole.GpuCoreTemp) >= limit - 1, "at its slowdown temperature");
        Assert.True(after.Get(SensorRole.GpuLoad) >= 97, "still fully loaded");
        Assert.True(before.Get(SensorRole.GpuCoreClock) - after.Get(SensorRole.GpuCoreClock) >= 400, "clock dropped");
        Assert.True(before.Get(SensorRole.GpuPower) - after.Get(SensorRole.GpuPower) >= 50, "power dropped");
        Assert.True(after.Get(SensorRole.GpuHotspotTemp) - after.Get(SensorRole.GpuCoreTemp) >= 20, "hotspot gap grew");
    }

    [Fact]
    public void Hot_idle_is_hot_with_low_load()
    {
        var cpu = Cpu(At(SyntheticScenario.HotIdle, 300));
        Assert.True(cpu.Get(SensorRole.CpuPackageTemp) >= 76);
        Assert.True(cpu.Get(SensorRole.CpuTotalLoad) < 15);
    }

    [Fact]
    public void Hot_nvme_passes_its_own_warning_temperature()
    {
        var nvme = At(SyntheticScenario.HotNvme, 600).First(ComponentKind.Storage)!;
        var temp = nvme.Find(SensorRole.StorageTemp)!;
        Assert.Equal(LimitSource.Hardware, temp.Limit!.Source);
        Assert.True(temp.Value > temp.Limit.Warning);
        Assert.True(temp.Value < temp.Limit.Critical);
    }

    [Fact]
    public void Ai_job_has_full_vram_ram_pressure_and_heat_creep()
    {
        var early = At(SyntheticScenario.AiJob, 60);
        var late = At(SyntheticScenario.AiJob, 3 * 3600);
        var gpu = Gpu(late);
        Assert.True(gpu.Get(SensorRole.GpuVramUsed) / gpu.Get(SensorRole.GpuVramTotal) > 0.95);
        Assert.True(late.First(ComponentKind.Memory)!.Get(SensorRole.MemoryLoad) > 85);
        Assert.True(gpu.Get(SensorRole.GpuCoreTemp) - Gpu(early).Get(SensorRole.GpuCoreTemp) >= 8, "slow heat creep over hours");
    }

    [Fact]
    public void Sample_follows_the_injected_clock()
    {
        var clock = new ManualTime(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        using var p = new SyntheticProvider(SyntheticScenario.ThrottlingGpu, clock);
        clock.Advance(TimeSpan.FromSeconds(400));
        var s = p.Sample();
        Assert.Equal(clock.Now, s.Timestamp);
        Assert.Equal(p.At(400).Components[1].Sensors[0].Value, s.Components[1].Sensors[0].Value);
    }
}

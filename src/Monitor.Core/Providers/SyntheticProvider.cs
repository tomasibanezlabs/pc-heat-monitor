using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Providers;

/// <summary>Scripted situations for tests, demos and screenshots. No real hardware involved.</summary>
public enum SyntheticScenario
{
    /// <summary>A healthy PC doing nothing. Everything cool.</summary>
    HealthyIdle,
    /// <summary>Game limited by one CPU thread: core 0 pinned near 100 %, GPU at ~55 %.</summary>
    CpuBoundGame,
    /// <summary>GPU at 99 % heats up to its slowdown temperature, then its clock and power drop.</summary>
    ThrottlingGpu,
    /// <summary>CPU hot (~79 °C) while almost idle: background process, dust or fan curve.</summary>
    HotIdle,
    /// <summary>NVMe climbing past its own warning temperature during a big copy / model load.</summary>
    HotNvme,
    /// <summary>Long local-AI job: GPU at 100 %, VRAM almost full, temperature creeping up slowly, RAM pressure.</summary>
    AiJob,
}

/// <summary>
/// Deterministic, scripted sensor values: the same scenario and time always give the same snapshot,
/// so tests are repeatable. Values are realistic for a desktop (12-core CPU, 16 GB GPU, NVMe, 32 GB RAM).
/// </summary>
public sealed class SyntheticProvider : ISensorProvider
{
    public const int CoreCount = 12;   // ≥ 10 so the Details pop-up shows natural order (#2 before #10)
    public const double CpuTjMax = 95;          // e.g. Ryzen 7000/9000 run up to 95 °C by design
    public const double GpuSlowdown = 90;       // driver-reported slowdown temperature (typical NVIDIA value)
    public const double GpuHotspotLimit = 110;  // AMD junction / NVIDIA hotspot limit (typical)
    public const double GpuMemoryLimit = 100;   // GDDR6 is typically rated ~95–105 °C
    public const double NvmeWarning = 70;       // typical NVMe "warning composite temperature" from SMART
    public const double NvmeCritical = 80;      // typical NVMe "critical composite temperature"
    public const double VramTotalMb = 16384;
    public const double RamTotalGb = 32;

    private readonly TimeProvider _time;
    private readonly DateTimeOffset _start;

    public SyntheticProvider(SyntheticScenario scenario, TimeProvider? time = null)
    {
        Scenario = scenario;
        _time = time ?? TimeProvider.System;
        _start = _time.GetUtcNow();
    }

    public SyntheticScenario Scenario { get; }
    public string Name => $"Synthetic: {Scenario}";

    public Snapshot Sample()
    {
        var now = _time.GetUtcNow();
        return At((now - _start).TotalSeconds, now);
    }

    /// <summary>The snapshot <paramref name="seconds"/> after the scenario started.</summary>
    public Snapshot At(double seconds, DateTimeOffset? timestamp = null) =>
        Build(Compute(Scenario, Math.Max(0, seconds)), timestamp ?? _start.AddSeconds(seconds));

    public void Dispose() { }

    // ---------- scenario scripts ----------

    private sealed class State
    {
        public double CpuTemp, CpuClock, CpuPower;
        public readonly double[] CoreLoads = new double[CoreCount];
        public double GpuTemp, GpuHotspot, GpuMemTemp, GpuLoad, GpuClock, GpuMemClock, GpuPower, GpuFan, VramUsedMb;
        public double NvmeTemp, NvmeActivity;
        public double RamLoad;
    }

    private static State Compute(SyntheticScenario scenario, double t)
    {
        var s = Healthy(t);
        switch (scenario)
        {
            case SyntheticScenario.HealthyIdle:
                break;

            case SyntheticScenario.CpuBoundGame:
                s.CpuTemp = Approach(t, 45, 80, 60) + Noise(t, 1, 0.8);
                s.CoreLoads[0] = Clamp(98.5 + Noise(t, 2, 1.5), 0, 100);
                s.CoreLoads[1] = 70 + Noise(t, 3, 6);
                for (var i = 2; i < CoreCount; i++) s.CoreLoads[i] = 35 + Noise(t, 10 + i, 10);
                s.CpuClock = 4400 + Noise(t, 4, 40);
                s.CpuPower = 85 + Noise(t, 5, 4);
                s.GpuLoad = 55 + Noise(t, 6, 5);
                s.GpuTemp = Approach(t, 45, 66, 80) + Noise(t, 7, 0.6);
                s.GpuHotspot = s.GpuTemp + 12;
                s.GpuMemTemp = s.GpuTemp + 6;
                s.GpuClock = 2400 + Noise(t, 8, 30);
                s.GpuMemClock = 2500;
                s.GpuPower = 180 + Noise(t, 9, 8);
                s.GpuFan = 1400;
                s.VramUsedMb = 6000;
                s.RamLoad = 55;
                break;

            case SyntheticScenario.ThrottlingGpu:
            {
                // Core temperature heads for 92 °C but the GPU protects itself at its slowdown temperature.
                const double from = 50, target = 92, tau = 50;
                var raw = Approach(t, from, target, tau);
                s.GpuTemp = Math.Min(raw, GpuSlowdown) + Noise(t, 1, 0.4);
                var tLimit = -tau * Math.Log(1 - (GpuSlowdown - 0.5 - from) / (target - from)); // when it reaches the limit
                var throttle = SmoothStep((t - tLimit) / 30);                                    // 0 → 1 over 30 s
                s.GpuLoad = Clamp(99 + Noise(t, 2, 1), 0, 100);
                s.GpuClock = 2600 - 520 * throttle + Noise(t, 3, 20);
                s.GpuPower = 320 - 75 * throttle + Noise(t, 4, 5);
                s.GpuHotspot = s.GpuTemp + 11 + Math.Min(9.5, t / 40);   // gap widens 11 → 20.5 °C, hotspot stays ≤ ~110
                s.GpuMemTemp = s.GpuTemp + 8;
                s.GpuMemClock = 2500;
                s.GpuFan = Approach(t, 1200, 2800, 60);
                s.VramUsedMb = 9000;
                s.CpuTemp = 65 + Noise(t, 5, 1);
                for (var i = 0; i < CoreCount; i++) s.CoreLoads[i] = 35 + Noise(t, 10 + i, 8);
                s.CpuClock = 4300;
                s.CpuPower = 70;
                s.RamLoad = 50;
                break;
            }

            case SyntheticScenario.HotIdle:
                s.CpuTemp = 79 + Noise(t, 1, 1);
                for (var i = 0; i < CoreCount; i++) s.CoreLoads[i] = 5 + Noise(t, 10 + i, 3);
                s.CoreLoads[3] = 15 + Noise(t, 2, 4);   // one light background thread
                s.CpuPower = 35 + Noise(t, 3, 2);
                break;

            case SyntheticScenario.HotNvme:
                s.NvmeTemp = Approach(t, 45, 76, 90) + Noise(t, 1, 0.5);
                s.NvmeActivity = Clamp(85 + Noise(t, 2, 10), 0, 100);
                s.RamLoad = 45;
                break;

            case SyntheticScenario.AiJob:
                s.GpuLoad = Clamp(99 + Noise(t, 1, 1), 0, 100);
                s.GpuTemp = Math.Min(74 + t / 600, 86) + Noise(t, 2, 0.5);   // +1 °C every 10 min: heat creep
                s.GpuHotspot = s.GpuTemp + 18;
                s.GpuMemTemp = s.GpuTemp + 12;
                s.GpuClock = 2500 + Noise(t, 3, 25);
                s.GpuMemClock = 2500;
                s.GpuPower = 280 + Noise(t, 4, 6);
                s.GpuFan = 2200;
                s.VramUsedMb = 15800;
                s.CpuTemp = 60 + Noise(t, 5, 1);
                for (var i = 0; i < CoreCount; i++) s.CoreLoads[i] = 20 + Noise(t, 10 + i, 6);
                s.CpuClock = 4200;
                s.CpuPower = 55;
                s.RamLoad = 92 + Noise(t, 6, 1);   // RAM pressure during AI jobs
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null);
        }
        return s;
    }

    private static State Healthy(double t)
    {
        var s = new State
        {
            CpuTemp = 42 + Noise(t, 101, 1),
            CpuClock = 3600 + Noise(t, 102, 50),
            CpuPower = 25 + Noise(t, 103, 2),
            GpuTemp = 38 + Noise(t, 104, 0.5),
            GpuLoad = 2 + Math.Abs(Noise(t, 105, 1.5)),
            GpuClock = 500,
            GpuMemClock = 100,
            GpuPower = 15,
            GpuFan = 0, // zero-RPM fan mode at idle
            VramUsedMb = 900,
            NvmeTemp = 38 + Noise(t, 106, 0.5),
            NvmeActivity = 1,
            RamLoad = 30,
        };
        s.GpuHotspot = s.GpuTemp + 7;
        s.GpuMemTemp = s.GpuTemp + 4;
        for (var i = 0; i < CoreCount; i++) s.CoreLoads[i] = 3 + Math.Abs(Noise(t, 110 + i, 2));
        return s;
    }

    // ---------- snapshot assembly ----------

    private static Snapshot Build(State s, DateTimeOffset ts)
    {
        var cpu = new List<SensorReading>
        {
            new("/synthetic/cpu/0/temperature/0", "Core (Tctl/Tdie)", SensorKind.Temperature, R(s.CpuTemp),
                SensorRole.CpuPackageTemp, new SensorLimit(CpuTjMax, null, LimitSource.Hardware)),
            new("/synthetic/cpu/0/load/0", "CPU Total", SensorKind.Load, R(s.CoreLoads.Average()), SensorRole.CpuTotalLoad),
            new("/synthetic/cpu/0/power/0", "Package", SensorKind.Power, R(s.CpuPower), SensorRole.CpuPackagePower),
        };
        for (var i = 0; i < CoreCount; i++)
        {
            cpu.Add(new($"/synthetic/cpu/0/load/{i + 1}", $"CPU Core #{i + 1}", SensorKind.Load, R(Clamp(s.CoreLoads[i], 0, 100)), SensorRole.CpuCoreLoad));
            cpu.Add(new($"/synthetic/cpu/0/clock/{i + 1}", $"Core #{i + 1}", SensorKind.Clock, R(s.CpuClock), SensorRole.CpuCoreClock));
            // Like real Ryzen readings: an "(Effective)" duplicate per core (the Details pop-up puts these under Advanced).
            cpu.Add(new($"/synthetic/cpu/0/clock/{CoreCount + i + 1}", $"Core #{i + 1} (Effective)", SensorKind.Clock,
                R(s.CpuClock * Clamp(s.CoreLoads[i], 2, 100) / 100)));
        }
        cpu.Add(new("/synthetic/cpu/0/voltage/0", "Core (SVI2 TFN)", SensorKind.Voltage, R(0.9 + s.CoreLoads.Average() / 400)));

        var gpu = new List<SensorReading>
        {
            new("/synthetic/gpu/0/temperature/0", "GPU Core", SensorKind.Temperature, R(s.GpuTemp), SensorRole.GpuCoreTemp,
                new SensorLimit(GpuSlowdown, GpuSlowdown + 5, LimitSource.Hardware)),
            new("/synthetic/gpu/0/temperature/1", "GPU Hot Spot", SensorKind.Temperature, R(s.GpuHotspot), SensorRole.GpuHotspotTemp,
                new SensorLimit(GpuHotspotLimit, null, LimitSource.Hardware)),
            new("/synthetic/gpu/0/temperature/2", "GPU Memory", SensorKind.Temperature, R(s.GpuMemTemp), SensorRole.GpuMemoryTemp,
                new SensorLimit(GpuMemoryLimit, null, LimitSource.Default)),
            new("/synthetic/gpu/0/load/0", "GPU Core", SensorKind.Load, R(Clamp(s.GpuLoad, 0, 100)), SensorRole.GpuLoad),
            new("/synthetic/gpu/0/clock/0", "GPU Core", SensorKind.Clock, R(s.GpuClock), SensorRole.GpuCoreClock),
            new("/synthetic/gpu/0/clock/1", "GPU Memory", SensorKind.Clock, R(s.GpuMemClock), SensorRole.GpuMemoryClock),
            new("/synthetic/gpu/0/power/0", "GPU Package", SensorKind.Power, R(s.GpuPower), SensorRole.GpuPower),
            new("/synthetic/gpu/0/fan/0", "GPU Fan", SensorKind.Fan, R(s.GpuFan), SensorRole.GpuFan),
            new("/synthetic/gpu/0/smalldata/0", "GPU Memory Used", SensorKind.SmallData, R(s.VramUsedMb), SensorRole.GpuVramUsed),
            new("/synthetic/gpu/0/smalldata/1", "GPU Memory Total", SensorKind.SmallData, VramTotalMb, SensorRole.GpuVramTotal),
            // Windows' own engine names, as LibreHardwareMonitor reports them (Advanced in the pop-up).
            new("/synthetic/gpu/0/load/1", "D3D 3D", SensorKind.Load, R(Clamp(s.GpuLoad, 0, 100))),
            new("/synthetic/gpu/0/load/2", "D3D Copy", SensorKind.Load, R(Clamp(s.GpuLoad / 20, 0, 100))),
            new("/synthetic/gpu/0/load/3", "D3D Video Decode", SensorKind.Load, 0),
        };

        var nvme = new List<SensorReading>
        {
            new("/synthetic/nvme/0/temperature/0", "Composite Temperature", SensorKind.Temperature, R(s.NvmeTemp), SensorRole.StorageTemp,
                new SensorLimit(NvmeWarning, NvmeCritical, LimitSource.Hardware)),
            new("/synthetic/nvme/0/load/0", "Total Activity", SensorKind.Load, R(s.NvmeActivity), SensorRole.StorageActivity),
        };

        var usedGb = RamTotalGb * s.RamLoad / 100;
        var ram = new List<SensorReading>
        {
            new("/synthetic/ram/load/0", "Memory", SensorKind.Load, R(s.RamLoad), SensorRole.MemoryLoad),
            new("/synthetic/ram/data/0", "Memory Used", SensorKind.Data, R(usedGb), SensorRole.MemoryUsed),
            new("/synthetic/ram/data/1", "Memory Available", SensorKind.Data, R(RamTotalGb - usedGb), SensorRole.MemoryAvailable),
        };

        return new Snapshot(ts,
        [
            // A long model name (it wraps, like a real "… with Radeon Graphics") and a motherboard: five parts, so
            // screenshots show the card rows balanced and the big numbers lined up (task 10 follow-up).
            new("/synthetic/cpu/0", "Synthetic 12-core CPU with built-in graphics", ComponentKind.Cpu, cpu),
            new("/synthetic/gpu/0", "Synthetic GPU 16 GB", ComponentKind.Gpu, gpu),
            new("/synthetic/nvme/0", "Synthetic NVMe SSD", ComponentKind.Storage, nvme),
            new("/synthetic/ram", "Memory", ComponentKind.Memory, ram),
            new("/synthetic/board", "Synthetic Board X1", ComponentKind.Motherboard,
            [
                new("/synthetic/board/temperature/0", "System", SensorKind.Temperature, R(30 + (s.CpuTemp - 40) * 0.15), SensorRole.BoardTemp),
                new("/synthetic/board/fan/0", "Fan #1", SensorKind.Fan, R(900 + Math.Max(0, s.CpuTemp - 45) * 15), SensorRole.CaseFan),
            ]),
        ]);
    }

    // ---------- helpers ----------

    /// <summary>Exponential approach from <paramref name="from"/> to <paramref name="to"/> (how things heat up).</summary>
    internal static double Approach(double t, double from, double to, double tau) => from + (to - from) * (1 - Math.Exp(-t / tau));

    /// <summary>Deterministic, smooth "noise" so values look alive but tests stay repeatable.</summary>
    internal static double Noise(double t, int channel, double amplitude) =>
        amplitude * (0.6 * Math.Sin(t * 0.9 + channel * 1.7) + 0.4 * Math.Sin(t * 2.3 + channel * 0.5));

    private static double SmoothStep(double x) { x = Clamp(x, 0, 1); return x * x * (3 - 2 * x); }
    private static double Clamp(double v, double lo, double hi) => Math.Min(hi, Math.Max(lo, v));
    private static double R(double v) => Math.Round(v, 1);
}

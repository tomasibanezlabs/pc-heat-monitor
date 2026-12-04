using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Status;

/// <summary>
/// Turns snapshots into a <see cref="ComponentStatus"/> per component. Stateful (smoothing, hysteresis,
/// throttle detection need recent history), so feed it every snapshot in order, about once per second.
/// </summary>
public sealed class StatusEvaluator(StatusThresholds? thresholds = null)
{
    private readonly StatusThresholds _t = thresholds ?? StatusThresholds.Recommended;
    private readonly Dictionary<string, Track> _tracks = new();

    private static readonly SensorRole[] TempRoles =
    [
        SensorRole.CpuPackageTemp, SensorRole.CpuCcdTemp, SensorRole.CpuCoreTemp,
        SensorRole.GpuCoreTemp, SensorRole.GpuHotspotTemp, SensorRole.GpuMemoryTemp,
        SensorRole.StorageTemp,
    ];

    public IReadOnlyList<ComponentStatus> Evaluate(Snapshot snapshot)
    {
        var result = new List<ComponentStatus>(snapshot.Components.Count);
        foreach (var c in snapshot.Components)
        {
            if (!_tracks.TryGetValue(c.Id, out var track)) _tracks[c.Id] = track = new Track();
            result.Add(EvaluateOne(c, snapshot.Timestamp, track));
        }
        return result;
    }

    private ComponentStatus EvaluateOne(ComponentSnapshot c, DateTimeOffset now, Track track)
    {
        var (load, clock, power, fan) = Metrics(c);
        var primary = PrimaryTemperature(c);

        if (primary is null)
        {
            track.Reset();
            // Show the hottest raw temperature even if it has no limit (e.g. motherboard), but no status word.
            return new ComponentStatus(c.Id, c.Name, c.Kind, HeatStatus.Unknown,
                c.HottestTemperature() is null ? StatusReason.NoTemperature : StatusReason.None,
                c.HottestTemperature(), null, SensorRole.None, null, load, clock, power, fan);
        }

        var (sensor, temp, limit) = primary.Value;
        // Smoothing works on headroom, not temperature: the limiting sensor may change (GPU core → hotspot)
        // and mixing their temperatures would distort the average.
        track.Add(now, limit.Warning - temp, clock, load, _t.ThrottleLookbackSeconds);

        var headroom = track.AverageHeadroom(now, _t.SmoothingSeconds);

        // 1) Warm / Hot from smoothed headroom, with hysteresis on the way down.
        var level = headroom <= _t.HotHeadroom ? HeatStatus.Hot
                  : headroom <= _t.WarmHeadroom ? HeatStatus.Warm
                  : HeatStatus.Fine;
        if (track.Level == HeatStatus.Hot && level < HeatStatus.Hot && headroom <= _t.HotHeadroom + _t.Hysteresis) level = HeatStatus.Hot;
        if (track.Level >= HeatStatus.Warm && level < HeatStatus.Warm && headroom <= _t.WarmHeadroom + _t.Hysteresis) level = HeatStatus.Warm;
        track.Level = level;

        // 2) Critical from the raw temperature (no smoothing: react immediately), with hysteresis.
        var criticalAt = limit.Critical ?? limit.Warning + _t.CriticalAboveLimit;
        track.Critical = temp >= criticalAt || (track.Critical && temp >= criticalAt - _t.Hysteresis);

        // 3) Throttling: at the limit, fully loaded, clock clearly below its recent peak, sustained.
        var throttlingNow = clock is { } clk && load is { } ld
                            && limit.Warning - temp <= _t.ThrottleNearLimit
                            && ld >= _t.ThrottleMinLoad
                            && track.PeakClock is { } peak && clk <= peak * (1 - _t.ThrottleClockDrop);
        track.UpdateThrottle(now, throttlingNow, _t.ThrottleSustainSeconds);

        HeatStatus status; StatusReason reason;
        if (track.Critical) { status = HeatStatus.Critical; reason = StatusReason.AboveLimit; }
        else if (track.Throttling) { status = HeatStatus.Throttling; reason = StatusReason.ClockDropAtLimit; }
        else if (level == HeatStatus.Hot)
        {
            status = HeatStatus.Hot;
            reason = IsDesignedToRunAtLimit(c) && limit.Warning - temp <= _t.ThrottleNearLimit
                ? StatusReason.AtDesignLimit : StatusReason.NearLimit;
        }
        else if (level == HeatStatus.Warm) { status = HeatStatus.Warm; reason = StatusReason.ApproachingLimit; }
        else { status = HeatStatus.Fine; reason = StatusReason.Headroom; }

        var display = DisplaySensor(c) ?? sensor;
        return new ComponentStatus(c.Id, c.Name, c.Kind, status, reason, display.Value, display.Name, display.Role, display.Limit,
            load, clock, power, fan, sensor.Name, sensor.Role, temp, limit);
    }

    /// <summary>The part's usual temperature: what other tools call "the CPU/GPU/drive temperature".</summary>
    internal static SensorReading? DisplaySensor(ComponentSnapshot c)
    {
        var role = c.Kind switch
        {
            ComponentKind.Cpu => SensorRole.CpuPackageTemp,
            ComponentKind.Gpu => SensorRole.GpuCoreTemp,
            ComponentKind.Storage => SensorRole.StorageTemp,
            _ => SensorRole.None,
        };
        return c.Sensors.FirstOrDefault(s => s.Role == role && s.Value is not null);
    }

    /// <summary>The temperature sensor with the least headroom to its own limit.</summary>
    internal static (SensorReading Sensor, double Temp, SensorLimit Limit)? PrimaryTemperature(ComponentSnapshot c)
    {
        (SensorReading, double, SensorLimit)? best = null;
        var bestHeadroom = double.MaxValue;
        foreach (var s in c.Sensors)
        {
            if (s.Value is not { } v || s.Limit is not { } l || Array.IndexOf(TempRoles, s.Role) < 0) continue;
            var h = l.Warning - v;
            if (h < bestHeadroom) { bestHeadroom = h; best = (s, v, l); }
        }
        return best;
    }

    internal static (double? Load, double? Clock, double? Power, double? Fan) Metrics(ComponentSnapshot c) => c.Kind switch
    {
        ComponentKind.Cpu => (c.Get(SensorRole.CpuTotalLoad), Avg(c.All(SensorRole.CpuCoreClock)), c.Get(SensorRole.CpuPackagePower), null),
        ComponentKind.Gpu => (c.Get(SensorRole.GpuLoad), c.Get(SensorRole.GpuCoreClock), c.Get(SensorRole.GpuPower), c.Get(SensorRole.GpuFan)),
        ComponentKind.Storage => (c.Get(SensorRole.StorageActivity), null, null, null),
        ComponentKind.Memory => (c.Get(SensorRole.MemoryLoad), null, null, null),
        // Boards list every fan header, most of them empty (0 RPM): show the fastest one, not the first.
        ComponentKind.Motherboard => (null, null, null, Max(c.All(SensorRole.CaseFan))),
        _ => (null, null, null, null),
    };

    /// <summary>
    /// Recent Ryzen desktop CPUs boost until they reach their limit by design (AMD: "95 °C is the max
    /// safe operating temperature and normal" for Ryzen 7000). Sitting there without a clock drop is "Hot",
    /// explained as normal, never "Critical".
    /// </summary>
    private static bool IsDesignedToRunAtLimit(ComponentSnapshot c) =>
        c.Kind == ComponentKind.Cpu && c.Name.Contains("Ryzen", StringComparison.OrdinalIgnoreCase);

    private static double? Max(IEnumerable<double> values)
    {
        double? max = null;
        foreach (var v in values) if (max is null || v > max) max = v;
        return max;
    }

    private static double? Avg(IEnumerable<double> values)
    {
        double sum = 0; var n = 0;
        foreach (var v in values) { sum += v; n++; }
        return n == 0 ? null : Math.Round(sum / n, 1);
    }

    /// <summary>Per-component recent history.</summary>
    private sealed class Track
    {
        private readonly Queue<(DateTimeOffset T, double Headroom, double? Clock)> _recent = new();
        private DateTimeOffset? _throttleOnSince, _throttleOffSince;

        public HeatStatus Level = HeatStatus.Fine;
        public bool Critical, Throttling;
        public double? PeakClock { get; private set; }

        public void Add(DateTimeOffset t, double headroom, double? clock, double? load, int lookbackSeconds)
        {
            _recent.Enqueue((t, headroom, clock));
            while (_recent.Count > 0 && (t - _recent.Peek().T).TotalSeconds > lookbackSeconds) _recent.Dequeue();
            double? windowPeak = null;
            foreach (var x in _recent)
                if (x.Clock is { } c && c > 0 && (windowPeak is null || c > windowPeak)) windowPeak = c;
            // While throttling, keep the pre-throttle reference: otherwise after the lookback window the
            // throttled clock becomes "the peak" and a 40-minute throttle would vanish after 3 minutes.
            PeakClock = Throttling && PeakClock is { } frozen ? Math.Max(frozen, windowPeak ?? 0) : windowPeak;
        }

        public double AverageHeadroom(DateTimeOffset now, int seconds)
        {
            double sum = 0; var n = 0;
            foreach (var x in _recent)
                if ((now - x.T).TotalSeconds < seconds) { sum += x.Headroom; n++; }
            return n == 0 ? double.NaN : sum / n;
        }

        public void UpdateThrottle(DateTimeOffset now, bool condition, int sustain)
        {
            if (condition)
            {
                _throttleOffSince = null;
                _throttleOnSince ??= now;
                if ((now - _throttleOnSince.Value).TotalSeconds >= sustain) Throttling = true;
            }
            else
            {
                _throttleOnSince = null;
                _throttleOffSince ??= now;
                if (Throttling && (now - _throttleOffSince.Value).TotalSeconds >= sustain * 2) Throttling = false;
            }
        }

        public void Reset()
        {
            _recent.Clear(); Level = HeatStatus.Fine; Critical = Throttling = false; PeakClock = null;
            _throttleOnSince = _throttleOffSince = null;
        }
    }
}

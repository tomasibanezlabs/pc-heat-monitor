namespace PcHeatMonitor.Core.Model;

/// <summary>What a component is. Drives grouping, icons and which rules apply.</summary>
public enum ComponentKind { Cpu, Gpu, Storage, Memory, Motherboard, Other }

/// <summary>Physical quantity of a sensor (mirrors the useful subset of LibreHardwareMonitor's types).</summary>
public enum SensorKind { Temperature, Load, Clock, Power, Fan, Voltage, /** GB */ Data, /** MB */ SmallData, Throughput, Control, Other }

/// <summary>
/// The meaning of a sensor for the rules engine. Providers map vendor-specific names
/// (e.g. AMD "Tctl/Tdie", NVIDIA "GPU Hot Spot", AMD "GPU Junction") to these roles,
/// so rules never parse sensor names.
/// </summary>
public enum SensorRole
{
    None = 0,
    // CPU
    CpuPackageTemp, CpuCoreTemp, CpuCcdTemp, CpuTotalLoad, CpuCoreLoad, CpuCoreClock, CpuPackagePower,
    // GPU (AMD "junction" == hotspot)
    GpuCoreTemp, GpuHotspotTemp, GpuMemoryTemp, GpuLoad, GpuCoreClock, GpuMemoryClock, GpuPower,
    GpuFan, GpuVramUsed, GpuVramTotal,
    // Storage
    StorageTemp, StorageActivity,
    // Memory
    MemoryLoad, MemoryUsed, MemoryAvailable, VirtualMemoryLoad,
    // Board
    BoardTemp, CaseFan,
}

/// <summary>Where a limit came from. Hardware limits always win over defaults and configured values.</summary>
public enum LimitSource { Hardware, Default, Configured }

/// <summary>
/// The temperature limits for one sensor. <see cref="Warning"/> is where the part starts to protect itself
/// (CPU TjMax, GPU slowdown temp, NVMe "warning composite temp"); <see cref="Critical"/> is the hard limit.
/// </summary>
public sealed record SensorLimit(double Warning, double? Critical, LimitSource Source);

/// <summary>One sensor's value at one instant. <c>Value</c> is null when the sensor exists but has no reading.</summary>
public sealed record SensorReading(
    string Id,
    string Name,
    SensorKind Kind,
    double? Value,
    SensorRole Role = SensorRole.None,
    SensorLimit? Limit = null);

/// <summary>One hardware component (a CPU, a GPU, one SSD…) and all its sensors at one instant.</summary>
public sealed record ComponentSnapshot(
    string Id,
    string Name,
    ComponentKind Kind,
    IReadOnlyList<SensorReading> Sensors)
{
    /// <summary>First value for a role, or null.</summary>
    public double? Get(SensorRole role) => Sensors.FirstOrDefault(s => s.Role == role && s.Value is not null)?.Value;

    /// <summary>All values for a role (e.g. every per-core load).</summary>
    public IEnumerable<double> All(SensorRole role) =>
        Sensors.Where(s => s.Role == role && s.Value is not null).Select(s => s.Value!.Value);

    /// <summary>The first sensor with a role (to read its limit).</summary>
    public SensorReading? Find(SensorRole role) => Sensors.FirstOrDefault(s => s.Role == role);

    /// <summary>Highest temperature reported by this component, or null if it has none.</summary>
    /// <remarks>A method, not a property, so it is never serialised into snapshots.</remarks>
    public double? HottestTemperature()
    {
        double? max = null;
        foreach (var s in Sensors)
            if (s.Kind == SensorKind.Temperature && s.Value is { } v && (max is null || v > max)) max = v;
        return max;
    }
}

/// <summary>Everything sampled at one instant.</summary>
public sealed record Snapshot(DateTimeOffset Timestamp, IReadOnlyList<ComponentSnapshot> Components)
{
    public ComponentSnapshot? First(ComponentKind kind) => Components.FirstOrDefault(c => c.Kind == kind);
}

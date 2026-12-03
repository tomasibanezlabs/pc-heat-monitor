using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Status;

/// <summary>Plain-word status of a component. Numeric order = severity (used for sorting and "worst of").</summary>
public enum HeatStatus
{
    /// <summary>No temperature sensor with a known limit (e.g. RAM, or CPU temp without the driver).</summary>
    Unknown = 0,
    Fine = 1,
    Warm = 2,
    Hot = 3,
    /// <summary>The part is slowing itself down to stay within its limit: lost performance.</summary>
    Throttling = 4,
    /// <summary>Above its limit (or its critical temperature): act now.</summary>
    Critical = 5,
}

/// <summary>Why the status is what it is, so the UI and the tips can explain it.</summary>
public enum StatusReason
{
    None,
    /// <summary>No temperature reading (driver missing / not elevated / sensor absent).</summary>
    NoTemperature,
    /// <summary>Plenty of headroom.</summary>
    Headroom,
    /// <summary>Within the "warm" band of its limit.</summary>
    ApproachingLimit,
    /// <summary>Within the "hot" band of its limit.</summary>
    NearLimit,
    /// <summary>At its limit and that's how this chip is designed to run under load (e.g. Ryzen 7000/9000 at ~95 °C).</summary>
    AtDesignLimit,
    /// <summary>Clock dropped while at the limit under full load.</summary>
    ClockDropAtLimit,
    /// <summary>Past its limit / critical temperature.</summary>
    AboveLimit,
}

/// <summary>
/// Everything the tray, dashboard and alerts need to know about one component right now.
/// <see cref="Temperature"/> is the part's usual, stable temperature (CPU package, GPU core, drive), the one
/// shown and graphed. The status comes from the <em>limiting</em> sensor, the one closest to its own limit,
/// which may be another one (e.g. the GPU hotspot): then <see cref="LimitedByOtherSensor"/> is true.
/// </summary>
public sealed record ComponentStatus(
    string ComponentId,
    string Name,
    ComponentKind Kind,
    HeatStatus Status,
    StatusReason Reason,
    double? Temperature,
    string? TemperatureSensor,
    SensorRole TemperatureRole,
    SensorLimit? Limit,
    double? Load,
    double? Clock,
    double? Power,
    double? Fan,
    string? LimitingSensor = null,
    SensorRole LimitingRole = SensorRole.None,
    double? LimitingTemperature = null,
    SensorLimit? LimitingLimit = null)
{
    /// <summary>Degrees left before the limit of the limiting sensor (negative = above it). Null when unknown.</summary>
    public double? Headroom =>
        (LimitingTemperature ?? Temperature) is { } t && (LimitingLimit ?? Limit) is { } l ? Math.Round(l.Warning - t, 1) : null;

    public bool LimitedByOtherSensor => LimitingRole != SensorRole.None && LimitingRole != TemperatureRole;
}

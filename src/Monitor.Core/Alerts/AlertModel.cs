using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Network;

namespace PcHeatMonitor.Core.Alerts;

public enum AlertType
{
    /// <summary>Within the alert threshold of its limit for the sustain time.</summary>
    Hot,
    /// <summary>Above its limit / critical temperature. Immediate; bypasses cooldown, cap, pause and game mode.</summary>
    Critical,
    /// <summary>Slowing itself down at its limit for the sustain time (lost work time).</summary>
    Throttling,
    /// <summary>Temperature rose unusually fast and ended near the limit (cooler/pump hint).</summary>
    FastHeatUp,
    /// <summary>The sensor service stopped answering.</summary>
    ServiceLost,
    /// <summary>A part that had a temperature reading stopped reporting it.</summary>
    SensorLost,
    // ---- Internet (task 11). Component id "network"; numbers in Value/Value2/Count. ----
    /// <summary>No internet for <see cref="NetworkSettings"/>.LostSeconds. Gets through game mode.</summary>
    ConnectionLost,
    /// <summary>Back online after a "lost" alert; Duration = how long it was down.</summary>
    ConnectionBack,
    /// <summary>Wi-Fi signal weak for a while; Value = signal %.</summary>
    WeakWifi,
    /// <summary>Lost pings or slow answers for a while; Value = loss %, Value2 = latency ms.</summary>
    PoorConnection,
    /// <summary>Several drops in the last hour; Count = how many.</summary>
    RepeatedDrops,
}

public enum AlertSeverity { Info, Warning, Critical }

/// <summary>One component's contribution to an alert, with the evidence (numbers) behind it.</summary>
public sealed record AlertItem(
    AlertType Type,
    string ComponentId,
    string ComponentName,
    ComponentKind Kind,
    double? Temperature = null,
    double? Limit = null,
    TimeSpan Duration = default,
    /// <summary>GPU hotspot/junction minus core temperature, when notable.</summary>
    double? HotspotGap = null,
    /// <summary>Clock lost vs. its recent peak, in % (throttling).</summary>
    double? ClockDropPercent = null,
    /// <summary>°C gained during <see cref="Duration"/> (fast heat-up).</summary>
    double? Rise = null,
    /// <summary>Internet alerts: signal % or loss %.</summary>
    double? Value = null,
    /// <summary>Internet alerts: latency in ms.</summary>
    double? Value2 = null,
    /// <summary>Internet alerts: number of drops.</summary>
    int? Count = null)
{
    public bool IsNetwork => Type is AlertType.ConnectionLost or AlertType.ConnectionBack or AlertType.WeakWifi
        or AlertType.PoorConnection or AlertType.RepeatedDrops;

    public AlertSeverity Severity => Type switch
    {
        AlertType.Critical => AlertSeverity.Critical,
        AlertType.ServiceLost or AlertType.SensorLost or AlertType.ConnectionBack => AlertSeverity.Info,
        _ => AlertSeverity.Warning,
    };
}

/// <summary>What gets shown as one notification: one or more items (several parts hot at once are merged).</summary>
public sealed record Alert(
    Guid Id,
    DateTimeOffset Time,
    IReadOnlyList<AlertItem> Items,
    /// <summary>A summary of warnings held back while a fullscreen app was running.</summary>
    bool HeldSummary = false)
{
    public AlertSeverity Severity => Items.Max(i => i.Severity);
}

/// <summary>
/// User settings for alerts (all live-applicable). "Recommended" values are starting points, reasoning in
/// comments; task 04 revisits them with sources.
/// </summary>
public sealed record AlertSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>Which kinds of component may alert.</summary>
    public bool Cpu { get; init; } = true;
    public bool Gpu { get; init; } = true;
    public bool Storage { get; init; } = true;

    /// <summary>Hot alert when the temperature is within this many °C of the part's own limit…</summary>
    public double HotHeadroom { get; init; } = 5;
    /// <summary>…for at least this long. A minute filters game loading screens and short bursts.</summary>
    public int HotSustainSeconds { get; init; } = 60;
    /// <summary>The "hot for N seconds" clock only restarts after cooling this far past the threshold (dips of a degree don't reset it).</summary>
    public double HotExitBand { get; init; } = 2;
    /// <summary>After an alert, it can only alert again once it has cooled this many °C past the threshold.</summary>
    public double RearmDegrees { get; init; } = 5;

    /// <summary>Throttling must last this long before alerting (brief clock dips are normal boosting behaviour).</summary>
    public int ThrottleSustainSeconds { get; init; } = 30;

    /// <summary>Fast heat-up: at least this many °C gained within <see cref="FastRiseSeconds"/>…</summary>
    public double FastRiseDegrees { get; init; } = 25;
    public int FastRiseSeconds { get; init; } = 30;
    /// <summary>…and ending within this many °C of the limit (a fast rise to a comfortable temperature is just "starting a game").</summary>
    public double FastRiseNearLimit { get; init; } = 15;

    /// <summary>Per component: no new alert within this time after its last one (Critical excepted).</summary>
    public int CooldownMinutes { get; init; } = 15;
    /// <summary>At most this many alerts per hour overall (Critical excepted).</summary>
    public int MaxPerHour { get; init; } = 4;
    /// <summary>Items that trigger within this window are merged into one notification.</summary>
    public int MergeSeconds { get; init; } = 5;

    /// <summary>While a fullscreen app (game, video, presentation) runs, only Critical and Throttling alert; the rest are held.</summary>
    public bool OnlyCriticalWhenFullscreen { get; init; } = true;
    public bool Sound { get; init; } = true;

    /// <summary>Service unreachable this long before "service stopped".</summary>
    public int ServiceLostSeconds { get; init; } = 30;
    /// <summary>A temperature missing this long before "sensor lost".</summary>
    public int SensorLostSeconds { get; init; } = 60;

    public static AlertSettings Recommended { get; } = new();

    public bool KindEnabled(ComponentKind kind) => kind switch
    {
        ComponentKind.Cpu => Cpu,
        ComponentKind.Gpu => Gpu,
        ComponentKind.Storage => Storage,
        _ => false,
    };
}

/// <summary>What the engine needs to know besides sensor data.</summary>
public sealed record AlertContext(
    bool ServiceConnected = true,
    bool FullscreenAppRunning = false,
    DateTimeOffset? PausedUntil = null);

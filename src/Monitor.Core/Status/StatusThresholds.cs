namespace PcHeatMonitor.Core.Status;

/// <summary>
/// How headroom to a part's own limit turns into a status word. Starting values, reasoning in comments;
/// task 04 revisits them with sources. Status is computed in the (read-only) service with these values;
/// user-tunable thresholds apply to alerts in the app (task 03), so the pipe never needs a write request.
/// </summary>
public sealed record StatusThresholds
{
    /// <summary>"Warm" when the smoothed temperature is within this many °C of the limit.</summary>
    public double WarmHeadroom { get; init; } = 20;

    /// <summary>"Hot" when within this many °C of the limit (e.g. CPU 87 °C+ with TjMax 95).</summary>
    public double HotHeadroom { get; init; } = 8;

    /// <summary>When a sensor has no critical temperature: "Critical" this many °C above its limit.</summary>
    public double CriticalAboveLimit { get; init; } = 3;

    /// <summary>A status only steps down after cooling this many °C past its threshold (no flapping).</summary>
    public double Hysteresis { get; init; } = 3;

    /// <summary>Warm/Hot use the average of the last N seconds, so a 1-second spike doesn't change the status.</summary>
    public int SmoothingSeconds { get; init; } = 10;

    // ---- Throttling (inferred: AMD and LHM expose no throttle-reason flags) ----

    /// <summary>Within this many °C of the limit to count as "at the limit".</summary>
    public double ThrottleNearLimit { get; init; } = 2.5;

    /// <summary>Clock at least this fraction below its recent peak.</summary>
    public double ThrottleClockDrop { get; init; } = 0.10;

    /// <summary>…while the load stays at least this high (otherwise the clock drop is just idling).</summary>
    public double ThrottleMinLoad { get; init; } = 80;

    /// <summary>Recent clock peak is taken over this window.</summary>
    public int ThrottleLookbackSeconds { get; init; } = 180;

    /// <summary>Condition must hold this long to enter Throttling, and be gone this long to leave it.</summary>
    public int ThrottleSustainSeconds { get; init; } = 5;

    public static StatusThresholds Recommended { get; } = new();
}

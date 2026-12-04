namespace PcHeatMonitor.Core.Tips;

/// <summary>
/// Every threshold the tips use, with its recommended value. Sources (checked 2026-11-25) are in the comments
/// below; where no authoritative source exists that's said too. All are user-editable.
/// </summary>
public sealed record TipSettings
{
    // ---- 1. Thermal throttling ----
    /// <summary>Throttling must last this long within the window to be a tip (brief dips are normal boost behaviour).</summary>
    public double ThrottleSeconds { get; init; } = 30;

    // ---- 2/3. Bottleneck (gaming) ----
    /// <summary>
    /// CPU-limited when the GPU averages below this % … Sources: wccftech "CPU or GPU bottleneck?" (GPU pinned
    /// ≥ 95 % = GPU-bound, well below 90 % with low power = CPU/platform-bound); Box.co.uk (CPU 95–100 % with GPU
    /// under 90 %). 85 leaves margin for normal dips.
    /// </summary>
    public double CpuBoundGpuBelow { get; init; } = 85;
    /// <summary>… while the busiest core averages at least this % (games are often limited by one main thread) …</summary>
    public double CpuBoundCoreAtLeast { get; init; } = 95;
    /// <summary>… or the whole CPU averages at least this %.</summary>
    public double CpuBoundTotalAtLeast { get; init; } = 90;
    /// <summary>Below this GPU load nothing is "running" on the GPU: no bottleneck verdict.</summary>
    public double BottleneckMinGpuLoad { get; init; } = 30;
    /// <summary>GPU-bound (normal) at or above this average GPU load (wccftech: ≥ 95 %).</summary>
    public double GpuBoundAtLeast { get; init; } = 95;
    /// <summary>Patterns must hold this long.</summary>
    public double BottleneckSeconds { get; init; } = 60;

    // ---- 4. GPU hotspot gap ----
    /// <summary>
    /// Hotspot (junction) minus core, averaged under load. No official AMD/NVIDIA figure exists; community
    /// consensus is ~10–15 °C typical, &gt; 20 °C worth a look, 22–30 °C common on RDNA2 (TechPowerUp and
    /// Tom's Hardware forums, Evetech). 25 °C keeps it a hint for clearly large gaps.
    /// </summary>
    public double HotspotGapAtLeast { get; init; } = 25;
    public double HotspotGapMinLoad { get; init; } = 80;

    // ---- 5. Hot at idle ----
    /// <summary>"Hot" while idle: within this many °C of the limit (the Warm band) …</summary>
    public double HotIdleHeadroom { get; init; } = 20;
    /// <summary>… while the part's load averages at most this % …</summary>
    public double HotIdleMaxLoad { get; init; } = 15;
    /// <summary>… for this long.</summary>
    public double HotIdleSeconds { get; init; } = 120;

    // ---- 6. Fast heat-up ----
    public double FastRiseDegrees { get; init; } = 20;
    public double FastRiseSeconds { get; init; } = 30;
    public double FastRiseNearLimit { get; init; } = 15;

    // ---- 7. SSD/NVMe hot: uses the drive's own warning temperature (SMART WCTEMP when exposed, else 70 °C,
    // the NVMe recommendation per Intel's composite-temperature white paper). ----
    public double SsdHotSeconds { get; init; } = 60;

    // ---- 8. RAM pressure ----
    public double RamPressureAtLeast { get; init; } = 90;
    public double RamPressureSeconds { get; init; } = 60;

    // ---- 9. Who heated it up: programs listed when they used at least this share of CPU/GPU in an episode ----
    public double WhoMinSharePercent { get; init; } = 10;

    // ---- AI / heavy work ----
    /// <summary>VRAM nearly full: jobs may spill to system RAM and slow down a lot.</summary>
    public double VramPressureAtLeast { get; init; } = 95;
    public double VramPressureMinGpuLoad { get; init; } = 50;
    /// <summary>Heat creep: temperature rising at least this many °C over a steady long job …</summary>
    public double HeatCreepDegrees { get; init; } = 5;
    /// <summary>… of at least this many minutes …</summary>
    public double HeatCreepMinutes { get; init; } = 45;
    /// <summary>… with the load averaging at least this %.</summary>
    public double HeatCreepMinLoad { get; init; } = 70;

    // ---- What's using your PC (task 09): per-program levels and tips ----
    /// <summary>
    /// A program is "Heavy" at this share of all CPU (25 % = 3 busy threads on a 12-thread CPU) or this GPU share;
    /// "Medium" from a fifth of the CPU value (about one busy thread) or a third of the GPU value. No external
    /// standard exists: chosen so a build or a game reads Heavy and a browser tab at rest reads Light.
    /// </summary>
    public double ProgramHeavyCpuAtLeast { get; init; } = 25;
    public double ProgramHeavyGpuAtLeast { get; init; } = 50;
    /// <summary>A program must stay Heavy this long before its tip shows (short bursts are normal).</summary>
    public double ProgramHeavySeconds { get; init; } = 60;
    /// <summary>The same program tip doesn't come back within this many minutes after it went away.</summary>
    public double ProgramTipCooldownMinutes { get; init; } = 15;

    public static TipSettings Recommended { get; } = new();
}

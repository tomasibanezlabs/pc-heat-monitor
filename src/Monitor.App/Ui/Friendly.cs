using PcHeatMonitor.App.Localization;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.App.Ui;

/// <summary>
/// Plain-language words for the Simple dashboard (task 08): what a part is ("Processor (CPU)"), how it's doing
/// ("Plenty of room") and what to do. The model name moves to a small subtitle.
/// </summary>
public static class Friendly
{
    /// <summary>Card title: "Processor (CPU)", "Storage (SSD)", "Memory (RAM)"…</summary>
    public static string Title(ComponentKind kind, string id, string name) => kind switch
    {
        ComponentKind.Cpu => Loc.T("Part.Cpu"),
        ComponentKind.Gpu => Loc.T("Part.Gpu"),
        ComponentKind.Storage => IsSsd(id, name) ? Loc.T("Part.Ssd") : Loc.T("Part.Drive"),
        ComponentKind.Motherboard => Loc.T("Part.Motherboard"),
        ComponentKind.Memory => Loc.T("Part.Memory"),
        _ => name,
    };

    /// <summary>"Processor", "Storage"… for sentences ("Processor is getting warm").</summary>
    public static string Short(ComponentKind kind) => Loc.T($"Part.Short.{ShortKey(kind)}");

    /// <summary>"processor", "drive"… inside a sentence ("Claude Code warmed up your processor").</summary>
    public static string Lower(ComponentKind kind) => Loc.T($"Part.Lower.{ShortKey(kind)}");

    private static string ShortKey(ComponentKind kind) => kind switch
    {
        ComponentKind.Cpu => "Cpu",
        ComponentKind.Gpu => "Gpu",
        ComponentKind.Storage => "Storage",
        ComponentKind.Motherboard => "Motherboard",
        ComponentKind.Memory => "Memory",
        _ => "Other",
    };

    /// <summary>NVMe drives and drives that say "SSD" in their name; anything else is "drive".</summary>
    internal static bool IsSsd(string id, string name) =>
        id.Contains("nvme", StringComparison.OrdinalIgnoreCase) || name.Contains("SSD", StringComparison.OrdinalIgnoreCase)
        || name.Contains("NVMe", StringComparison.OrdinalIgnoreCase);

    /// <summary>One plain line under the number: "Plenty of room", "Getting warm", "Close to its limit"…</summary>
    public static string Line(HeatStatus status) => status switch
    {
        HeatStatus.Fine => Loc.T("Plain.Fine"),
        HeatStatus.Warm => Loc.T("Plain.Warm"),
        HeatStatus.Hot => Loc.T("Plain.Hot"),
        HeatStatus.Throttling => Loc.T("Plain.Throttling"),
        HeatStatus.Critical => Loc.T("Plain.Critical"),
        _ => Loc.T("Plain.NoReading"),
    };

    /// <summary>The sentence under the headline: the hottest part and what to do about it.</summary>
    public static string SubSummary(ComponentStatus worst)
    {
        var part = Short(worst.Kind);
        var temp = Format.Temp(worst.Temperature);
        return worst.Status switch
        {
            <= HeatStatus.Fine => Loc.T("Sub.Fine", part, temp),
            HeatStatus.Warm => Loc.T("Sub.Warm", part, temp),
            HeatStatus.Hot => Loc.T("Sub.Hot", part, temp),
            HeatStatus.Throttling => Loc.T("Sub.Throttling", part, temp),
            _ => Loc.T("Sub.Critical", part, temp),
        };
    }

    /// <summary>How close to its limit, 0–1 (the headroom bar). Null when there's no limit to compare with.</summary>
    public static double? Fraction(double? temperature, double? limit) =>
        temperature is { } t && limit is { } l && l > 0 ? Math.Clamp(t / l, 0.02, 1) : null;

    /// <summary>"Most stressed" in words instead of a score (the score is minutes-hot based; see StressScore).</summary>
    public static string StressLevel(double score) => score switch
    {
        < 5 => Loc.T("Stress.Level.Low"),
        < 30 => Loc.T("Stress.Level.Mid"),
        _ => Loc.T("Stress.Level.High"),
    };
}

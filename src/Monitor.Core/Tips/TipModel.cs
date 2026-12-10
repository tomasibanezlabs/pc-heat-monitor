using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Core.Tips;

/// <summary>How risky the suggested action is. Never suggest overvolting or disabling protections.</summary>
public enum TipSafety
{
    /// <summary>Close a program, clean dust, check airflow, cap FPS, change a power plan.</summary>
    SafeForAnyone,
    /// <summary>Adjust a fan curve in the vendor's tool, reseat a cooler, check mounting.</summary>
    Careful,
    /// <summary>Repaste, undervolt: can void the warranty. Always said explicitly.</summary>
    ExpertWarrantyRisk,
}

public enum TipSeverity { Info, Advice, Warning }

/// <summary>Unit of a number in the evidence; the app formats it (°C, %, MHz…) in the user's language.</summary>
public enum EvidenceUnit
{
    Celsius, CelsiusDelta, Percent, MHz, Seconds, Minutes, MB, GB, Count, Text,
    // Added for the assistant (task 12); appended so stored values keep their numbers.
    /// <summary>A moment: Number is Unix seconds; shown as day + time in the user's time zone.</summary>
    Time, Mbps, Ms, Watts, Rpm,
    /// <summary>Text is a dictionary key, shown translated ("Part.Lower.Cpu" → "processor").</summary>
    Key,
}

/// <summary>One value in a piece of evidence: a number with its unit, or a text (a program or part name).</summary>
public sealed record EvidenceArg(double? Number, EvidenceUnit Unit, string? Text = null)
{
    public static EvidenceArg C(double v) => new(Math.Round(v, 1), EvidenceUnit.Celsius);
    /// <summary>A temperature difference (gap, rise, headroom): displayed without the °F offset.</summary>
    public static EvidenceArg D(double v) => new(Math.Round(v, 1), EvidenceUnit.CelsiusDelta);
    public static EvidenceArg Pct(double v) => new(Math.Round(v), EvidenceUnit.Percent);
    public static EvidenceArg MHz(double v) => new(Math.Round(v), EvidenceUnit.MHz);
    public static EvidenceArg Sec(double v) => new(Math.Round(v), EvidenceUnit.Seconds);
    public static EvidenceArg Min(double v) => new(Math.Round(v), EvidenceUnit.Minutes);
    public static EvidenceArg Mb(double v) => new(Math.Round(v), EvidenceUnit.MB);
    public static EvidenceArg Gb(double v) => new(Math.Round(v, 1), EvidenceUnit.GB);
    public static EvidenceArg N(double v) => new(v, EvidenceUnit.Count);
    public static EvidenceArg T(string s) => new(null, EvidenceUnit.Text, s);
    public static EvidenceArg At(DateTimeOffset t) => new(t.ToUnixTimeSeconds(), EvidenceUnit.Time);
    public static EvidenceArg Mbit(double v) => new(Math.Round(v, 1), EvidenceUnit.Mbps);
    public static EvidenceArg Millis(double v) => new(Math.Round(v), EvidenceUnit.Ms);
    public static EvidenceArg W(double v) => new(Math.Round(v), EvidenceUnit.Watts);
    public static EvidenceArg Rpm(double v) => new(Math.Round(v), EvidenceUnit.Rpm);
    public static EvidenceArg K(string key) => new(null, EvidenceUnit.Key, key);
}

/// <summary>A measured fact: dictionary key "Evidence.{Key}" with numbered placeholders for <see cref="Args"/>.</summary>
public sealed record EvidenceItem(string Key, IReadOnlyList<EvidenceArg> Args);

/// <summary>
/// One tip. Text lives in the ES/EN dictionaries: "Tip.{RuleId}.Title" / ".Why" / ".Do" (with
/// <see cref="TitleArgs"/>). <see cref="Evidence"/> is never empty: no tip without the measurements behind it.
/// </summary>
public sealed record Finding(
    string RuleId,
    string ComponentId,
    ComponentKind Kind,
    TipSeverity Severity,
    TipSafety Safety,
    DateTimeOffset From,
    DateTimeOffset To,
    IReadOnlyList<EvidenceItem> Evidence,
    IReadOnlyList<EvidenceArg>? TitleArgs = null,
    /// <summary>Values over [From, To] for a mini graph (usually the relevant temperature or load).</summary>
    IReadOnlyList<double>? Series = null)
{
    /// <summary>Stable identity for de-duplication and feedback: same rule on the same part.</summary>
    public string Key => $"{RuleId}|{ComponentId}";
}

/// <summary>A program (with what it launched) and how much it used, as % of the whole PC; memory in MB (private
/// working set). Names only; nothing else is kept.</summary>
public sealed record ProgramUsage(string Program, IReadOnlyList<string> Processes, double CpuPercent, double? GpuPercent = null,
    double? MemoryMb = null);

/// <summary>One second (or sample) of everything the rules may look at.</summary>
public sealed record RuleSample(
    DateTimeOffset Time,
    Snapshot Snapshot,
    IReadOnlyList<ComponentStatus> Statuses,
    IReadOnlyList<ProgramUsage>? TopPrograms = null);

/// <summary>Input for every rule: the recent window, episodes, longer history, and machine facts.</summary>
public sealed record RuleContext(
    DateTimeOffset Now,
    IReadOnlyList<RuleSample> Window,
    IReadOnlyList<HeatEpisode> Episodes,
    IReadOnlyDictionary<string, IReadOnlyList<HistoryPoint>>? DayHistory = null,
    bool OnBattery = false,
    bool PowerSaverPlan = false);

public interface ITipRule
{
    /// <summary>Stable id, used in dictionary keys, settings and feedback (e.g. "Throttling").</summary>
    string Id { get; }
    IEnumerable<Finding> Evaluate(RuleContext context, TipSettings settings);
}

using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Core.Programs;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.Core.Assistant;

/// <summary>
/// Everything the assistant may answer from, all local (task 12). Built by the app from what the dashboard already
/// has: the live snapshot, the last 7 days of history and hot spells, the internet card, the tips. Nothing here is
/// fetched from the internet.
/// </summary>
public sealed record PcFacts(
    DateTimeOffset Now,
    IReadOnlyList<ComponentSnapshot> Components,
    IReadOnlyList<ComponentStatus> Statuses,
    /// <summary>Programs using the most CPU/GPU right now (last ~10 s), names only.</summary>
    IReadOnlyList<ProgramUsage> TopPrograms,
    /// <summary>Hot spells of the last 7 days, open ones included.</summary>
    IReadOnlyList<HeatEpisode> Episodes,
    /// <summary>Last 7 days per component id, 10-minute points (temperature min/avg/max and load).</summary>
    IReadOnlyDictionary<string, IReadOnlyList<HistoryPoint>> WeekHistory,
    /// <summary>Null when the internet card is off.</summary>
    NetworkState? Network,
    IReadOnlyList<Finding> Tips,
    BottleneckVerdict? Bottleneck = null,
    TipSettings? Settings = null,
    /// <summary>Desktop or laptop (from whether Windows reports a battery); tailors upgrade advice (task 13).</summary>
    FormFactor Form = FormFactor.Unknown,
    /// <summary>Blue screens and unexpected restarts from Windows' System log, read locally; null if not read.</summary>
    CrashLog? Crashes = null)
{
    public TipSettings TipSettings => Settings ?? TipSettings.Recommended;

    public ComponentStatus? Status(ComponentKind kind) => Statuses.FirstOrDefault(s => s.Kind == kind && (kind != ComponentKind.Gpu || !IsIntegratedGpu(Component(s.ComponentId))))
                                                         ?? Statuses.FirstOrDefault(s => s.Kind == kind);

    public ComponentSnapshot? Component(string id) => Components.FirstOrDefault(c => c.Id == id);

    public ComponentSnapshot? Component(ComponentKind kind) => Status(kind) is { } s ? Component(s.ComponentId) : Components.FirstOrDefault(c => c.Kind == kind);

    /// <summary>Same test as the dashboard: a GPU with a small memory carve-out is the processor's built-in graphics.</summary>
    public static bool IsIntegratedGpu(ComponentSnapshot? c) => c?.Get(SensorRole.GpuVramTotal) is { } vram && vram < 2048;

    /// <summary>A dedicated graphics card (not the processor's built-in graphics), if there is one.</summary>
    public ComponentSnapshot? DedicatedGpu => Components.FirstOrDefault(c => c.Kind == ComponentKind.Gpu && !IsIntegratedGpu(c));

    public ComponentSnapshot? IntegratedGpu => Components.FirstOrDefault(c => c.Kind == ComponentKind.Gpu && IsIntegratedGpu(c));

    public IReadOnlyList<HistoryPoint> History(string componentId) =>
        WeekHistory.TryGetValue(componentId, out var h) ? h : [];

    /// <summary>Programs as the dashboard lists them (the monitor itself and idle excluded), busiest first.</summary>
    public IReadOnlyList<ProgramUsage> Programs => TopPrograms
        .Where(p => !ProgramActivity.IsExcluded(p.Program))
        .OrderByDescending(ProgramActivity.Weight).ToList();
}

/// <summary>What kind of question it is.</summary>
public enum Intent
{
    Unknown,
    Help,
    /// <summary>"How is my PC?" / "¿Está todo bien?"</summary>
    Overall,
    /// <summary>"Why is my PC hot?" (optionally about one part)</summary>
    WhyHot,
    /// <summary>"Is my CPU OK?"</summary>
    PartOk,
    /// <summary>"What's using my PC?"</summary>
    WhatsUsing,
    /// <summary>"Is my internet OK?"</summary>
    InternetOk,
    /// <summary>"Why is my Wi-Fi slow?"</summary>
    WifiSlow,
    /// <summary>"What happened yesterday at 21:00?" (or, with no time, the last 24 hours)</summary>
    WhatHappened,
    /// <summary>"Should I upgrade?"</summary>
    Upgrade,
    /// <summary>"What does throttling mean?"</summary>
    Explain,
    /// <summary>"Is 88 °C bad?"</summary>
    IsTempBad,
    /// <summary>"Why does my PC crash with a blue screen?" (Windows' System log, read locally; task 13)</summary>
    Crashes,
    /// <summary>A common question the app can't measure: general advice, labelled as such (task 13).</summary>
    General,
    /// <summary>A remark about the previous answer ("why did you answer the same?"): acknowledged, never the status (task 15).</summary>
    Meta,
}

/// <summary>Desktop or laptop. Unknown when Windows didn't say.</summary>
public enum FormFactor { Unknown, Desktop, Laptop }

/// <summary>Bundled general advice for things the app can't measure (task 13). Always labelled "not measured".</summary>
public enum AdviceTopic { SlowPc, FanNoise, WifiDrops, LeaveOn, CleanInside, Overclock }

/// <summary>Terms the assistant can explain (the bundled FAQ/glossary).</summary>
public enum Term { Throttling, Hotspot, Limit, Headroom, Jitter, PacketLoss, Latency, Vram, EffectiveClock, PageFile, Bottleneck }

/// <summary>
/// A question, understood. <see cref="At"/> is the moment asked about; <see cref="Temperature"/> is in °C.
/// <see cref="Confidence"/> is how sure the parser is (0–1); below <see cref="QuestionParser.Threshold"/> the intent is
/// <see cref="Intent.Unknown"/> and <see cref="Guess"/> keeps what it would have guessed (for the log, never answered).
/// <see cref="YesNo"/>: asked as a yes/no question, so an answer may start with "Yes,". <see cref="Usb"/>: the question
/// mentions USB (the crash answer says whether the log can tell). <see cref="Advice"/>: general advice to add.
/// <see cref="FollowUp"/>: "why?" / "explain more" about the previous answer, so the answer shows all its details (task 15).
/// </summary>
public sealed record ParsedQuestion(
    Intent Intent,
    ComponentKind? Part = null,
    DateTimeOffset? At = null,
    double? Temperature = null,
    Term? Term = null,
    double Confidence = 1,
    Intent? Guess = null,
    bool YesNo = false,
    AdviceTopic? Advice = null,
    bool Usb = false,
    bool FollowUp = false);

/// <summary>
/// One line of an answer: a dictionary key (full key, e.g. "Ask.Part.Fine" or "Tip.Throttling.Do") and the values
/// for its placeholders. The app turns it into words in the user's language, like tips' evidence.
/// </summary>
public sealed record ReplyLine(string Key, IReadOnlyList<EvidenceArg> Args)
{
    public static ReplyLine L(string key, params EvidenceArg[] args) => new(key, args);
}

/// <summary>
/// An offline answer: the short answer, the measurements behind it (evidence first, like tips), the time range they
/// cover, and what to do with its safety level. <see cref="Understood"/> is false when the question wasn't recognised:
/// then the app says so and shows the suggested questions. Nothing in it is invented: every number is measured here.
/// </summary>
public sealed record AssistantReply(
    Intent Intent,
    bool Understood,
    ReplyLine Headline,
    IReadOnlyList<ReplyLine> Evidence,
    ReplyLine? Range,
    ReplyLine? Todo,
    TipSafety? Safety,
    IReadOnlyList<ReplyLine> Notes)
{
    /// <summary>General advice (not measured), shown under its own label (task 13).</summary>
    public IReadOnlyList<ReplyLine> Advice { get; init; } = [];

    /// <summary>A button under the answer (e.g. open Windows' Reliability Monitor).</summary>
    public ReplyAction Action { get; init; }
}

/// <summary>Buttons an answer can offer. They only open things; nothing here changes the PC.</summary>
public enum ReplyAction { None, ReliabilityMonitor, AssistantSettings }

/// <summary>Kinds of crash Windows logs.</summary>
public enum CrashKind
{
    /// <summary>A blue screen (stop error): Windows Error Reporting event 1001 (BugCheck) after the restart.</summary>
    BlueScreen,
    /// <summary>Restarted without shutting down cleanly and no blue screen was recorded: Kernel-Power event 41 alone.</summary>
    UnexpectedRestart,
}

/// <summary>One crash. <see cref="StopCode"/> like "0x0000007E", blue screens only.</summary>
public sealed record CrashEvent(DateTimeOffset At, CrashKind Kind, string? StopCode = null);

/// <summary>Crashes found in the System log (newest first). <see cref="Readable"/> false: the log couldn't be read.</summary>
public sealed record CrashLog(IReadOnlyList<CrashEvent> Events, bool Readable = true)
{
    public static readonly CrashLog Unreadable = new([], false);
}

/// <summary>A suggested question: its label and what it means (so clicking it never depends on re-parsing text).</summary>
public sealed record SuggestedQuestion(ReplyLine Label, ParsedQuestion Question);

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
    TipSettings? Settings = null)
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
}

/// <summary>Terms the assistant can explain (the bundled FAQ/glossary).</summary>
public enum Term { Throttling, Hotspot, Limit, Headroom, Jitter, PacketLoss, Latency, Vram, EffectiveClock, PageFile, Bottleneck }

/// <summary>A question, understood. <see cref="At"/> is the moment asked about; <see cref="Temperature"/> is in °C.</summary>
public sealed record ParsedQuestion(
    Intent Intent,
    ComponentKind? Part = null,
    DateTimeOffset? At = null,
    double? Temperature = null,
    Term? Term = null);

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
    IReadOnlyList<ReplyLine> Notes);

/// <summary>A suggested question: its label and what it means (so clicking it never depends on re-parsing text).</summary>
public sealed record SuggestedQuestion(ReplyLine Label, ParsedQuestion Question);

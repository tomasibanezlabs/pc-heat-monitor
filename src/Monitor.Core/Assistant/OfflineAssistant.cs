using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Core.Programs;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;
using static PcHeatMonitor.Core.Tips.EvidenceArg;

namespace PcHeatMonitor.Core.Assistant;

/// <summary>
/// The offline assistant (task 12): answers from <see cref="PcFacts"/> only. Every answer leads with the measured
/// numbers and the time they cover, then one "what to do" line with its safety level, like the tips engine. It never
/// guesses: when a number isn't there it says so. Text is keys + values; the app words it in English or Spanish.
/// </summary>
public static class OfflineAssistant
{
    /// <summary>Hot spells and history the answers look at ("this week").</summary>
    public static readonly TimeSpan Week = TimeSpan.FromDays(7);

    public static AssistantReply Answer(ParsedQuestion q, PcFacts f)
    {
        var r = Topic(q, f);
        // Slow PC, fan noise, Wi-Fi drops: the measured answer, then general advice labelled "not measured" (task 13).
        if (q.Advice is { } a && r.Understood && q.Intent != Intent.General) r = r with { Advice = AdviceLines(a) };
        // Task 15: "why?" / "explain more" after an answer: what's behind it, not the same answer again. The short
        // answer becomes the first point and every measurement follows (the bubble shows them all).
        if (q.FollowUp && r.Understood && r.Intent is not (Intent.Help or Intent.Meta))
            r = r with { Headline = L("Ask.Follow.Headline"), Evidence = [r.Headline, .. r.Evidence] };
        return r;
    }

    private static AssistantReply Topic(ParsedQuestion q, PcFacts f) => q.Intent switch
    {
        Intent.Crashes => Crashes(f, q.Usb),
        Intent.General when q.Advice is { } topic => General(f, topic),
        Intent.Overall => Overall(f),
        Intent.WhyHot => WhyHot(f, q.Part),
        Intent.PartOk => PartOk(f, q.Part ?? ComponentKind.Cpu, q.YesNo),
        Intent.WhatsUsing => WhatsUsing(f),
        Intent.InternetOk => Internet(f, wifiFocus: false),
        Intent.WifiSlow => Internet(f, wifiFocus: true),
        Intent.WhatHappened => q.At is { } at ? WhatHappenedAt(f, at) : WhatHappenedRecently(f, q.Part),
        Intent.Upgrade => UpgradeAdvisor.Advise(f),
        Intent.Explain when q.Term is { } term => Explain(f, term),
        Intent.IsTempBad when q.Temperature is { } t => IsTempBad(f, t, q.Part),
        Intent.Help => new(Intent.Help, true, L("Ask.Help"), [], null, null, null, []),
        // Task 15: "why did you answer the same?": acknowledged and explained, never the status again.
        Intent.Meta => new(Intent.Meta, true, L("Ask.Meta.Headline"), [], null, null, null, [L("Ask.Meta.Why"), L("Ask.Meta.Try")]),
        _ => new(Intent.Unknown, false, L("Ask.Unknown"), [], null, null, null, []),
    };

    // ------------------------------------------------------------------ crashes and general advice (task 13)

    /// <summary>
    /// Blue screens and unexpected restarts from Windows' System log, last 7 days: counts, times, stop codes, and a hot
    /// spell at the same moment if there was one. Never a cause the log doesn't show; never a link to USB (not logged).
    /// </summary>
    private static AssistantReply Crashes(PcFacts f, bool usb)
    {
        var notes = new List<ReplyLine>();
        if (usb) notes.Add(L("Ask.Crash.Note.Usb"));
        if (f.Crashes is not { Readable: true } log)
            return new(Intent.Crashes, true, L("Ask.Crash.Unreadable"), [], null, CrashTodo(f), TipSafety.SafeForAnyone, notes) { Action = ReplyAction.ReliabilityMonitor };

        var week = log.Events.Where(e => e.At >= f.Now - Week && e.At <= f.Now).OrderByDescending(e => e.At).ToList();
        var blue = week.Count(e => e.Kind == CrashKind.BlueScreen);
        var restarts = week.Count - blue;
        var headline = blue > 0 ? L(blue == 1 ? "Ask.Crash.Blue.One" : "Ask.Crash.Blue.Many", N(blue))
            : restarts > 0 ? L(restarts == 1 ? "Ask.Crash.Restart.One" : "Ask.Crash.Restart.Many", N(restarts))
            : L("Ask.Crash.None");

        var ev = new List<ReplyLine>();
        if (blue > 0 && restarts > 0) ev.Add(L(restarts == 1 ? "Ask.Crash.Ev.AlsoRestart.One" : "Ask.Crash.Ev.AlsoRestart.Many", N(restarts)));
        foreach (var e in week.Take(3))
        {
            ev.Add(e.Kind == CrashKind.UnexpectedRestart ? L("Ask.Crash.Ev.Restart", At(e.At))
                : e.StopCode is not { } code ? L("Ask.Crash.Ev.BlueNoCode", At(e.At))
                : CrashLogBuilder.StopCodeName(code) is { } name ? L("Ask.Crash.Ev.BlueNamed", At(e.At), T(code), T(Breakable(name)))
                : L("Ask.Crash.Ev.Blue", At(e.At), T(code)));
            var hot = f.Episodes.FirstOrDefault(h => e.At >= h.Start - TimeSpan.FromMinutes(2) && e.At <= h.End + TimeSpan.FromMinutes(2));
            if (hot is not null) ev.Add(L("Ask.Crash.Ev.Hot", Part(hot.Kind), C(hot.PeakTemperature)));
        }
        if (week.Count > 3) ev.Add(L("Ask.Crash.Ev.More", N(week.Count - 3)));
        var codes = week.Where(e => e.Kind == CrashKind.BlueScreen && e.StopCode is not null).Select(e => e.StopCode!).Distinct().ToList();
        if (blue >= 2 && codes.Count == 1 && week.Count(e => e.StopCode == codes[0]) == blue) ev.Add(L("Ask.Crash.Ev.SameCode", T(codes[0])));
        if (week.Count == 0 && log.Events.Where(e => e.At < f.Now - Week).OrderByDescending(e => e.At).FirstOrDefault() is { } last)
            ev.Add(L("Ask.Crash.Ev.Last", At(last.At)));
        if (week.Count > 0) notes.Insert(0, L("Ask.Crash.Note.Cause"));

        return new(Intent.Crashes, true, headline, ev, L("Ask.Range.CrashLog"), week.Count > 0 ? CrashTodo(f) : L("Ask.Do.CrashNone"),
            TipSafety.SafeForAnyone, notes) { Action = ReplyAction.ReliabilityMonitor };
    }

    /// <summary>"SYSTEM_THREAD_EXCEPTION_NOT_HANDLED" may wrap after its underscores (a zero-width space), not mid-word.</summary>
    internal static string Breakable(string name) => name.Replace("_", "_\u200B", StringComparison.Ordinal);

    private static ReplyLine CrashTodo(PcFacts f) => L("Ask.Do.Crash", K(f.Form switch
    {
        FormFactor.Desktop => "Ask.Maker.Desktop",
        FormFactor.Laptop => "Ask.Maker.Laptop",
        _ => "Ask.Maker.Any",
    }));

    internal static IReadOnlyList<ReplyLine> AdviceLines(AdviceTopic t) => [L($"Ask.Gen.{t}.1"), L($"Ask.Gen.{t}.2"), L($"Ask.Gen.{t}.3")];

    /// <summary>Safety of a general-advice topic (overclocking and repasting can void a warranty).</summary>
    internal static TipSafety AdviceSafety(AdviceTopic t) => t switch
    {
        AdviceTopic.Overclock => TipSafety.ExpertWarrantyRisk,
        AdviceTopic.CleanInside => TipSafety.Careful,
        _ => TipSafety.SafeForAnyone,
    };

    /// <summary>
    /// A question the app can't measure: short general advice, labelled "not measured". Where this PC's numbers help
    /// (overclocking, cleaning), the current temperatures and this week's hot spells come first.
    /// </summary>
    private static AssistantReply General(PcFacts f, AdviceTopic topic)
    {
        var ev = new List<ReplyLine>();
        if (topic is AdviceTopic.Overclock or AdviceTopic.CleanInside)
        {
            foreach (var s in TempParts(f).Where(s => !(s.Kind == ComponentKind.Gpu && PcFacts.IsIntegratedGpu(f.Component(s.ComponentId)))).Take(2))
                ev.Add(s.Headroom is { } h
                    ? h >= 0 ? L("Ask.Ev.PartTemp", K($"Part.Short.{s.Kind}"), C(s.Temperature!.Value), D(h))
                             : L("Ask.Ev.PartTempOver", K($"Part.Short.{s.Kind}"), C(s.Temperature!.Value), D(-h))
                    : L("Ask.Ev.PartTempNoLimit", K($"Part.Short.{s.Kind}"), C(s.Temperature!.Value)));
            var spells = Spells(f, null, Week);
            ev.Add(spells.Count > 0 ? L("Ask.Ev.SpellsWeek", N(spells.Count)) : L("Ask.Ev.NoSpellsWeek"));
        }
        return new(Intent.General, true, L($"Ask.Gen.{topic}.Title"), ev, ev.Count > 0 ? L("Ask.Range.NowAndWeek") : null, null, AdviceSafety(topic), [])
        {
            Advice = AdviceLines(topic),
        };
    }

    // ------------------------------------------------------------------ helpers

    internal static ReplyLine L(string key, params EvidenceArg[] args) => ReplyLine.L(key, args);

    internal static EvidenceArg Part(ComponentKind k) => K($"Part.Lower.{k}");
    internal static EvidenceArg Word(HeatStatus s) => K($"Status.{s}");

    private static readonly ReplyLine Nothing = L("Ask.Do.Nothing");

    /// <summary>Airflow advice worded for a desktop or a laptop (task 13).</summary>
    internal static ReplyLine Airflow(PcFacts f) => L(f.Form switch
    {
        FormFactor.Desktop => "Ask.Do.Airflow.Desktop",
        FormFactor.Laptop => "Ask.Do.Airflow.Laptop",
        _ => "Ask.Do.Airflow",
    });

    /// <summary>Parts that report a temperature, worst first (status, then least headroom).</summary>
    internal static IEnumerable<ComponentStatus> TempParts(PcFacts f) => f.Statuses
        .Where(s => s.Temperature is not null)
        .OrderByDescending(s => s.Status).ThenBy(s => s.Headroom ?? double.MaxValue);

    internal static EvidenceArg LimitSource(SensorLimit l) => K($"Ask.Limit.{l.Source}");

    private static ReplyLine TempNow(ComponentStatus s) =>
        s.Limit is { } l ? L("Ask.Ev.TempNow", C(s.Temperature!.Value), C(l.Warning), LimitSource(l)) : L("Ask.Ev.TempNoLimit", C(s.Temperature!.Value));

    /// <summary>The tip that's active for this part right now, if any (its "do" line is the advice).</summary>
    private static Finding? TipFor(PcFacts f, string componentId) =>
        f.Tips.Where(t => t.ComponentId == componentId).OrderByDescending(t => t.Severity).FirstOrDefault();

    private static (ReplyLine, TipSafety) DoFromTip(Finding t) => (L($"Tip.{t.RuleId}.Do"), t.Safety);

    internal static IReadOnlyList<HeatEpisode> Spells(PcFacts f, ComponentKind? kind, TimeSpan within) => f.Episodes
        .Where(e => e.End >= f.Now - within && (kind is null || e.Kind == kind))
        .OrderByDescending(e => e.Start).ToList();

    internal static double? Share(IReadOnlyList<HistoryPoint> points, double atLeast)
    {
        var loads = points.Where(p => p.Load is not null).Select(p => p.Load!.Value).ToList();
        return loads.Count == 0 ? null : (double)loads.Count(v => v >= atLeast) / loads.Count;
    }

    internal static double? AvgLoad(IReadOnlyList<HistoryPoint> points)
    {
        var loads = points.Where(p => p.Load is not null).Select(p => p.Load!.Value).ToList();
        return loads.Count == 0 ? null : loads.Average();
    }

    internal static double? MaxTemp(IReadOnlyList<HistoryPoint> points)
    {
        var t = points.Where(p => p.Max is not null).Select(p => p.Max!.Value).ToList();
        return t.Count == 0 ? null : t.Max();
    }

    /// <summary>Memory in GB: used and total, from the RAM sensors.</summary>
    internal static (double Used, double Total)? Ram(PcFacts f) =>
        f.Component(ComponentKind.Memory) is { } m && m.Get(SensorRole.MemoryUsed) is { } u && m.Get(SensorRole.MemoryAvailable) is { } a
            ? (u, u + a) : null;

    internal static double? RamLoad(PcFacts f) =>
        f.Status(ComponentKind.Memory)?.Load ?? f.Component(ComponentKind.Memory)?.Get(SensorRole.MemoryLoad);

    private static ReplyLine? LoadLine(ComponentStatus s) => s.Load is { } l ? L("Ask.Ev.Load", Pct(l)) : null;

    private static IEnumerable<ReplyLine> PartNumbers(ComponentStatus s)
    {
        if (s.Temperature is not null) yield return TempNow(s);
        if (LoadLine(s) is { } load) yield return load;
        if (s.Clock is { } c) yield return L("Ask.Ev.Clock", MHz(c));
        if (s.Power is { } p) yield return L("Ask.Ev.Power", W(p));
        if (s.Fan is { } fan) yield return L("Ask.Ev.Fan", Rpm(fan));
    }

    private static ReplyLine SpellLine(HeatEpisode e) =>
        L("Ask.Ev.Spell", Part(e.Kind), At(e.Start), At(e.End), C(e.PeakTemperature));

    private static ReplyLine? SpellWho(HeatEpisode e) =>
        e.TopPrograms?.Where(p => !ProgramActivity.IsExcluded(p.Program)).OrderByDescending(ProgramActivity.Weight).FirstOrDefault() is { } p
            ? L("Ask.Ev.SpellWho", T(p.Program), Pct(ProgramActivity.Weight(p)))
            : null;

    private static ReplyLine Integrated(PcFacts f)
    {
        var cpu = f.Status(ComponentKind.Cpu);
        return cpu is null
            ? L("Ask.Gpu.IntegratedNoCpu")
            : L("Ask.Gpu.Integrated", T(cpu.Name), Word(cpu.Status));
    }

    // ------------------------------------------------------------------ answers

    private static AssistantReply Overall(PcFacts f)
    {
        var parts = TempParts(f).ToList();
        var worst = parts.FirstOrDefault();
        var headline = worst is null || worst.Status <= HeatStatus.Fine
            ? L("Ask.Overall.Fine")
            : worst.Status switch
            {
                HeatStatus.Warm => L("Ask.Overall.Warm", Part(worst.Kind), C(worst.Temperature!.Value)),
                HeatStatus.Hot => L("Ask.Overall.Hot", Part(worst.Kind), C(worst.Temperature!.Value), C(worst.Limit?.Warning ?? 0)),
                HeatStatus.Throttling => L("Ask.Overall.Throttling", Part(worst.Kind), C(worst.Temperature!.Value)),
                _ => L("Ask.Overall.Critical", Part(worst.Kind), C(worst.Temperature!.Value)),
            };

        var ev = new List<ReplyLine>();
        foreach (var s in parts.Take(4))
        {
            if (s.Kind == ComponentKind.Gpu && PcFacts.IsIntegratedGpu(f.Component(s.ComponentId))) continue;
            ev.Add(s.Headroom is { } h
                ? h >= 0 ? L("Ask.Ev.PartTemp", K($"Part.Short.{s.Kind}"), C(s.Temperature!.Value), D(h))
                         : L("Ask.Ev.PartTempOver", K($"Part.Short.{s.Kind}"), C(s.Temperature!.Value), D(-h))
                : L("Ask.Ev.PartTempNoLimit", K($"Part.Short.{s.Kind}"), C(s.Temperature!.Value)));
        }
        if (RamLoad(f) is { } ram) ev.Add(L("Ask.Ev.Memory", Pct(ram)));
        if (f.Network is { Verdict: not NetworkVerdict.Unknown } n) ev.Add(L("Ask.Ev.Net", K($"Net.Verdict.{n.Verdict}")));
        var spells = Spells(f, null, Week).Count;
        ev.Add(spells > 0 ? L("Ask.Ev.SpellsWeek", N(spells)) : L("Ask.Ev.NoSpellsWeek"));

        var (todo, safety) = worst is { Status: >= HeatStatus.Hot } && TipFor(f, worst.ComponentId) is { } tip ? DoFromTip(tip)
            : worst is { Status: >= HeatStatus.Hot } ? (Airflow(f), TipSafety.SafeForAnyone)
            : (Nothing, TipSafety.SafeForAnyone);
        return new(Intent.Overall, true, headline, ev, L("Ask.Range.NowAndWeek"), todo, safety, []);
    }

    private static AssistantReply WhyHot(PcFacts f, ComponentKind? kind)
    {
        if (kind == ComponentKind.Gpu && f.DedicatedGpu is null && f.IntegratedGpu is not null)
            return new(Intent.WhyHot, true, Integrated(f), [], L("Ask.Range.Now"), null, null, []);
        var s = kind is { } k ? f.Status(k) : TempParts(f).FirstOrDefault();
        if (s is null)
            return new(Intent.WhyHot, true, kind is { } missing ? L("Ask.Part.Missing", Part(missing)) : L("Ask.Hot.NoSensors"), [], null, null, null, []);
        if (s.Temperature is not { } temp)
            return new(Intent.WhyHot, true, L("Ask.Part.NoTemp", Part(s.Kind)), [.. PartNumbers(s)], L("Ask.Range.Now"), null, null, []);

        var recent = Spells(f, s.Kind, TimeSpan.FromDays(1)).FirstOrDefault();
        var head = s.Headroom ?? 0;
        var headline = s.Status switch
        {
            HeatStatus.Critical => L("Ask.Hot.Critical", Part(s.Kind), C(temp)),
            HeatStatus.Throttling => L("Ask.Hot.Throttling", Part(s.Kind), C(temp)),
            HeatStatus.Hot => L("Ask.Hot.Hot", Part(s.Kind), C(temp), D(head)),
            _ when recent is not null => L("Ask.Hot.WasHot", Part(s.Kind), C(temp), At(recent.Start), C(recent.PeakTemperature)),
            HeatStatus.Warm => L("Ask.Hot.Warm", Part(s.Kind), C(temp), D(head)),
            HeatStatus.Unknown => L("Ask.Part.NoLimit", Part(s.Kind), C(temp)),
            _ => L("Ask.Hot.NotHot", Part(s.Kind), C(temp), D(head)),
        };

        var ev = PartNumbers(s).ToList();
        var top = TopProgramFor(f, s.Kind);
        if (top is { } p)
            ev.Add(s.Kind == ComponentKind.Gpu ? L("Ask.Ev.ProgramGpu", T(p.Program), Pct(p.GpuPercent ?? 0))
                                               : L("Ask.Ev.ProgramCpu", T(p.Program), Pct(p.CpuPercent)));
        if (recent is not null)
        {
            ev.Add(SpellLine(recent));
            if (SpellWho(recent) is { } who) ev.Add(who);
        }

        ReplyLine todo; TipSafety safety;
        if (TipFor(f, s.ComponentId) is { } tip) (todo, safety) = DoFromTip(tip);
        else if (s.Status >= HeatStatus.Warm && top is { } heavy && ProgramActivity.Level(heavy, f.TipSettings) == ProgramLevel.Heavy)
            (todo, safety) = (L("Ask.Do.HeavyProgram", T(heavy.Program)), TipSafety.SafeForAnyone);
        else if (s.Status >= HeatStatus.Hot && (s.Load ?? 100) < 30) (todo, safety) = (L("Ask.Do.IdleHot"), TipSafety.SafeForAnyone);
        else if (s.Status >= HeatStatus.Hot) (todo, safety) = (Airflow(f), TipSafety.SafeForAnyone);
        else (todo, safety) = (Nothing, TipSafety.SafeForAnyone);

        return new(Intent.WhyHot, true, headline, ev, L(recent is null ? "Ask.Range.Now" : "Ask.Range.NowAndDay"), todo, safety, []);
    }

    /// <summary>The program using this part the most right now (GPU share for the graphics card, CPU share otherwise).</summary>
    private static ProgramUsage? TopProgramFor(PcFacts f, ComponentKind kind)
    {
        var list = f.Programs;
        var p = kind == ComponentKind.Gpu
            ? list.Where(x => (x.GpuPercent ?? 0) >= 5).OrderByDescending(x => x.GpuPercent).FirstOrDefault()
            : list.Where(x => x.CpuPercent >= 5).OrderByDescending(x => x.CpuPercent).FirstOrDefault();
        return p;
    }

    private static AssistantReply PartOk(PcFacts f, ComponentKind kind, bool yesNo = false)
    {
        if (kind == ComponentKind.Memory) return MemoryOk(f);
        if (kind == ComponentKind.Gpu && f.DedicatedGpu is null && f.IntegratedGpu is not null)
            return new(Intent.PartOk, true, Integrated(f), [], L("Ask.Range.Now"), Nothing, TipSafety.SafeForAnyone, []);
        var s = f.Status(kind);
        if (s is null) return new(Intent.PartOk, true, L("Ask.Part.Missing", Part(kind)), [], null, null, null, []);
        if (s.Temperature is not { } temp)
            return new(Intent.PartOk, true, L("Ask.Part.NoTemp", Part(kind)), [.. PartNumbers(s)], L("Ask.Range.Now"), null, null, []);

        var head = s.Headroom ?? 0;
        var headline = s.Status switch
        {
            // "Yes, …" only when asked a yes/no question (task 13).
            HeatStatus.Fine => L(yesNo ? "Ask.Part.Fine" : "Ask.Part.Fine.Plain", Part(kind), C(temp), D(head)),
            HeatStatus.Warm => L("Ask.Part.Warm", Part(kind), C(temp), D(head)),
            HeatStatus.Hot => L("Ask.Part.Hot", Part(kind), C(temp), D(head)),
            HeatStatus.Throttling => L("Ask.Part.Throttling", Part(kind), C(temp)),
            HeatStatus.Critical => L("Ask.Part.Critical", Part(kind), C(temp)),
            _ => L("Ask.Part.NoLimit", Part(kind), C(temp)),
        };

        var ev = PartNumbers(s).ToList();
        if (MaxTemp(f.History(s.ComponentId)) is { } max) ev.Add(L("Ask.Ev.WeekMax", C(max)));
        var spells = Spells(f, kind, Week);
        ev.Add(spells.Count > 0 ? L("Ask.Ev.SpellsWeekPart", N(spells.Count)) : L("Ask.Ev.NoSpellsWeekPart"));
        var throttled = spells.Sum(e => e.ThrottledSeconds);
        if (throttled > 0) ev.Add(L("Ask.Ev.ThrottledWeek", Sec(throttled)));

        var (todo, safety) = TipFor(f, s.ComponentId) is { } tip ? DoFromTip(tip)
            : s.Status >= HeatStatus.Hot || throttled >= 60 ? (Airflow(f), TipSafety.SafeForAnyone)
            : (Nothing, TipSafety.SafeForAnyone);
        return new(Intent.PartOk, true, headline, ev, L("Ask.Range.NowAndWeek"), todo, safety, []);
    }

    private static AssistantReply MemoryOk(PcFacts f)
    {
        var load = RamLoad(f);
        if (load is null) return new(Intent.PartOk, true, L("Ask.Part.Missing", Part(ComponentKind.Memory)), [], null, null, null, []);
        var busy = load >= 85;
        var ev = new List<ReplyLine>();
        if (Ram(f) is { } r) ev.Add(L("Ask.Ev.RamUsed", Gb(r.Used), Gb(r.Total), Pct(load.Value)));
        else ev.Add(L("Ask.Ev.Memory", Pct(load.Value)));
        if (f.Status(ComponentKind.Memory) is { } ms && f.History(ms.ComponentId) is { Count: > 0 } h && AvgLoad(h) is { } avg)
            ev.Add(L("Ask.Ev.RamWeek", Pct(avg), Pct(100 * (Share(h, 85) ?? 0))));
        var hog = f.Programs.Where(p => p.MemoryMb is > 0).OrderByDescending(p => p.MemoryMb).FirstOrDefault();
        if (hog is not null) ev.Add(L("Ask.Ev.RamTop", T(hog.Program), Mb(hog.MemoryMb!.Value)));
        var todo = !busy ? Nothing : hog is not null ? L("Ask.Do.FreeMemory", T(hog.Program)) : L("Ask.Do.FreeMemoryPlain");
        return new(Intent.PartOk, true, L(busy ? "Ask.Ram.Busy" : "Ask.Ram.Fine", Pct(load.Value)), ev, L("Ask.Range.NowAndWeek"),
            todo, TipSafety.SafeForAnyone, []);
    }

    private static AssistantReply WhatsUsing(PcFacts f)
    {
        var list = f.Programs;
        if (list.Count == 0)
            return new(Intent.WhatsUsing, true, L("Ask.Using.NoData"), [], L("Ask.Range.Seconds"), null, null, []);
        var top = list[0];
        var heavy = ProgramActivity.Level(top, f.TipSettings) == ProgramLevel.Heavy;
        var ev = new List<ReplyLine>();
        foreach (var p in list.Take(3))
            ev.Add(p.GpuPercent is >= 1
                ? L("Ask.Ev.ProgramShare", T(p.Program), Pct(p.CpuPercent), Pct(p.GpuPercent.Value))
                : L("Ask.Ev.ProgramShareCpu", T(p.Program), Pct(p.CpuPercent)));
        if (f.Component(ComponentKind.Cpu)?.Get(SensorRole.CpuTotalLoad) is { } cpu) ev.Add(L("Ask.Ev.CpuTotal", Pct(cpu)));
        if (f.DedicatedGpu?.Get(SensorRole.GpuLoad) is { } gpu) ev.Add(L("Ask.Ev.GpuTotal", Pct(gpu)));
        return new(Intent.WhatsUsing, true, L(heavy ? "Ask.Using.Heavy" : "Ask.Using.Light", T(top.Program)), ev, L("Ask.Range.Seconds"),
            heavy ? L("Ask.Do.CloseIfNotNeeded", T(top.Program)) : Nothing, TipSafety.SafeForAnyone, []);
    }

    /// <summary>The card's one-line problem as a reply line (same keys and values as the Internet card).</summary>
    internal static ReplyLine? ProblemLine(NetworkState st) => st.Problem switch
    {
        NetworkProblem.None => null,
        NetworkProblem.Dropping => L(st.Kind == LinkKind.Wifi ? "Net.Problem.Dropping.Wifi" : "Net.Problem.Dropping", N(st.DropsLastHour)),
        NetworkProblem.WeakSignal or NetworkProblem.FairSignal => L($"Net.Problem.{st.Problem}", Pct(st.SignalPercent ?? 0)),
        NetworkProblem.RouterLoss => L("Net.Problem.RouterLoss", Pct(st.Router.LossPercent)),
        NetworkProblem.RouterSlow => L("Net.Problem.RouterSlow", Millis(st.Router.LatencyMs ?? 0)),
        NetworkProblem.Jitter => L("Net.Problem.Jitter", Millis(st.Router.JitterMs ?? st.Internet.JitterMs ?? 0)),
        NetworkProblem.InternetLoss => L("Net.Problem.InternetLoss", Pct(st.Internet.LossPercent)),
        NetworkProblem.InternetSlow => L("Net.Problem.InternetSlow", Millis(st.Internet.LatencyMs ?? 0)),
        _ => L($"Net.Problem.{st.Problem}"),
    };

    /// <summary>Why a problem happens: the Internet card's own explanation (task 15, for "why?").</summary>
    internal static ReplyLine? ProblemWhy(NetworkProblem p) => p switch
    {
        NetworkProblem.None => null,
        NetworkProblem.FairSignal or NetworkProblem.WeakSignal => L("Tip.Net.WeakSignal.Why"),
        NetworkProblem.RouterLoss or NetworkProblem.RouterSlow or NetworkProblem.Jitter => L("Tip.Net.Router.Why"),
        NetworkProblem.InternetLoss or NetworkProblem.InternetSlow => L("Tip.Net.Internet.Why"),
        _ => L($"Tip.Net.{p}.Why"),
    };

    /// <summary>The Internet card's own tip for a problem (all are safe for anyone).</summary>
    internal static ReplyLine? ProblemDo(NetworkProblem p) => p switch
    {
        NetworkProblem.None => null,
        NetworkProblem.FairSignal or NetworkProblem.WeakSignal => L("Tip.Net.WeakSignal.Do"),
        NetworkProblem.RouterLoss or NetworkProblem.RouterSlow or NetworkProblem.Jitter => L("Tip.Net.Router.Do"),
        NetworkProblem.InternetLoss or NetworkProblem.InternetSlow => L("Tip.Net.Internet.Do"),
        _ => L($"Tip.Net.{p}.Do"),
    };

    private static AssistantReply Internet(PcFacts f, bool wifiFocus)
    {
        var intent = wifiFocus ? Intent.WifiSlow : Intent.InternetOk;
        if (f.Network is not { } st)
            return new(intent, true, L("Ask.Net.Off"), [], null, null, null, []);
        if (st.Verdict == NetworkVerdict.Unknown)
            return new(intent, true, L("Ask.Net.Measuring"), [], null, null, null, []);

        var ev = new List<ReplyLine> { L("Ask.Ev.NetType", K(st.Kind switch { LinkKind.Wifi => "Net.Wifi", LinkKind.Ethernet => "Net.Ethernet", _ => "Net.OtherLink" })) };
        if (st.Kind == LinkKind.Wifi && st.SignalPercent is { } sig) ev.Add(L("Ask.Ev.Signal", Pct(sig)));
        if (st.LinkMbps is { } link) ev.Add(L("Ask.Ev.Link", Mbit(link)));
        if (st.RouterSilent) ev.Add(L("Ask.Ev.RouterSilent"));
        else if (st.Router.LatencyMs is { } rl) ev.Add(L("Ask.Ev.Router", Millis(rl), Millis(st.Router.JitterMs ?? 0), Pct(st.Router.LossPercent)));
        if (st.InternetCheckOn && st.Internet.LatencyMs is { } il) ev.Add(L("Ask.Ev.InternetCheck", Millis(il), Pct(st.Internet.LossPercent)));
        ev.Add(L("Ask.Ev.SpeedNow", Mbit(st.DownMbps), Mbit(st.UpMbps)));
        ev.Add(L("Ask.Ev.Drops", N(st.DropsToday), N(st.DropsLastHour)));

        var notes = new List<ReplyLine>();
        ReplyLine headline; ReplyLine? todo;
        var problem = ProblemLine(st);
        if (wifiFocus && st.Kind != LinkKind.Wifi) notes.Add(L("Ask.Wifi.NotWifi"));

        if (problem is not null)
        {
            headline = problem;
            todo = ProblemDo(st.Problem);
            // "Why is my Wi-Fi slow?" (or "why?" after "is my internet OK?"): the reason behind the problem (task 15).
            if (wifiFocus && ProblemWhy(st.Problem) is { } why) notes.Insert(0, why);
        }
        else if (wifiFocus && st.Kind == LinkKind.Wifi && (st.DownMbps + st.UpMbps >= 50 || st.LinkMbps is { } l && st.DownMbps + st.UpMbps >= 0.6 * l))
        {
            headline = L("Ask.Wifi.Busy", Mbit(st.DownMbps + st.UpMbps));
            todo = L("Ask.Do.WifiBusy");
        }
        else if (wifiFocus && st.Kind == LinkKind.Wifi)
        {
            headline = L("Ask.Wifi.LooksFine", Pct(st.SignalPercent ?? 0));
            todo = L("Ask.Do.SpeedTest");
        }
        else
        {
            headline = L(st.Verdict == NetworkVerdict.Good ? "Ask.Net.Good" : "Ask.Net.Fair");
            todo = st.Verdict == NetworkVerdict.Good ? Nothing : L("Tip.Net.Router.Do");
        }
        if (!st.InternetCheckOn && (wifiFocus || st.Verdict != NetworkVerdict.Good)) notes.Add(L("Ask.Net.CheckOffNote"));
        return new(intent, true, headline, ev, L("Ask.Range.Minute"), todo, TipSafety.SafeForAnyone, notes);
    }

    private static AssistantReply WhatHappenedRecently(PcFacts f, ComponentKind? kind)
    {
        var spells = Spells(f, kind, TimeSpan.FromDays(1));
        var ev = new List<ReplyLine>();
        foreach (var e in spells.Take(4))
        {
            ev.Add(SpellLine(e));
            if (SpellWho(e) is { } who) ev.Add(who);
        }
        if (f.Network is { } n && kind is null) ev.Add(L("Ask.Ev.DropsToday", N(n.DropsToday)));
        var throttled = spells.Any(e => e.ThrottledSeconds > 0);
        var headline = spells.Count == 0 ? L("Ask.Recent.Calm") : L("Ask.Recent.Spells", N(spells.Count));
        return new(Intent.WhatHappened, true, headline, ev, L("Ask.Range.Day"),
            throttled ? Airflow(f) : Nothing, TipSafety.SafeForAnyone, []);
    }

    private static AssistantReply WhatHappenedAt(PcFacts f, DateTimeOffset at)
    {
        var from = at.AddMinutes(-30);
        var to = at.AddMinutes(30);
        var range = L("Ask.Range.Window", At(from), At(to));
        if (at < f.Now - Week)
            return new(Intent.WhatHappened, true, L("Ask.When.TooOld"), [], null, null, null, []);
        if (at > f.Now)
            return new(Intent.WhatHappened, true, L("Ask.When.Future"), [], null, null, null, []);

        var spells = f.Episodes.Where(e => e.Start <= to && e.End >= from).OrderByDescending(e => e.PeakStatus).ThenByDescending(e => e.PeakTemperature).ToList();
        var ev = new List<ReplyLine>();
        var any = false;
        foreach (var s in f.Statuses)
        {
            var pts = f.History(s.ComponentId).Where(p => p.Time >= from && p.Time <= to).ToList();
            if (pts.Count == 0) continue;
            any = true;
            if (s.Kind == ComponentKind.Memory)
            {
                if (AvgLoad(pts) is { } m) ev.Add(L("Ask.Ev.WhenMemory", Pct(m)));
            }
            else if (MaxTemp(pts) is { } max)
                ev.Add(AvgLoad(pts) is { } load ? L("Ask.Ev.WhenPart", K($"Part.Short.{s.Kind}"), C(max), Pct(load))
                                                : L("Ask.Ev.WhenPartTemp", K($"Part.Short.{s.Kind}"), C(max)));
        }
        if (!any && spells.Count == 0)
            return new(Intent.WhatHappened, true, L("Ask.When.NoData", At(at)), [], range, null, null, []);

        foreach (var e in spells.Take(2)) if (SpellWho(e) is { } who) ev.Add(who);
        var first = spells.FirstOrDefault();
        var headline = first is null ? L("Ask.When.Calm", At(at))
            : L("Ask.When.Hot", At(at), Part(first.Kind), At(first.Start), At(first.End), C(first.PeakTemperature));
        var todo = spells.Any(e => e.ThrottledSeconds > 0) ? Airflow(f) : Nothing;
        return new(Intent.WhatHappened, true, headline, ev, range, todo, TipSafety.SafeForAnyone, []);
    }

    /// <summary>Typical limits when a part doesn't report its own (same spirit as the defaults in the status code).</summary>
    private static double? TypicalLimit(ComponentKind k) => k switch
    {
        ComponentKind.Cpu => 95,
        ComponentKind.Gpu => 83,
        ComponentKind.Storage => 70,
        _ => null,
    };

    private static AssistantReply IsTempBad(PcFacts f, double t, ComponentKind? asked)
    {
        var kind = asked is ComponentKind.Cpu or ComponentKind.Gpu or ComponentKind.Storage ? asked.Value : ComponentKind.Cpu;
        if (kind == ComponentKind.Gpu && f.DedicatedGpu is null) kind = ComponentKind.Cpu;
        var s = f.Status(kind);
        var own = s?.Limit;
        var limit = own?.Warning ?? TypicalLimit(kind);
        if (limit is not { } lim)
            return new(Intent.IsTempBad, true, L("Ask.TempQ.NoLimit", C(t)), [], null, null, null, []);

        var gap = lim - t;
        var headline = gap >= 15 ? L("Ask.TempQ.Fine", C(t), Part(kind), D(gap), C(lim))
            : gap >= 5 ? L("Ask.TempQ.Warm", C(t), Part(kind), D(gap), C(lim))
            : gap > 0 ? L("Ask.TempQ.Near", C(t), Part(kind), C(lim))
            : L("Ask.TempQ.Over", C(t), Part(kind), C(lim));

        var ev = new List<ReplyLine>
        {
            own is not null ? L("Ask.Ev.LimitSource", Part(kind), C(lim), LimitSource(own)) : L("Ask.Ev.LimitTypical", Part(kind), C(lim)),
        };
        if (s?.Temperature is { } now) ev.Add(L("Ask.Ev.TempNowPart", Part(kind), C(now)));
        if (s is not null && MaxTemp(f.History(s.ComponentId)) is { } max) ev.Add(L("Ask.Ev.WeekMax", C(max)));
        var notes = new List<ReplyLine>();
        if (asked is null) notes.Add(L("Ask.TempQ.AssumedPart", Part(kind)));
        return new(Intent.IsTempBad, true, headline, ev, L("Ask.Range.NowAndWeek"),
            gap < 5 ? Airflow(f) : Nothing, TipSafety.SafeForAnyone, notes);
    }

    private static AssistantReply Explain(PcFacts f, Term term)
    {
        var ev = new List<ReplyLine>();
        switch (term)
        {
            case Term.Throttling:
                var secs = Spells(f, null, Week).Sum(e => e.ThrottledSeconds);
                ev.Add(secs > 0 ? L("Ask.Ev.ThrottledWeekAny", Sec(secs)) : L("Ask.Ev.NoThrottleWeek"));
                break;
            case Term.Hotspot when f.DedicatedGpu is { } g && g.Get(SensorRole.GpuCoreTemp) is { } core && g.Get(SensorRole.GpuHotspotTemp) is { } hot:
                ev.Add(L("Ask.Ev.HotspotNow", C(core), C(hot)));
                break;
            case Term.Limit or Term.Headroom:
                foreach (var s in TempParts(f).Where(s => s.Limit is not null).Take(2))
                    ev.Add(L("Ask.Ev.LimitSource", Part(s.Kind), C(s.Limit!.Warning), LimitSource(s.Limit)));
                break;
            case Term.Jitter or Term.PacketLoss or Term.Latency when f.Network is { RouterSilent: false, Router.LatencyMs: { } ms } n:
                ev.Add(L("Ask.Ev.Router", Millis(ms), Millis(n.Router.JitterMs ?? 0), Pct(n.Router.LossPercent)));
                break;
            case Term.Vram when f.DedicatedGpu is { } g && g.Get(SensorRole.GpuVramUsed) is { } used && g.Get(SensorRole.GpuVramTotal) is { } total:
                ev.Add(L("Ask.Ev.VramNow", Mb(used), Mb(total)));
                break;
            case Term.PageFile when f.Component(ComponentKind.Memory)?.Get(SensorRole.VirtualMemoryLoad) is { } vm:
                ev.Add(L("Ask.Ev.PageFileNow", Pct(vm)));
                break;
            case Term.Bottleneck when f.Bottleneck is { Kind: not BottleneckKind.None } b:
                ev.Add(L($"Ask.Ev.Bottleneck.{b.Kind}", Pct(b.GpuLoad), Pct(b.CpuTotal)));
                break;
        }
        return new(Intent.Explain, true, L($"Ask.Term.{term}"), ev, ev.Count > 0 ? L(term == Term.Throttling ? "Ask.Range.Week" : "Ask.Range.Now") : null,
            null, null, []);
    }
}

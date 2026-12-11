using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Tips;
using static PcHeatMonitor.Core.Assistant.OfflineAssistant;
using static PcHeatMonitor.Core.Tips.EvidenceArg;

namespace PcHeatMonitor.Core.Assistant;

/// <summary>
/// Offline upgrade advice (task 12): from what this PC measured in the last 7 days and what it has, in plain words.
/// No product names or prices (they change; Smarter answers or a store can say what's current). Each rule needs a
/// measured reason; with no reason the answer is "no upgrade needed". Thresholds are the dashboard's own: RAM is busy
/// at 85 % (the Memory card's "Warm"), "busy" for CPU/GPU is above 90 % load (as in the bottleneck tips).
/// </summary>
public static class UpgradeAdvisor
{
    /// <summary>A part is "often busy" when at least this share of the week's 10-minute points were above 90 % load.</summary>
    public const double OftenBusyShare = 0.25;
    /// <summary>RAM: more is worth it when it sat above 85 % at least this share of the time (or averaged above 85 %).</summary>
    public const double RamBusyShare = 0.20;
    /// <summary>Less RAM than this (GB) is small for today's apps whatever the use.</summary>
    public const double SmallRamGb = 12;
    /// <summary>Video memory this full (used / total, now) means a card with more of it is what helps.</summary>
    public const double VramFull = 0.90;
    /// <summary>Seconds of slowing down in a week before cooling comes first.</summary>
    public const int CoolingFirstSeconds = 60;

    public static AssistantReply Advise(PcFacts f)
    {
        // (label key of the upgrade, advice line), most useful first.
        var picks = new List<(string Label, ReplyLine Line)>();
        var info = new List<ReplyLine>();
        var notes = new List<ReplyLine>();

        var cpu = f.Component(ComponentKind.Cpu);
        var cpuStatus = f.Status(ComponentKind.Cpu);
        var weekSpells = Spells(f, null, Week);

        // 1. Cooling before speed: a part that slows itself down won't get faster by replacing something else.
        foreach (var kind in new[] { ComponentKind.Cpu, ComponentKind.Gpu })
        {
            var secs = weekSpells.Where(e => e.Kind == kind).Sum(e => e.ThrottledSeconds);
            if (secs >= CoolingFirstSeconds)
                picks.Add(("Ask.Up.Label.Cooling", L("Ask.Up.CoolingFirst", Part(kind), Sec(secs))));
        }

        // 2. Graphics.
        var gpu = f.DedicatedGpu;
        if (gpu is null)
        {
            picks.Add(("Ask.Up.Label.Gpu", cpu is not null
                ? L("Ask.Up.DedicatedGpu", T(cpu.Name))
                : L("Ask.Up.DedicatedGpuPlain")));
            if (f.IntegratedGpu?.Get(SensorRole.GpuVramTotal) is { } shared)
                info.Add(L("Ask.Ev.Integrated", Mb(shared)));
            notes.Add(L(f.Form switch
            {
                FormFactor.Desktop => "Ask.Up.GpuFitNote.Desktop",
                FormFactor.Laptop => "Ask.Up.GpuFitNote.Laptop",
                _ => "Ask.Up.GpuFitNote",
            }));
        }
        else
        {
            var gpuHistory = f.History(gpu.Id);
            if (gpu.Get(SensorRole.GpuVramUsed) is { } used && gpu.Get(SensorRole.GpuVramTotal) is { } total && total > 0 && used / total >= VramFull)
                picks.Add(("Ask.Up.Label.Vram", L("Ask.Up.Vram", Mb(used), Mb(total))));
            if (Share(gpuHistory, 90) is { } gShare && gShare >= OftenBusyShare)
                picks.Add(("Ask.Up.Label.GpuFaster", L("Ask.Up.GpuBusy", Pct(100 * gShare))));
            else if (f.Bottleneck is { Kind: BottleneckKind.GpuLimited } b)
                info.Add(L("Ask.Ev.Bottleneck.GpuLimited", Pct(b.GpuLoad), Pct(b.CpuTotal)));
        }

        // 3. Processor.
        if (cpuStatus is not null)
        {
            var cShare = Share(f.History(cpuStatus.ComponentId), 90);
            if (cShare is { } cs && cs >= OftenBusyShare)
                picks.Add(("Ask.Up.Label.Cpu", L("Ask.Up.CpuBusy", Pct(100 * cs))));
            else if (f.Bottleneck is { Kind: BottleneckKind.CpuLimited } b)
                picks.Add(("Ask.Up.Label.Cpu", L("Ask.Up.CpuLimitedNow", Pct(b.GpuLoad), Pct(b.BusiestCore))));
            else if (AvgLoad(f.History(cpuStatus.ComponentId)) is { } avg)
                info.Add(L("Ask.Up.CpuEnough", Pct(avg)));
        }

        // 4. Memory.
        var ram = Ram(f);
        var memStatus = f.Status(ComponentKind.Memory);
        var memHistory = memStatus is null ? [] : f.History(memStatus.ComponentId);
        var memAvg = AvgLoad(memHistory);
        var memShare = Share(memHistory, 85);
        if (memAvg is { } ma && (ma >= 85 || memShare >= RamBusyShare))
            picks.Add(("Ask.Up.Label.Ram", L("Ask.Up.MoreRam", Pct(100 * (memShare ?? 0)), Pct(ma), Gb(ram?.Total ?? 0))));
        else if (ram is { } r && r.Total < SmallRamGb)
            picks.Add(("Ask.Up.Label.Ram", L("Ask.Up.RamSmall", Gb(r.Total))));
        else if (memAvg is { } enough)
            info.Add(L("Ask.Up.RamEnough", Pct(enough), Gb(ram?.Total ?? 0)));
        else if (RamLoad(f) is { } now)
            info.Add(L("Ask.Ev.Memory", Pct(now)));

        // How much history this is based on.
        var hours = f.WeekHistory.Values.Select(h => h.Count).DefaultIfEmpty(0).Max() / 6.0;
        if (hours <= 0) notes.Add(L("Ask.Up.NoHistory"));
        else if (hours < 24) notes.Add(L("Ask.Up.LittleHistory", Min(hours * 60)));
        notes.Add(L("Ask.Up.Prices"));

        if (picks.Count == 0)
            return new(Intent.Upgrade, true, L("Ask.Up.None"), info, L("Ask.Range.Week"),
                L("Ask.Do.Nothing"), TipSafety.SafeForAnyone, notes);

        notes.Insert(0, L(f.Form == FormFactor.Laptop ? "Ask.Up.Platform.Laptop" : "Ask.Up.Platform"));
        var ev = picks.Select(p => p.Line).Concat(info).ToList();
        return new(Intent.Upgrade, true, L("Ask.Up.Top", K(picks[0].Label)), ev, L("Ask.Range.Week"),
            L("Ask.Do.Upgrade"), TipSafety.Careful, notes);
    }
}

/// <summary>The 3–4 question chips shown when the panel opens, picked from what's happening now.</summary>
public static class SuggestedQuestions
{
    public static IReadOnlyList<SuggestedQuestion> For(PcFacts f, int count = 4)
    {
        var list = new List<SuggestedQuestion>();
        void Add(string key, ParsedQuestion q, params EvidenceArg[] args)
        {
            if (list.Count < count && list.All(x => x.Question.Intent != q.Intent || x.Question.Part != q.Part))
                list.Add(new(ReplyLine.L(key, args), q));
        }

        var hot = TempParts(f).FirstOrDefault(s => s.Status >= Status.HeatStatus.Hot);
        if (hot is not null) Add("Ask.Chip.WhyHotPart", new(Intent.WhyHot, hot.Kind), K($"Part.Lower.{hot.Kind}"));
        if (f.Programs.FirstOrDefault() is { } top && Programs.ProgramActivity.Level(top, f.TipSettings) == Programs.ProgramLevel.Heavy)
            Add("Ask.Chip.WhatsUsing", new(Intent.WhatsUsing));
        if (f.Network is { } n && n.Verdict is Network.NetworkVerdict.Fair or Network.NetworkVerdict.Poor or Network.NetworkVerdict.Offline)
            Add(n.Kind == Network.LinkKind.Wifi ? "Ask.Chip.WifiSlow" : "Ask.Chip.InternetOk",
                new(n.Kind == Network.LinkKind.Wifi ? Intent.WifiSlow : Intent.InternetOk));
        // Task 13: a blue screen or unexpected restart this week.
        if (f.Crashes is { Readable: true } c && c.Events.Any(e => e.At >= f.Now - Week && e.At <= f.Now))
            Add("Ask.Chip.Crashes", new(Intent.Crashes));
        if (Spells(f, null, TimeSpan.FromDays(1)).FirstOrDefault(e => !e.Open) is { } spell)
            Add("Ask.Chip.WhatHappenedAt", new(Intent.WhatHappened, At: spell.Start), At(spell.Start));

        Add("Ask.Chip.Overall", new(Intent.Overall));
        Add("Ask.Chip.Upgrade", new(Intent.Upgrade));
        Add("Ask.Chip.WhatsUsing", new(Intent.WhatsUsing));
        if (f.Network is not null) Add("Ask.Chip.InternetOk", new(Intent.InternetOk));
        Add("Ask.Chip.Throttling", new(Intent.Explain, Term: Term.Throttling));
        return list;
    }
}

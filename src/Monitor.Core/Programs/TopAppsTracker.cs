using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.Core.Programs;

/// <summary>
/// "What's using your PC" over time (task 09): a calm top 5, a few minutes of history per program (sparklines),
/// and one plain tip per program that stays Heavy for a while. Fed with the service's smoothed per-program use
/// (about every 2 s). Read-only: it only ever suggests; nothing here can end or change a process.
/// </summary>
public sealed class TopAppsTracker(TipSettings settings)
{
    /// <summary>How much history a sparkline shows.</summary>
    public static readonly TimeSpan HistorySpan = TimeSpan.FromMinutes(5);
    /// <summary>The UI refreshes at most this often, so bars move calmly.</summary>
    public static readonly TimeSpan Refresh = TimeSpan.FromSeconds(2.5);
    /// <summary>A program that drops below the level this long ends its streak (one quiet sample doesn't).</summary>
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, Queue<(DateTimeOffset Time, double Value)>> _history = new();
    private readonly Dictionary<string, Streak> _streaks = new();
    private readonly Dictionary<string, Finding> _tips = new();
    private readonly Dictionary<string, DateTimeOffset> _cooldownUntil = new();
    private IReadOnlyList<string> _order = [];
    private DateTimeOffset _last = DateTimeOffset.MinValue;

    public TipSettings Settings { get; set; } = settings;

    /// <summary>The top programs, busiest first (order kept stable, see <see cref="ProgramActivity.StableTop"/>).</summary>
    public IReadOnlyList<ProgramUsage> Top { get; private set; } = [];

    /// <summary>Live tip per program name (at most one each).</summary>
    public IReadOnlyDictionary<string, Finding> Tips => _tips;

    /// <summary>True when the service sends per-program data at all (an older service may not).</summary>
    public bool Available { get; private set; }

    /// <summary>Recent values (the bar's value, %) for a program's sparkline, oldest first.</summary>
    public IReadOnlyList<double> History(string program) =>
        _history.TryGetValue(program, out var q) ? q.Select(x => x.Value).ToList() : [];

    public ProgramLevel LevelOf(ProgramUsage p) => ProgramActivity.Level(p, Settings);

    /// <summary>Takes the latest smoothed list. Returns true when the visible state changed (call at any rate).</summary>
    public bool Update(DateTimeOffset now, IReadOnlyList<ProgramUsage>? programs)
    {
        if (now - _last < Refresh) return false;
        _last = now;
        Available = programs is not null;
        var list = ProgramActivity.FoldWindows((programs ?? []).Where(p => !ProgramActivity.IsExcluded(p.Program))
            .GroupBy(p => p.Program).Select(g => g.First()).ToList(), Settings);

        // History for every listed program; drop programs not seen for the whole span.
        foreach (var p in list)
        {
            if (!_history.TryGetValue(p.Program, out var q)) _history[p.Program] = q = new();
            q.Enqueue((now, ProgramActivity.Weight(p)));
        }
        foreach (var (name, q) in _history.ToList())
        {
            while (q.Count > 0 && now - q.Peek().Time > HistorySpan) q.Dequeue();
            if (q.Count == 0) _history.Remove(name);
        }

        var values = list.ToDictionary(p => p.Program, ProgramActivity.Weight);
        // Programs using (almost) nothing are left out unless that leaves the list short; then memory decides.
        var active = values.Where(kv => kv.Value >= 0.5).ToDictionary(kv => kv.Key, kv => kv.Value);
        _order = ProgramActivity.StableTop(_order, active);
        var byName = list.ToDictionary(p => p.Program);
        var top = _order.Select(n => byName[n]).ToList();
        if (top.Count < 5)
            top.AddRange(list.Where(p => !active.ContainsKey(p.Program) && (p.MemoryMb ?? 0) >= 200)
                .OrderByDescending(p => p.MemoryMb).Take(5 - top.Count));
        Top = top;

        UpdateTips(now, list);
        UpdateBusy(now, list);
        Notable = top.Where(p => _tips.ContainsKey(p.Program)
                || (_busy.TryGetValue(p.Program, out var b) && now - b.Since >= TimeSpan.FromSeconds(Settings.ProgramHeavySeconds)))
            .Take(5).ToList();
        return true;
    }

    /// <summary>
    /// Programs that have been Medium or Heavy for the tip wait (<see cref="TipSettings.ProgramHeavySeconds"/>) or have a
    /// tip, in list order. Empty = quiet: the dashboard shows one line instead of the list (task 10).
    /// </summary>
    public IReadOnlyList<ProgramUsage> Notable { get; private set; } = [];

    /// <summary>True when nothing has been busy for long: "What's using your PC" stays one quiet line.</summary>
    public bool Quiet => Notable.Count == 0;

    private readonly Dictionary<string, (DateTimeOffset Since, DateTimeOffset LastHigh)> _busy = new();

    private void UpdateBusy(DateTimeOffset now, IReadOnlyList<ProgramUsage> list)
    {
        foreach (var p in list.Where(p => LevelOf(p) >= ProgramLevel.Medium))
            _busy[p.Program] = _busy.TryGetValue(p.Program, out var b) ? (b.Since, now) : (now, now);
        foreach (var (name, b) in _busy.ToList())
            if (b.LastHigh != now && now - b.LastHigh >= Grace) _busy.Remove(name);
    }

    private sealed class Streak
    {
        public DateTimeOffset Since, LastHigh;
        public double CpuSum, GpuSum;
        public int Samples;
        public bool HasGpu;
    }

    private void UpdateTips(DateTimeOffset now, IReadOnlyList<ProgramUsage> list)
    {
        var heavyFor = TimeSpan.FromSeconds(Settings.ProgramHeavySeconds);
        var cooldown = TimeSpan.FromMinutes(Settings.ProgramTipCooldownMinutes);
        var seen = new HashSet<string>();
        foreach (var p in list)
        {
            var kind = ProgramActivity.KindOf(p);
            var level = LevelOf(p);
            // Unknown programs: worth a look even at Medium, but only after a much longer time (a background program
            // that keeps working). Everything else: Heavy for the set time.
            var high = kind == ProgramKind.Unknown ? level >= ProgramLevel.Medium : level == ProgramLevel.Heavy;
            if (!high) continue;
            seen.Add(p.Program);
            if (!_streaks.TryGetValue(p.Program, out var s)) _streaks[p.Program] = s = new Streak { Since = now };
            s.LastHigh = now;
            s.CpuSum += p.CpuPercent;
            s.GpuSum += p.GpuPercent ?? 0;
            s.HasGpu |= p.GpuPercent is not null;
            s.Samples++;

            var needed = kind == ProgramKind.Unknown ? heavyFor * 5 : heavyFor;
            var inCooldown = _cooldownUntil.TryGetValue(p.Program, out var until) && now < until;
            if (now - s.Since >= needed && (_tips.ContainsKey(p.Program) || !inCooldown))
                _tips[p.Program] = TipFor(p, kind, s, now);
        }

        // Streaks end after a grace period below the level; the tip goes away and starts its cooldown.
        foreach (var (name, s) in _streaks.ToList())
        {
            if (seen.Contains(name) || now - s.LastHigh < Grace) continue;
            _streaks.Remove(name);
            if (_tips.Remove(name)) _cooldownUntil[name] = now + cooldown;
        }
        foreach (var (name, until) in _cooldownUntil.ToList())
            if (now >= until) _cooldownUntil.Remove(name);
    }

    private Finding TipFor(ProgramUsage p, ProgramKind kind, Streak s, DateTimeOffset now)
    {
        var cpu = s.CpuSum / Math.Max(1, s.Samples);
        var gpu = s.GpuSum / Math.Max(1, s.Samples);
        var seconds = (now - s.Since).TotalSeconds;
        var evidence = new List<EvidenceItem>
        {
            new("ProgramCpu", [EvidenceArg.T(p.Program), EvidenceArg.Pct(cpu), EvidenceArg.Sec(seconds)]),
        };
        if (s.HasGpu && gpu >= Settings.ProgramHeavyGpuAtLeast / 3)
            evidence.Add(new("ProgramGpu", [EvidenceArg.T(p.Program), EvidenceArg.Pct(gpu), EvidenceArg.Sec(seconds)]));
        if (p.Processes.Count > 0)
            evidence.Add(new("ProgramProcesses", [EvidenceArg.T(string.Join(", ", p.Processes))]));
        var severity = kind is ProgramKind.Browser or ProgramKind.Game or ProgramKind.Unknown ? TipSeverity.Advice : TipSeverity.Info;
        return new Finding($"Program.{kind}", $"program:{p.Program}", gpu > cpu ? ComponentKind.Gpu : ComponentKind.Cpu,
            severity, TipSafety.SafeForAnyone, s.Since, now, evidence, [EvidenceArg.T(p.Program)], History(p.Program));
    }
}

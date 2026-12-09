using System.Windows.Media;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Tips;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;
using PcHeatMonitor.Ipc;

namespace PcHeatMonitor.App.ViewModels;

/// <summary>One tip in the dashboard: what, why, the evidence (with a mini graph), what to do and how safe that is.</summary>
public sealed record TipRowViewModel(
    string Key, string Title, string Why, string Evidence, string Do, string Safety, Brush SafetyBrush, Brush SeverityBrush,
    string When, IReadOnlyList<double>? Series, bool Useful, bool NotRight, bool IsCurrent,
    string ShortTitle = "", string ShortLine = "");

/// <summary>One row of "Most stressed": rank, part, score (and a bar relative to the top one), and the reasons.
/// Simple view shows <see cref="Level"/> in words; the score and the explanation are in the tooltip.</summary>
public sealed record StressRowViewModel(string Rank, string Name, string Score, double Bar, string Reasons, Brush Brush,
    string Level = "", string SimpleName = "", string Help = "");

public sealed partial class DashboardViewModel
{
    private readonly TipsCoordinator _tips;
    private IReadOnlyList<TipRowViewModel> _tipRows = [];
    private IReadOnlyList<StressRowViewModel> _stressRows = [];
    private HistoryRange _stressRange = HistoryRange.Day;
    private DateTimeOffset _lastStressFetch;
    private string _bottleneckTitle = "", _bottleneckBody = "", _bottleneckEvidence = "";
    private bool _showBottleneck;

    public IReadOnlyList<TipRowViewModel> TipRows { get => _tipRows; private set { if (Set(ref _tipRows, value)) Raise(nameof(NoTips)); Raise(nameof(SimpleTips)); Raise(nameof(ShowSimpleTips)); Raise(nameof(ShowDetailedTips)); } }
    /// <summary>Tips show only when there is one (task 10): nothing at all otherwise.</summary>
    public bool ShowSimpleTips => IsSimple && !NoTips;
    public bool ShowDetailedTips => IsDetailed && !NoTips;
    /// <summary>Simple view: at most two tips, one line each (task 09).</summary>
    public IReadOnlyList<TipRowViewModel> SimpleTips => [.. TipRows.Take(2)];
    public bool NoTips => TipRows.Count == 0;

    public bool ShowBottleneck { get => _showBottleneck; private set => Set(ref _showBottleneck, value); }
    public string BottleneckTitle { get => _bottleneckTitle; private set => Set(ref _bottleneckTitle, value); }
    public string BottleneckBody { get => _bottleneckBody; private set => Set(ref _bottleneckBody, value); }
    public string BottleneckEvidence { get => _bottleneckEvidence; private set => Set(ref _bottleneckEvidence, value); }

    public IReadOnlyList<StressRowViewModel> StressRows { get => _stressRows; private set { if (Set(ref _stressRows, value)) Raise(nameof(NoStress)); } }
    public bool NoStress => StressRows.Count == 0;

    public HistoryRange StressRange
    {
        get => _stressRange;
        set { if (Set(ref _stressRange, value)) _ = LoadStressAsync(); }
    }

    public void SetTipFeedback(TipRowViewModel row, TipFeedback f) => _tips.History.SetFeedback(row.Key, f);

    /// <summary>Current tips first (most severe first), then recent ones from the last day.</summary>
    public void RefreshTips()
    {
        var now = _connection.Latest?.Snapshot.Timestamp ?? DateTimeOffset.UtcNow;
        // Heat tips and internet tips (task 11) in one list, most severe first.
        IReadOnlyList<Finding> current = [.. _tips.Current.Concat(_network?.Tips ?? []).OrderByDescending(f => f.Severity)];
        if (_network?.Tips is { Count: > 0 } netTips) _tips.History.Observe(netTips, now);
        var rows = current.Select(f => Row(f, true, now)).ToList();
        rows.AddRange(_tips.History.Recent(current.Select(f => f.Key).ToHashSet(), now).Select(r => Row(r.Latest, false, now)));
        TipRows = rows;

        var v = _tips.Bottleneck;
        ShowBottleneck = v.Kind != BottleneckKind.None;
        if (ShowBottleneck)
        {
            BottleneckTitle = $"{Loc.T("Bottleneck.Title")}: {Loc.T($"Bottleneck.{v.Kind}")}";
            BottleneckBody = Loc.T($"Bottleneck.{v.Kind}.Body");
            var c = Loc.Instance.Culture;
            BottleneckEvidence = Loc.T("Bottleneck.Evidence", $"{v.GpuLoad.ToString("0", c)}{Format.Nb}%", v.BusiestCoreName ?? "?",
                $"{v.BusiestCore.ToString("0", c)}{Format.Nb}%", $"{v.CpuTotal.ToString("0", c)}{Format.Nb}%");
        }
    }

    private TipRowViewModel Row(Finding f, bool current, DateTimeOffset now)
    {
        var fb = _tips.History.FeedbackFor(f.Key);
        var severity = f.Severity switch
        {
            TipSeverity.Warning => HeatStatus.Critical,
            TipSeverity.Advice => HeatStatus.Hot,
            _ => HeatStatus.Fine,
        };
        var safety = f.Safety switch
        {
            TipSafety.SafeForAnyone => HeatStatus.Fine,
            TipSafety.Careful => HeatStatus.Warm,
            _ => HeatStatus.Hot,
        };
        // When: "now" for live tips; otherwise the time range it was seen in.
        var when = current && (now - f.To).TotalMinutes < 2 ? Loc.T("Tips.Now")
            : f.From == f.To ? Format.DayTime(f.To) : $"{Format.DayTime(f.From)} – {Format.Time(f.To)}";
        // Colour never alone: the severity is also said in words next to the time.
        when = $"{Loc.T($"Tips.Severity.{f.Severity}")}  ·  {when}";
        // Task 10 follow-up: titles say "your processor" like the cards, not the model. The model stays only when two
        // parts share a kind (two drives), where the friendly name alone wouldn't say which one.
        var title = TipText.DetailedTitle(f, Cards.Count(x => x.Kind == f.Kind) > 1);
        return new TipRowViewModel(f.Key, title, TipText.Why(f),
            string.Join("\n", f.Evidence.Select(e => "• " + TipText.Evidence(e))), TipText.Do(f), TipText.Safety(f.Safety),
            Format.StatusBrush(safety), Format.StatusBrush(severity), when, f.Series,
            fb == TipFeedback.Useful, fb == TipFeedback.NotRight, current, TipText.ShortTitle(f), TipText.ShortLine(f));
    }

    /// <summary>"Most stressed" over the chosen range, from the service's history and episodes.</summary>
    private async Task LoadStressAsync()
    {
        if (_connection.Latest is not { } p) return;
        _lastStressFetch = p.Snapshot.Timestamp;
        var range = StressRange;
        var (span, perPoint) = range switch
        {
            HistoryRange.Hour => (TimeSpan.FromHours(1), 1.0),
            HistoryRange.Day => (TimeSpan.FromDays(1), 60.0),
            _ => (TimeSpan.FromDays(7), 600.0),
        };
        try
        {
            var history = new Dictionary<string, IReadOnlyList<HistoryPoint>>();
            foreach (var s in p.Statuses.Where(s => s.Temperature is not null && s.Status != HeatStatus.Unknown))
            {
                var r = await _connection.GetHistoryAsync(s.ComponentId, range);
                if (r.Ok && r.History is { } h) history[s.ComponentId] = h;
            }
            var ev = await _connection.GetEventsAsync(range == HistoryRange.Week ? 7 : 1);
            var ranked = StressScore.Rank(p.Statuses, history, ev.Events ?? [], p.Snapshot.Timestamp - span, perPoint);
            if (range != StressRange) return;   // the user switched range meanwhile
            var top = Math.Max(1, ranked.FirstOrDefault()?.Score ?? 1);
            var c = Loc.Instance.Culture;
            StressRows = ranked.Select((e, i) =>
            {
                var st = p.Statuses.FirstOrDefault(s => s.ComponentId == e.ComponentId);
                var score = Loc.T("Stress.Score", e.Score.ToString("0.#", c));
                var reasons = string.Join("  ·  ", e.Reasons.Select(TipText.Evidence));
                return new StressRowViewModel((i + 1).ToString(c), e.Name, score, Math.Max(0.02, e.Score / top), reasons,
                    Format.StatusBrush(st?.Status ?? HeatStatus.Unknown), Friendly.StressLevel(e.Score),
                    st is null ? e.Name : Friendly.Title(st.Kind, st.ComponentId, st.Name),
                    $"{Loc.T("Stress.Help", Loc.T("Stress.Explain"))}\n{score} · {reasons}");
            }).ToList();
        }
        catch (ServiceUnavailableException) { }
    }
}

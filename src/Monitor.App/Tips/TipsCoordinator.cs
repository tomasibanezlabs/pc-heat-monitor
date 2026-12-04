using System.Runtime.InteropServices;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;
using PcHeatMonitor.Ipc;

namespace PcHeatMonitor.App.Tips;

/// <summary>
/// Feeds the tips engine: keeps the last 10 minutes of samples (one every 2 s, ~300), refreshes hot episodes
/// every minute and the 24-hour history of CPU/GPU/drives every 5 minutes (for heat creep), and evaluates
/// every 5 seconds. Tips run in the app because the thresholds are the user's settings.
/// </summary>
public sealed class TipsCoordinator
{
    private readonly MonitorConnection _connection;
    private readonly AppSettings _settings;
    private readonly TipsEngine _engine;
    private readonly List<RuleSample> _window = new();
    private IReadOnlyList<HeatEpisode> _episodes = [];
    private Dictionary<string, IReadOnlyList<HistoryPoint>> _day = new();
    private DateTimeOffset _lastEval, _lastEpisodes, _lastDay;
    private bool _busy;

    public TipsCoordinator(MonitorConnection connection, AppSettings settings, TipsHistory history)
    {
        _connection = connection;
        _settings = settings;
        History = history;
        _engine = new TipsEngine(settings.Tips);
        TopApps = new Core.Programs.TopAppsTracker(settings.Tips);
        connection.Updated += OnUpdated;
    }

    /// <summary>"What's using your PC" (task 09): lives with the app, so sparklines and the Heavy timers keep running
    /// while the dashboard is closed. Its tips are recorded in <see cref="History"/> for the feedback buttons.</summary>
    public Core.Programs.TopAppsTracker TopApps { get; }
    public event Action? TopAppsChanged;

    public TipsHistory History { get; }
    public IReadOnlyList<Finding> Current { get; private set; } = [];
    public BottleneckVerdict Bottleneck { get; private set; } = new(BottleneckKind.None, 0, 0, 0, null);
    public IReadOnlyList<HeatEpisode> Episodes => _episodes;
    public event Action? Changed;

    public void ApplySettings()
    {
        _engine.Settings = _settings.Tips;
        TopApps.Settings = _settings.Tips;
    }

    private async void OnUpdated()
    {
        if (_connection.State != ConnectionState.Connected || _connection.Latest is not { } p) return;
        var now = p.Snapshot.Timestamp;
        if (TopApps.Update(now, p.TopPrograms))
        {
            if (TopApps.Tips.Count > 0) History.Observe([.. TopApps.Tips.Values], now);
            TopAppsChanged?.Invoke();
        }
        if (_window.Count == 0 || (now - _window[^1].Time).TotalSeconds >= 2)
        {
            _window.Add(new RuleSample(now, p.Snapshot, p.Statuses, p.TopPrograms));
            while (_window.Count > 0 && (now - _window[0].Time).TotalMinutes > 10) _window.RemoveAt(0);
        }
        if (_busy || (now - _lastEval).TotalSeconds < 5) return;
        _busy = true;
        try
        {
            if ((now - _lastEpisodes).TotalSeconds >= 60) await RefreshEpisodesAsync(now);
            if ((now - _lastDay).TotalMinutes >= 5) await RefreshDayAsync(p.Statuses, now);
            var open = p.OpenEpisodes;
            var ctx = new RuleContext(now, _window.ToList(),
                [.. open, .. _episodes.Where(e => open.All(o => o.ComponentId != e.ComponentId || o.Start != e.Start))],
                _day, OnBattery());
            Current = _engine.Evaluate(ctx);
            Bottleneck = Core.Tips.Bottleneck.Classify(ctx, _settings.Tips, 30);
            History.Observe(Current, now);
            _lastEval = now;
            Changed?.Invoke();
        }
        catch (ServiceUnavailableException) { }
        finally { _busy = false; }
    }

    private async Task RefreshEpisodesAsync(DateTimeOffset now)
    {
        var r = await _connection.GetEventsAsync(1);
        if (r.Ok) _episodes = r.Events ?? [];
        _lastEpisodes = now;
    }

    private async Task RefreshDayAsync(IReadOnlyList<ComponentStatus> statuses, DateTimeOffset now)
    {
        var day = new Dictionary<string, IReadOnlyList<HistoryPoint>>();
        foreach (var s in statuses.Where(s => s.Temperature is not null && s.Kind is ComponentKind.Cpu or ComponentKind.Gpu or ComponentKind.Storage))
        {
            var r = await _connection.GetHistoryAsync(s.ComponentId, HistoryRange.Day);
            if (r.Ok && r.History is { } h) day[s.ComponentId] = h;
        }
        _day = day;
        _lastDay = now;
    }

    /// <summary>On battery (laptops): Windows' power status. Desktops report "no battery" → false.</summary>
    private static bool OnBattery() => GetSystemPowerStatus(out var s) && s.ACLineStatus == 0 && s.BatteryFlag != 128;

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
}

using System.IO;
using System.Windows.Threading;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core;
using PcHeatMonitor.Core.Alerts;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.App.Network;

/// <summary>
/// The internet monitor (task 11), in the tray app. Once a second: read the provider (off the UI thread), update the
/// tracker, collect alert items for <see cref="Alerts.AlertCoordinator"/>, compute tips, write minutes and drops to
/// <c>network.db</c>, and raise <see cref="Changed"/> on the UI thread. Runs while the dashboard is closed, like alerts.
/// </summary>
public sealed class NetworkCoordinator : IDisposable
{
    private readonly AppSettings _settings;
    private readonly INetworkProvider _provider;
    private readonly NetworkTracker _tracker;
    private readonly NetworkAlertRules _rules;
    private readonly NetworkHistory? _history;
    private readonly DispatcherTimer _timer;
    private readonly List<AlertItem> _pendingAlerts = new();
    private bool _busy;
    private DateTimeOffset _lastMaintain;
    private NetworkVerdict _loggedVerdict;

    public NetworkCoordinator(AppSettings settings, INetworkProvider? provider = null, string? historyPath = null)
    {
        _settings = settings;
        var s = settings.Network;
        _provider = provider ?? new WindowsNetworkProvider(s);
        _tracker = new NetworkTracker(s);
        _rules = new NetworkAlertRules(s);
        try
        {
            _history = new NetworkHistory(historyPath ?? Path.Combine(AppInfo.UserDataFolder, "network.db"));
            _tracker.Seed(_history.Drops(DateTimeOffset.UtcNow.AddDays(-1)));
            LastHour = _history.Minutes(DateTimeOffset.UtcNow.AddHours(-1));
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Network history unavailable: {ex.Message}");
        }
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public NetworkState State => _tracker.State;
    public IReadOnlyList<double> RecentDown => _tracker.RecentDown;
    public IReadOnlyList<double> RecentUp => _tracker.RecentUp;
    public IReadOnlyList<Finding> Tips { get; private set; } = [];
    /// <summary>The last hour of minutes from network.db (the Details pop-up's chart); refreshed once a minute.</summary>
    public IReadOnlyList<NetworkMinute> LastHour { get; private set; } = [];
    public bool Enabled => _settings.Network.Enabled;
    public event Action? Changed;

    /// <summary>Development renders: no alerts, nothing written to the history.</summary>
    public bool Suspended { get; set; }

    public void Start()
    {
        _timer.Start();
        _ = TickAsync();
    }

    public void ApplySettings()
    {
        var s = _settings.Network;
        _tracker.Settings = s;
        _rules.Settings = s;
        switch (_provider)
        {
            case WindowsNetworkProvider w: w.Settings = s; break;
            case SyntheticNetworkProvider y: y.Settings = s; break;
        }
        if (!s.Enabled) Tips = [];
        Changed?.Invoke();
    }

    /// <summary>Alert items found since the last call (the alert coordinator drains them every second).</summary>
    public IReadOnlyList<AlertItem> TakeAlerts()
    {
        if (_pendingAlerts.Count == 0) return [];
        var list = _pendingAlerts.ToList();
        _pendingAlerts.Clear();
        return list;
    }

    private async Task TickAsync()
    {
        if (_busy || !_settings.Network.Enabled) return;
        _busy = true;
        try
        {
            var now = DateTimeOffset.UtcNow;
            var reading = await Task.Run(() => _provider.Read(now));
            var u = _tracker.Update(reading);
            if (!Suspended)
            {
                _pendingAlerts.AddRange(_rules.Evaluate(u.State));
                Save(u, now);
            }
            Tips = NetworkTips.Evaluate(u.State, _settings.Network);
            if (u.State.Verdict != _loggedVerdict)
            {
                // Words only: never the network name.
                Log.Info($"Network: {u.State.Verdict} ({u.State.Problem})");
                _loggedVerdict = u.State.Verdict;
            }
            Changed?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Warn($"Network check failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally { _busy = false; }
    }

    private void Save(NetworkUpdate u, DateTimeOffset now)
    {
        if (_history is null) return;
        try
        {
            if (u.DropStarted is { } ds) _history.SaveDrop(ds);
            if (u.DropEnded is { } de)
            {
                _history.SaveDrop(de);
                Log.Info($"Network: back after {Math.Round(de.Length(now).TotalSeconds)} s");
            }
            if (u.MinuteDone is { } m)
            {
                _history.AddMinute(m);
                LastHour = _history.Minutes(now.AddHours(-1));
            }
            if (now - _lastMaintain > TimeSpan.FromHours(1))
            {
                _history.Maintain(now);
                _lastMaintain = now;
            }
        }
        catch (Microsoft.Data.Sqlite.SqliteException ex) { Log.Warn($"Network history write failed: {ex.Message}"); }
    }

    public void Dispose()
    {
        _timer.Stop();
        _provider.Dispose();
        _history?.Dispose();
    }
}

using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core.Alerts;

namespace PcHeatMonitor.App.Alerts;

/// <summary>
/// Glue: every poll of the service → <see cref="AlertEngine"/> (with fullscreen state and pause) →
/// alert history + toast. Settings changes apply on the next second.
/// </summary>
public sealed class AlertCoordinator
{
    private readonly MonitorConnection _connection;
    private readonly AppSettings _settings;
    private readonly AlertEngine _engine;
    private bool _everConnected;

    public AlertCoordinator(MonitorConnection connection, AppSettings settings, AlertHistory history, ToastNotifier toasts)
    {
        _connection = connection;
        _settings = settings;
        History = history;
        Toasts = toasts;
        _engine = new AlertEngine(settings.Alerts);
        _engine.Seed(history.Recent(50).Select(r => r.Alert).OrderBy(a => a.Time), DateTimeOffset.Now);
        connection.Updated += OnUpdated;
        toasts.SnoozeRequested += Snooze;
    }

    public AlertHistory History { get; }
    /// <summary>The internet monitor's alert items join the heat alerts here (task 11).</summary>
    public Network.NetworkCoordinator? Network { get; set; }
    public ToastNotifier Toasts { get; }

    /// <summary>Call after changing <see cref="AppSettings.Alerts"/>: applies from the next evaluation.</summary>
    public void ApplySettings() => _engine.Settings = _settings.Alerts;

    public void Snooze(Guid alertId)
    {
        _settings.AlertsPausedUntil = DateTimeOffset.Now.AddHours(1);
        _settings.Save();
        if (alertId != Guid.Empty) History.MarkSnoozed(alertId);
        Log.Info("Alerts snoozed for 1 hour");
    }

    /// <summary>Development renders (screenshots) set this: they must never alert or add to the history.</summary>
    public bool Suspended { get; set; }

    private void OnUpdated()
    {
        if (Suspended) return;
        var connected = _connection.State == ConnectionState.Connected;
        _everConnected |= connected;
        var payload = connected ? _connection.Latest : null;
        var ctx = new AlertContext(
            // "Service stopped" only after we've seen it running in this session (not on a PC without it).
            ServiceConnected: connected || !_everConnected,
            FullscreenAppRunning: FullscreenDetector.IsFullscreenAppRunning(),
            PausedUntil: _settings.AlertsPausedUntil);
        var now = payload?.Snapshot.Timestamp ?? DateTimeOffset.UtcNow;
        var network = Network?.TakeAlerts() ?? [];
        foreach (var alert in _engine.Evaluate(now, payload?.Statuses ?? [], payload?.Snapshot, ctx, network))
        {
            History.Add(alert);
            Toasts.Show(alert, _settings.Alerts.Sound);
        }
    }
}

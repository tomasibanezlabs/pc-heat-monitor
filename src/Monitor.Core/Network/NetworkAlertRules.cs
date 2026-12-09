using PcHeatMonitor.Core.Alerts;
using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Network;

/// <summary>
/// When the internet deserves a notification (task 11). Feed it the tracker's state once per second; the items it returns
/// go through <see cref="AlertEngine"/> with the heat alerts, so pause, "alerts off", merging, the hourly cap and game
/// mode apply the same way (in game mode only "connection lost" gets through; the rest are held for the summary).
/// <list type="bullet">
/// <item>Connection lost: offline for <see cref="NetworkSettings.LostSeconds"/> (never every blip): one alert. When it
/// comes back: one "back, it was down 2 min 10 s".</item>
/// <item>Repeated drops: <see cref="NetworkSettings.RepeatedDrops"/> in an hour → one summary; for the next hour short
/// drops (under 5 minutes) don't notify one by one.</item>
/// <item>Weak Wi-Fi and poor connection: sustained, re-armed only after it has been fine for a minute, with a cooldown.</item>
/// </list>
/// </summary>
public sealed class NetworkAlertRules(NetworkSettings? settings = null)
{
    public const string ComponentId = "network";
    private static readonly TimeSpan LongOutage = TimeSpan.FromMinutes(5);

    public NetworkSettings Settings { get; set; } = settings ?? NetworkSettings.Recommended;

    private bool _lostAlerted;
    private DateTimeOffset _lostStart;
    private DateTimeOffset? _lastRepeated;
    private int _lastDropsHour;
    private DateTimeOffset? _weakSince, _weakGoodSince, _lastWeak;
    private bool _weakArmed = true;
    private DateTimeOffset? _poorSince, _poorGoodSince, _lastPoor;
    private bool _poorArmed = true;

    public IReadOnlyList<AlertItem> Evaluate(NetworkState st)
    {
        var s = Settings;
        var now = st.Time;
        var items = new List<AlertItem>();
        if (!s.Enabled) return items;
        var summaryActive = _lastRepeated is { } lr && now - lr < TimeSpan.FromHours(1);

        // ---- lost / back ----
        if (!st.Online && st.OfflineSince is { } since)
        {
            var down = now - since;
            if (s.AlertConnectionLost && !_lostAlerted && down >= TimeSpan.FromSeconds(s.LostSeconds)
                // Flapping: from the third drop in an hour, the summary (sent when it ends) replaces lost/back, unless
                // this outage gets long.
                && ((!summaryActive && st.DropsLastHour < s.RepeatedDrops) || down >= LongOutage))
            {
                _lostAlerted = true;
                _lostStart = since;
                items.Add(Item(AlertType.ConnectionLost, down));
            }
        }
        else if (st.Online && _lostAlerted)
        {
            _lostAlerted = false;
            items.Add(Item(AlertType.ConnectionBack, now - _lostStart));
        }

        // ---- repeated drops: once a drop has ended (back online), one summary per hour ----
        if (st.Online && st.DropsLastHour >= s.RepeatedDrops && st.DropsLastHour > _lastDropsHour && s.AlertRepeatedDrops && !summaryActive)
        {
            _lastRepeated = now;
            items.RemoveAll(i => i.Type == AlertType.ConnectionBack);   // the summary says it
            items.Add(Item(AlertType.RepeatedDrops, TimeSpan.FromHours(1)) with { Count = st.DropsLastHour });
        }
        if (st.Online) _lastDropsHour = st.DropsLastHour;

        // ---- weak Wi-Fi ----
        var weak = st.Online && st.Kind == LinkKind.Wifi && st.SignalPercent is { } sig && sig < s.WeakSignalPercent;
        if (weak)
        {
            _weakSince ??= now;
            _weakGoodSince = null;
            if (s.AlertWeakWifi && _weakArmed && now - _weakSince.Value >= TimeSpan.FromSeconds(s.WeakSignalSeconds) && Cooled(_lastWeak, now))
            {
                _weakArmed = false;
                _lastWeak = now;
                items.Add(Item(AlertType.WeakWifi, now - _weakSince.Value) with { Value = st.SignalPercent });
            }
        }
        else
        {
            _weakSince = null;
            // Re-arm once it has been clearly better (10 points above the threshold) for a minute.
            if (st.SignalPercent is not { } g || g >= s.WeakSignalPercent + 10)
            {
                _weakGoodSince ??= now;
                if (now - _weakGoodSince.Value >= TimeSpan.FromMinutes(1)) _weakArmed = true;
            }
        }

        // ---- poor connection (lost pings or slow answers) ----
        var poor = st.Online && st.Verdict == NetworkVerdict.Poor
            && st.Problem is NetworkProblem.RouterLoss or NetworkProblem.RouterSlow or NetworkProblem.InternetLoss or NetworkProblem.InternetSlow;
        if (poor)
        {
            _poorSince ??= now;
            _poorGoodSince = null;
            if (s.AlertPoorConnection && _poorArmed && now - _poorSince.Value >= TimeSpan.FromSeconds(s.QualitySustainSeconds) && Cooled(_lastPoor, now))
            {
                _poorArmed = false;
                _lastPoor = now;
                var stats = st.Problem is NetworkProblem.InternetLoss or NetworkProblem.InternetSlow ? st.Internet : st.Router;
                items.Add(Item(AlertType.PoorConnection, now - _poorSince.Value) with { Value = Math.Round(stats.LossPercent), Value2 = stats.LatencyMs });
            }
        }
        else
        {
            _poorSince = null;
            _poorGoodSince ??= now;
            if (now - _poorGoodSince.Value >= TimeSpan.FromMinutes(1)) _poorArmed = true;
        }
        return items;
    }

    private bool Cooled(DateTimeOffset? last, DateTimeOffset now) => last is not { } l || now - l >= TimeSpan.FromMinutes(Settings.AlertCooldownMinutes);

    private static AlertItem Item(AlertType type, TimeSpan duration) => new(type, ComponentId, "", ComponentKind.Other, Duration: duration);
}

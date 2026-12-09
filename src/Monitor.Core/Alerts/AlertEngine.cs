using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Core.Alerts;

/// <summary>
/// Decides when to notify. Pure logic (no UI, no clock of its own): feed it one evaluation per second with
/// the service's statuses. Anti-spam, in order:
/// 1. each alert needs its condition to be sustained (Hot 60 s, Throttling 30 s);
/// 2. after alerting, a component must cool past the threshold + <see cref="AlertSettings.RearmDegrees"/>
///    (or stop throttling for a minute) before that alert can fire again: a GPU at its limit for 3 hours
///    gives one alert, not twelve;
/// 3. per-component cooldown and an hourly cap;
/// 4. items triggering within a few seconds are merged into one notification;
/// 5. while a fullscreen app runs (default), only Critical and Throttling get through; the rest are held
///    and summarised once the fullscreen app closes.
/// Critical bypasses cooldown, cap, pause and game mode (but not "alerts off").
/// Sustained-load aware: high load alone never alerts, and a CPU sitting at its design limit
/// (<see cref="StatusReason.AtDesignLimit"/>) only alerts if it throttles or goes critical.
/// </summary>
public sealed class AlertEngine(AlertSettings? settings = null)
{
    public AlertSettings Settings { get; set; } = settings ?? AlertSettings.Recommended;

    private readonly Dictionary<string, Track> _tracks = new();
    private readonly Queue<DateTimeOffset> _delivered = new();       // non-critical deliveries, for the hourly cap
    private readonly List<AlertItem> _pending = new();
    private DateTimeOffset? _pendingSince;
    private readonly Dictionary<string, AlertItem> _held = new();
    private bool _wasFullscreen;
    private DateTimeOffset? _serviceLostSince;
    private bool _serviceLostAlerted;

    public IReadOnlyCollection<AlertItem> HeldItems => _held.Values;

    /// <summary>
    /// Restores what was already said before a restart (from the alert history), so an app restart during an
    /// ongoing hot spell doesn't alert again: those parts start in cooldown and "already alerted" (re-armed
    /// only after cooling, like normal).
    /// </summary>
    public void Seed(IEnumerable<Alert> recent, DateTimeOffset now)
    {
        foreach (var a in recent.Where(a => now - a.Time < TimeSpan.FromMinutes(Settings.CooldownMinutes)))
        {
            if (a.Severity != AlertSeverity.Critical && !a.HeldSummary) _delivered.Enqueue(a.Time);
            foreach (var i in a.Items.Where(i => i.ComponentId.Length > 0))
            {
                if (!_tracks.TryGetValue(i.ComponentId, out var t)) _tracks[i.ComponentId] = t = new Track();
                if (t.LastAlert is null || a.Time > t.LastAlert) t.LastAlert = a.Time;
                t.LastRank = Math.Max(t.LastRank, Rank(i.Type));
                switch (i.Type)
                {
                    case AlertType.Hot: t.HotArmed = false; break;
                    case AlertType.Throttling: t.ThrottleArmed = false; t.HotArmed = false; break;
                    case AlertType.Critical: t.CriticalArmed = false; t.HotArmed = false; break;
                    case AlertType.FastHeatUp: t.FastArmed = false; break;
                }
            }
        }
    }

    /// <summary>Returns the notifications to show now (usually none).</summary>
    /// <param name="network">Internet items from <see cref="Network.NetworkAlertRules"/> (task 11): they go through the same
    /// pause, merge, cap and game-mode gates. "Connection lost/back" are exempt from the hourly cap (rare, paired, and
    /// already filtered: a lost alert needs 20 s offline, and repeated drops become one summary).</param>
    public IReadOnlyList<Alert> Evaluate(DateTimeOffset now, IReadOnlyList<ComponentStatus> statuses, Snapshot? snapshot, AlertContext ctx,
        IReadOnlyList<AlertItem>? network = null)
    {
        var output = new List<Alert>();
        var s = Settings;
        // The heat switch ("Notify me when something is heating up") turns off heat alerts only; the internet alerts
        // have their own switches in Settings → Internet (task 11) and still pass through here.
        if (!s.Enabled)
        {
            _pending.RemoveAll(i => !i.IsNetwork);
            if (_pending.Count == 0) _pendingSince = null;
            _held.Clear();
            foreach (var t in _tracks.Values) t.Reset();
            _serviceLostSince = null;
            _serviceLostAlerted = false;
            if (network is not { Count: > 0 } && _pendingSince is null) return output;
            statuses = [];
        }

        var triggered = new List<AlertItem>();

        // ---- service reachability ----
        if (!ctx.ServiceConnected && s.Enabled)
        {
            _serviceLostSince ??= now;
            if (!_serviceLostAlerted && (now - _serviceLostSince.Value).TotalSeconds >= s.ServiceLostSeconds)
            {
                _serviceLostAlerted = true;
                triggered.Add(new AlertItem(AlertType.ServiceLost, "", "", ComponentKind.Other, Duration: now - _serviceLostSince.Value));
            }
        }
        else
        {
            _serviceLostSince = null;
            _serviceLostAlerted = false;
        }

        // ---- per component ----
        foreach (var st in statuses)
        {
            if (!s.KindEnabled(st.Kind)) continue;
            if (!_tracks.TryGetValue(st.ComponentId, out var tr)) _tracks[st.ComponentId] = tr = new Track();
            var comp = snapshot?.Components.FirstOrDefault(c => c.Id == st.ComponentId);
            triggered.AddRange(EvaluateComponent(now, st, comp, tr, s));
        }

        if (network is not null) triggered.AddRange(network);

        // ---- gating ----
        var fullscreenHold = ctx.FullscreenAppRunning && s.OnlyCriticalWhenFullscreen;
        var paused = ctx.PausedUntil is { } until && until > now;
        while (_delivered.Count > 0 && (now - _delivered.Peek()).TotalHours >= 1) _delivered.Dequeue();

        foreach (var item in triggered)
        {
            if (item.Type == AlertType.Critical)
            {
                output.Add(new Alert(Guid.NewGuid(), now, [item]));     // immediate, unmerged, ungated
                continue;
            }
            if (paused) continue;
            var track = item.ComponentId.Length > 0 ? _tracks.GetValueOrDefault(item.ComponentId) : null;
            // Cooldown, except for an escalation (Hot → Throttling is news: the job is now slower).
            if (track?.LastAlert is { } last && (now - last).TotalMinutes < s.CooldownMinutes && Rank(item.Type) <= track.LastRank) continue;
            // Game mode: throttling (lost work) and a lost connection (with its "back" follow-up) still notify; the rest
            // waits for the summary.
            if (fullscreenHold && item.Type is not (AlertType.Throttling or AlertType.ConnectionLost or AlertType.ConnectionBack))
            {
                Hold(item);
                continue;
            }
            _pending.Add(item);
            _pendingSince ??= now;
        }

        // ---- merge window, then the hourly cap ----
        if (_pendingSince is { } since && (now - since).TotalSeconds >= s.MergeSeconds)
        {
            var capped = _delivered.Count >= s.MaxPerHour;
            var items = _pending.GroupBy(i => (i.ComponentId, i.Type)).Select(g => g.Last())
                .Where(i => !capped || CapExempt(i.Type)).ToList();
            // Lost and back within one merge window: "back, it was down 25 s" says both.
            if (items.Any(i => i.Type == AlertType.ConnectionBack)) items.RemoveAll(i => i.Type == AlertType.ConnectionLost);
            if (items.Count > 0)
            {
                output.Add(new Alert(Guid.NewGuid(), now, items));
                if (items.Any(i => !CapExempt(i.Type))) _delivered.Enqueue(now);
                foreach (var i in items)
                    if (_tracks.GetValueOrDefault(i.ComponentId) is { } t) { t.LastAlert = now; t.LastRank = Math.Max(t.LastRank, Rank(i.Type)); }
            }
            _pending.Clear();
            _pendingSince = null;
        }

        // ---- held summary when the fullscreen app closes ----
        if (_wasFullscreen && !ctx.FullscreenAppRunning && _held.Count > 0 && !paused)
        {
            output.Add(new Alert(Guid.NewGuid(), now, _held.Values.ToList(), HeldSummary: true));
            _delivered.Enqueue(now);
            _held.Clear();
        }
        if (!ctx.FullscreenAppRunning && !_wasFullscreen) _held.Clear();
        _wasFullscreen = ctx.FullscreenAppRunning;

        // Critical alerts don't count against the cap, but every delivery sets the component's cooldown.
        foreach (var a in output.Where(a => a.Severity == AlertSeverity.Critical))
            foreach (var i in a.Items)
                if (_tracks.GetValueOrDefault(i.ComponentId) is { } t) { t.LastAlert = now; t.LastRank = Rank(AlertType.Critical); }
        // Once the cooldown has passed, rank resets: a new episode starts from scratch.
        foreach (var t in _tracks.Values)
            if (t.LastAlert is { } la && (now - la).TotalMinutes >= s.CooldownMinutes) t.LastRank = 0;

        return output;
    }

    private static bool CapExempt(AlertType t) => t is AlertType.ConnectionLost or AlertType.ConnectionBack;

    private static int Rank(AlertType t) => t switch
    {
        AlertType.Critical => 3,
        AlertType.Throttling => 2,
        AlertType.Hot or AlertType.FastHeatUp => 1,
        _ => 0,
    };

    private void Hold(AlertItem item)
    {
        var key = $"{item.ComponentId}|{item.Type}";
        // Keep the worst evidence per component and type.
        if (!_held.TryGetValue(key, out var prev) || (item.Temperature ?? 0) >= (prev.Temperature ?? 0)) _held[key] = item;
    }

    private static IEnumerable<AlertItem> EvaluateComponent(DateTimeOffset now, ComponentStatus st, ComponentSnapshot? comp, Track tr, AlertSettings s)
    {
        // Sensor lost: had a temperature, now hasn't, for a while.
        if (st.Temperature is null)
        {
            if (tr.HadTemperature)
            {
                tr.MissingSince ??= now;
                if (!tr.SensorLostAlerted && (now - tr.MissingSince.Value).TotalSeconds >= s.SensorLostSeconds)
                {
                    tr.SensorLostAlerted = true;
                    yield return new AlertItem(AlertType.SensorLost, st.ComponentId, st.Name, st.Kind, Duration: now - tr.MissingSince.Value);
                }
            }
            tr.ResetConditions();
            yield break;
        }
        tr.HadTemperature = true;
        tr.MissingSince = null;
        tr.SensorLostAlerted = false;

        var temp = st.Temperature.Value;
        var limit = st.Limit?.Warning;
        var headroom = st.Headroom;
        tr.Add(now, temp, st.Clock, Math.Max(s.FastRiseSeconds, 300));
        var gap = HotspotGap(comp);

        // Critical: immediate; re-armed once it has been below Critical for a minute.
        if (st.Status == HeatStatus.Critical)
        {
            tr.NotCriticalSince = null;
            if (tr.CriticalArmed)
            {
                tr.CriticalArmed = false;
                tr.HotArmed = false;   // don't follow a Critical with a Hot alert about the same episode
                yield return new AlertItem(AlertType.Critical, st.ComponentId, st.Name, st.Kind, temp, limit, HotspotGap: gap);
                yield break;
            }
        }
        else
        {
            tr.NotCriticalSince ??= now;
            if ((now - tr.NotCriticalSince.Value).TotalSeconds >= 60) tr.CriticalArmed = true;
        }

        // Throttling: sustained; re-armed after a minute without throttling.
        if (st.Status == HeatStatus.Throttling)
        {
            tr.NotThrottlingSince = null;
            tr.ThrottlingSince ??= now;
            if (tr.ThrottleArmed && (now - tr.ThrottlingSince.Value).TotalSeconds >= s.ThrottleSustainSeconds)
            {
                tr.ThrottleArmed = false;
                tr.HotArmed = false;
                var drop = tr.PeakClock is { } peak && st.Clock is { } clk && peak > 0 ? Math.Round((1 - clk / peak) * 100) : (double?)null;
                yield return new AlertItem(AlertType.Throttling, st.ComponentId, st.Name, st.Kind, temp, limit,
                    now - tr.ThrottlingSince.Value, gap, drop);
                yield break;
            }
        }
        else
        {
            tr.ThrottlingSince = null;
            tr.NotThrottlingSince ??= now;
            if ((now - tr.NotThrottlingSince.Value).TotalSeconds >= 60) tr.ThrottleArmed = true;
        }

        // Hot: within the threshold for the sustain time, not "at design limit" (normal for that CPU).
        if (headroom is { } h)
        {
            var hotNow = h <= s.HotHeadroom && st.Reason != StatusReason.AtDesignLimit;
            if (hotNow) tr.HotSince ??= now;
            else if (h >= s.HotHeadroom + s.HotExitBand) tr.HotSince = null;
            if (h >= s.HotHeadroom + s.RearmDegrees) tr.HotArmed = true;

            if (tr.HotSince is not null && tr.HotArmed && tr.HotSince is { } since && (now - since).TotalSeconds >= s.HotSustainSeconds)
            {
                tr.HotArmed = false;
                yield return new AlertItem(AlertType.Hot, st.ComponentId, st.Name, st.Kind, temp, limit, now - since, gap);
                yield break;
            }

            // Fast heat-up: big rise in a short time, ending near the limit. Re-armed by cooling, like Hot.
            var rise = tr.RiseOver(now, s.FastRiseSeconds);
            if (tr.FastArmed && rise >= s.FastRiseDegrees && h <= s.FastRiseNearLimit)
            {
                tr.FastArmed = false;
                yield return new AlertItem(AlertType.FastHeatUp, st.ComponentId, st.Name, st.Kind, temp, limit,
                    TimeSpan.FromSeconds(s.FastRiseSeconds), gap, Rise: Math.Round(rise, 1));
            }
            if (h >= s.FastRiseNearLimit + s.RearmDegrees) tr.FastArmed = true;
        }
    }

    /// <summary>GPU hotspot/junction minus core, when both exist.</summary>
    private static double? HotspotGap(ComponentSnapshot? c)
    {
        if (c is null || c.Kind != ComponentKind.Gpu) return null;
        return c.Get(SensorRole.GpuHotspotTemp) is { } hs && c.Get(SensorRole.GpuCoreTemp) is { } core ? Math.Round(hs - core, 1) : null;
    }

    private sealed class Track
    {
        private readonly Queue<(DateTimeOffset T, double Temp, double? Clock)> _recent = new();

        public DateTimeOffset? HotSince, ThrottlingSince, NotThrottlingSince, NotCriticalSince, MissingSince, LastAlert;
        public bool HotArmed = true, ThrottleArmed = true, CriticalArmed = true, FastArmed = true;
        public bool HadTemperature, SensorLostAlerted;
        /// <summary>Most serious alert type (rank) delivered within the current cooldown.</summary>
        public int LastRank;
        public double? PeakClock;

        public void Add(DateTimeOffset t, double temp, double? clock, int keepSeconds)
        {
            _recent.Enqueue((t, temp, clock));
            while (_recent.Count > 0 && (t - _recent.Peek().T).TotalSeconds > keepSeconds) _recent.Dequeue();
            // Reference clock for "% lost": peak of the last 5 minutes before throttling started.
            if (ThrottlingSince is null)
                PeakClock = _recent.Where(x => x.Clock is > 0).Select(x => x.Clock).DefaultIfEmpty(null).Max();
        }

        /// <summary>Current temperature minus the lowest one in the last <paramref name="seconds"/>.</summary>
        public double RiseOver(DateTimeOffset now, int seconds)
        {
            double? min = null, last = null;
            foreach (var x in _recent)
            {
                if ((now - x.T).TotalSeconds > seconds) continue;
                if (min is null || x.Temp < min) min = x.Temp;
                last = x.Temp;
            }
            return min is { } m && last is { } l ? l - m : 0;
        }

        public void ResetConditions()
        {
            HotSince = ThrottlingSince = null;
            _recent.Clear();
        }

        public void Reset()
        {
            ResetConditions();
            NotThrottlingSince = NotCriticalSince = MissingSince = null;
            HotArmed = ThrottleArmed = CriticalArmed = FastArmed = true;
            SensorLostAlerted = false;
        }
    }
}

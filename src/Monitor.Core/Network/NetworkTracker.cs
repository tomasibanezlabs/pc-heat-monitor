namespace PcHeatMonitor.Core.Network;

/// <summary>One minute of history (no network name, ever).</summary>
public sealed record NetworkMinute(DateTimeOffset Time, double DownMbps, double UpMbps, double? RouterMs, double? JitterMs,
    double LossPercent, double? SignalPercent, NetworkVerdict Worst);

/// <summary>What changed this second, for the history file and the log.</summary>
public sealed record NetworkUpdate(NetworkState State, NetworkDrop? DropStarted, NetworkDrop? DropEnded, NetworkMinute? MinuteDone);

/// <summary>
/// Turns one reading per second into the card's state (task 11). Pure logic, no clock of its own, no I/O.
/// <list type="bullet">
/// <item>Download/upload: from the adapter's byte counters, smoothed over ~4 s, in megabits per second.</item>
/// <item>Quality: router (and, if on, internet) pings over the last minute: latency, jitter (mean change between
/// consecutive answers) and loss.</item>
/// <item>Online: Windows says internet (or limited internet), and, with the internet check on, the internet host still
/// answers. A drop is an offline period of at least <see cref="NetworkSettings.DropSeconds"/>.</item>
/// <item>The verdict comes from status, signal, latency and loss, never from the download rate: a quiet connection
/// that downloads nothing is fine.</item>
/// </list>
/// </summary>
public sealed class NetworkTracker(NetworkSettings? settings = null)
{
    public NetworkSettings Settings { get; set; } = settings ?? NetworkSettings.Recommended;

    private static readonly TimeSpan PingWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RateWindow = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan SignalWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ChartWindow = TimeSpan.FromMinutes(5);

    private readonly Queue<(DateTimeOffset T, long Rx, long Tx)> _counters = new();
    private readonly Queue<(DateTimeOffset T, double Down, double Up)> _chart = new();
    private readonly Queue<PingSample> _router = new(), _internet = new();
    private readonly Queue<(DateTimeOffset T, double Signal)> _signal = new();
    private readonly List<NetworkDrop> _drops = new();
    private string _connectionId = "\0";
    private bool _routerAnswered, _internetAnswered;
    private DateTimeOffset? _offlineSince;
    private NetworkDrop? _openDrop;
    private NetworkProblem _problem;
    private DateTimeOffset _problemSince;

    // Minute aggregation for the history file.
    private long? _minute;
    private double _sumDown, _sumUp, _sumSignal;
    private int _n, _nSignal;
    private NetworkVerdict _worst;

    public NetworkState State { get; private set; } = NetworkState.Empty;
    /// <summary>Last 5 minutes of download / upload (Mbps), one point per second, oldest first.</summary>
    public IReadOnlyList<double> RecentDown => [.. _chart.Select(c => c.Down)];
    public IReadOnlyList<double> RecentUp => [.. _chart.Select(c => c.Up)];
    public IReadOnlyList<NetworkDrop> Drops => _drops;

    /// <summary>Drops from the history file (after a restart), so "drops today" and "in the last hour" survive it.</summary>
    public void Seed(IEnumerable<NetworkDrop> drops)
    {
        foreach (var d in drops.Where(d => d.End is not null)) _drops.Add(d);
        _drops.Sort((a, b) => a.Start.CompareTo(b.Start));
    }

    public NetworkUpdate Update(NetworkReading r)
    {
        var s = Settings;
        var now = r.Time;
        if (r.ConnectionId != _connectionId)
        {
            // Another adapter or network: averages from the old one would mislead.
            _connectionId = r.ConnectionId;
            _counters.Clear(); _router.Clear(); _internet.Clear(); _signal.Clear();
            _routerAnswered = _internetAnswered = false;
        }

        // ---- rates ----
        double down = 0, up = 0;
        var rated = true;   // false for the first sample of a connection: no rate yet, so no chart point (not a fake 0)
        if (r.BytesReceived is { } rx && r.BytesSent is { } tx)
        {
            if (_counters.Count > 0 && (rx < _counters.Last().Rx || tx < _counters.Last().Tx)) _counters.Clear();   // counters restarted
            _counters.Enqueue((now, rx, tx));
            while (_counters.Count > 1 && now - _counters.Peek().T > RateWindow) _counters.Dequeue();
            var first = _counters.Peek();
            var secs = (now - first.T).TotalSeconds;
            if (secs > 0)
            {
                down = (rx - first.Rx) * 8 / 1e6 / secs;
                up = (tx - first.Tx) * 8 / 1e6 / secs;
            }
            else rated = false;
        }
        else _counters.Clear();
        if (rated) _chart.Enqueue((now, down, up));
        while (_chart.Count > 0 && now - _chart.Peek().T > ChartWindow) _chart.Dequeue();

        // ---- pings ----
        foreach (var p in r.RouterPings) { _router.Enqueue(p); _routerAnswered |= p.Ms is not null; }
        foreach (var p in r.InternetPings) { _internet.Enqueue(p); _internetAnswered |= p.Ms is not null; }
        Trim(_router, now); Trim(_internet, now);
        if (!s.CheckInternet) { _internet.Clear(); _internetAnswered = false; }
        var router = Stats(_router);
        var internet = Stats(_internet);

        // ---- signal ----
        if (r.Kind == LinkKind.Wifi && r.SignalPercent is { } sig) _signal.Enqueue((now, sig));
        else _signal.Clear();
        while (_signal.Count > 0 && now - _signal.Peek().T > SignalWindow) _signal.Dequeue();
        double? signal = _signal.Count > 0 ? _signal.Average(x => x.Signal) : null;

        // ---- online / drops ----
        var windowsOnline = r.Connectivity is Connectivity.Internet or Connectivity.Limited;
        var online = windowsOnline && !InternetDown(now);
        NetworkDrop? started = null, ended = null;
        if (!online)
        {
            _offlineSince ??= now;
            if (_openDrop is null && now - _offlineSince.Value >= TimeSpan.FromSeconds(s.DropSeconds))
                started = _openDrop = new NetworkDrop(_offlineSince.Value, null);
        }
        else if (_offlineSince is not null)
        {
            if (_openDrop is not null)
            {
                ended = _openDrop with { End = now };
                _drops.Add(ended);
                _openDrop = null;
            }
            _offlineSince = null;
        }
        while (_drops.Count > 0 && now - _drops[0].Start > TimeSpan.FromDays(2)) _drops.RemoveAt(0);
        var all = _openDrop is null ? _drops : [.. _drops, _openDrop];
        var today = now.ToLocalTime().Date;
        var dropsToday = all.Count(d => d.Start.ToLocalTime().Date == today);
        var dropsHour = all.Count(d => now - d.Start <= TimeSpan.FromHours(1));

        // ---- verdict ----
        var (verdict, problem) = Judge(r, online, signal, router, internet, dropsHour);
        if (problem != _problem) { _problem = problem; _problemSince = now; }

        State = new NetworkState(now, r.Kind, r.Connectivity, r.NetworkName, signal is { } sg ? Math.Round(sg) : null, r.LinkMbps,
            down, up, router, !_routerAnswered && router.Sent > 0, internet, s.CheckInternet, online, _offlineSince,
            verdict, problem, dropsToday, dropsHour, problem == NetworkProblem.None ? TimeSpan.Zero : now - _problemSince);

        return new NetworkUpdate(State, started, ended, Aggregate(now, down, up, signal, router, verdict));
    }

    /// <summary>
    /// With the internet check on: the host answered before on this connection, and its last two pings got no answer
    /// while the router still answers (or never answers pings at all). Then it's the internet, not this PC or the Wi-Fi.
    /// </summary>
    private bool InternetDown(DateTimeOffset now)
    {
        if (!Settings.CheckInternet || !_internetAnswered || _internet.Count < 2) return false;
        var last2 = _internet.Skip(_internet.Count - 2).ToList();
        if (last2.Any(p => p.Ms is not null)) return false;
        return RouterOk(now);
    }

    private bool RouterOk(DateTimeOffset now) => !_routerAnswered || _router.Any(p => p.Ms is not null && now - p.Time <= TimeSpan.FromSeconds(10));

    private (NetworkVerdict, NetworkProblem) Judge(NetworkReading r, bool online, double? signal, PingStats router, PingStats internet, int dropsHour)
    {
        var s = Settings;
        if (!online)
        {
            if (r.Connectivity == Connectivity.Disconnected || r.Kind == LinkKind.None) return (NetworkVerdict.Offline, NetworkProblem.Disconnected);
            if (r.Connectivity == Connectivity.LocalOnly) return (NetworkVerdict.Offline, NetworkProblem.NoInternet);
            return (NetworkVerdict.Offline, NetworkProblem.InternetDown);
        }
        const int minPings = 5;
        var routerValid = _routerAnswered && router.Sent >= minPings;
        var internetValid = s.CheckInternet && _internetAnswered && internet.Sent >= 2;

        // Poor, most important first.
        if (r.Connectivity == Connectivity.Limited) return (NetworkVerdict.Poor, NetworkProblem.Limited);
        if (dropsHour >= s.RepeatedDrops) return (NetworkVerdict.Poor, NetworkProblem.Dropping);
        if (signal is { } sg && sg < s.WeakSignalPercent) return (NetworkVerdict.Poor, NetworkProblem.WeakSignal);
        if (routerValid && router.LossPercent >= s.PoorLossPercent) return (NetworkVerdict.Poor, NetworkProblem.RouterLoss);
        if (routerValid && router.LatencyMs >= s.PoorRouterMs) return (NetworkVerdict.Poor, NetworkProblem.RouterSlow);
        if (internetValid && internet.LossPercent >= s.PoorLossPercent) return (NetworkVerdict.Poor, NetworkProblem.InternetLoss);
        if (internetValid && internet.LatencyMs >= s.PoorInternetMs) return (NetworkVerdict.Poor, NetworkProblem.InternetSlow);

        // Fair.
        if (signal is { } sf && sf < s.FairSignalPercent) return (NetworkVerdict.Fair, NetworkProblem.FairSignal);
        if (routerValid && router.LossPercent >= s.FairLossPercent) return (NetworkVerdict.Fair, NetworkProblem.RouterLoss);
        if (routerValid && router.LatencyMs >= s.FairRouterMs) return (NetworkVerdict.Fair, NetworkProblem.RouterSlow);
        if (routerValid && router.JitterMs >= s.FairJitterMs) return (NetworkVerdict.Fair, NetworkProblem.Jitter);
        if (internetValid && internet.LatencyMs >= s.FairInternetMs) return (NetworkVerdict.Fair, NetworkProblem.InternetSlow);
        if (internetValid && internet.LossPercent >= s.FairLossPercent) return (NetworkVerdict.Fair, NetworkProblem.InternetLoss);

        return (NetworkVerdict.Good, NetworkProblem.None);
    }

    private static void Trim(Queue<PingSample> q, DateTimeOffset now)
    {
        while (q.Count > 0 && now - q.Peek().Time > PingWindow) q.Dequeue();
    }

    /// <summary>Latency = average answer time; jitter = mean absolute change between consecutive answers (RFC 3550 style, unsmoothed).</summary>
    internal static PingStats Stats(IEnumerable<PingSample> pings)
    {
        var list = pings.ToList();
        if (list.Count == 0) return PingStats.None;
        var ok = list.Where(p => p.Ms is not null).Select(p => p.Ms!.Value).ToList();
        double? latency = ok.Count > 0 ? Math.Round(ok.Average(), 1) : null;
        double? jitter = ok.Count > 1 ? Math.Round(ok.Zip(ok.Skip(1), (a, b) => Math.Abs(b - a)).Average(), 1) : null;
        return new PingStats(list.Count, list.Count - ok.Count, latency, jitter);
    }

    private NetworkMinute? Aggregate(DateTimeOffset now, double down, double up, double? signal, PingStats router, NetworkVerdict verdict)
    {
        var minute = now.ToUnixTimeSeconds() / 60 * 60;
        NetworkMinute? done = null;
        if (_minute is { } m && minute != m && _n > 0)
            done = new NetworkMinute(DateTimeOffset.FromUnixTimeSeconds(m), Math.Round(_sumDown / _n, 3), Math.Round(_sumUp / _n, 3),
                router.LatencyMs, router.JitterMs, Math.Round(router.LossPercent, 1), _nSignal > 0 ? Math.Round(_sumSignal / _nSignal) : null, _worst);
        if (_minute != minute)
        {
            _minute = minute;
            _sumDown = _sumUp = _sumSignal = 0;
            _n = _nSignal = 0;
            _worst = NetworkVerdict.Unknown;
        }
        _sumDown += down; _sumUp += up; _n++;
        if (signal is { } sg) { _sumSignal += sg; _nSignal++; }
        if (verdict > _worst) _worst = verdict;
        return done;
    }
}

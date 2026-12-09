namespace PcHeatMonitor.Core.Network;

/// <summary>How this PC is connected.</summary>
public enum LinkKind { None, Wifi, Ethernet, Other }

/// <summary>Windows' own verdict (NetworkConnectivityLevel): none, local network only, captive/limited, internet.</summary>
public enum Connectivity { Disconnected, LocalOnly, Limited, Internet }

/// <summary>The card's word and colour. Unknown: just started, nothing measured yet.</summary>
public enum NetworkVerdict { Unknown, Good, Fair, Poor, Offline }

/// <summary>What's wrong, most important first. The card says it in one plain sentence; tips and alerts build on it.</summary>
public enum NetworkProblem
{
    None,
    Disconnected,
    /// <summary>Connected to the network, but Windows sees no internet.</summary>
    NoInternet,
    /// <summary>The router answers but the internet host doesn't (only with "Also check the internet itself").</summary>
    InternetDown,
    /// <summary>Windows says internet is limited (often a sign-in page, e.g. a hotel or café network).</summary>
    Limited,
    /// <summary>Several drops in the last hour.</summary>
    Dropping,
    WeakSignal,
    RouterLoss,
    RouterSlow,
    InternetLoss,
    InternetSlow,
    /// <summary>Fair only: the signal is so-so.</summary>
    FairSignal,
    /// <summary>Fair only: ping times vary a lot.</summary>
    Jitter,
}

/// <summary>One ping: its time, and the round trip in ms (null = no answer).</summary>
public sealed record PingSample(DateTimeOffset Time, double? Ms);

/// <summary>
/// One second of what the provider read. Byte counters are the active adapter's running totals (they restart when the
/// adapter changes; the tracker handles that). Pings are the ones that finished since the last reading.
/// </summary>
public sealed record NetworkReading(
    DateTimeOffset Time,
    LinkKind Kind,
    Connectivity Connectivity,
    /// <summary>Wi-Fi name. Private: shown on the card only, never logged, stored or exported.</summary>
    string? NetworkName,
    int? SignalPercent,
    double? LinkMbps,
    long? BytesReceived,
    long? BytesSent,
    IReadOnlyList<PingSample> RouterPings,
    IReadOnlyList<PingSample> InternetPings,
    /// <summary>An id for the current connection (adapter + network), so a change of network restarts the averages.</summary>
    string ConnectionId = "");

/// <summary>Reads the connection once per second. Real: Windows APIs in the app. Synthetic: scripted scenarios for tests.</summary>
public interface INetworkProvider : IDisposable
{
    NetworkReading Read(DateTimeOffset now);
}

/// <summary>Ping stats over the last minute. Latency and jitter are null until something answered.</summary>
public sealed record PingStats(int Sent, int Lost, double? LatencyMs, double? JitterMs)
{
    public double LossPercent => Sent == 0 ? 0 : 100.0 * Lost / Sent;
    public static PingStats None { get; } = new(0, 0, null, null);
}

/// <summary>A period without internet: start and (once back) end.</summary>
public sealed record NetworkDrop(DateTimeOffset Start, DateTimeOffset? End)
{
    public TimeSpan Length(DateTimeOffset now) => (End ?? now) - Start;
}

/// <summary>Everything the card, tips and alerts need, recomputed every second.</summary>
public sealed record NetworkState(
    DateTimeOffset Time,
    LinkKind Kind,
    Connectivity Connectivity,
    string? NetworkName,
    /// <summary>Wi-Fi signal, averaged over 10 s.</summary>
    double? SignalPercent,
    double? LinkMbps,
    /// <summary>Download / upload, megabits per second, smoothed over ~4 s.</summary>
    double DownMbps,
    double UpMbps,
    PingStats Router,
    /// <summary>The router never answered a ping on this connection (some block them): its numbers mean nothing.</summary>
    bool RouterSilent,
    PingStats Internet,
    bool InternetCheckOn,
    bool Online,
    DateTimeOffset? OfflineSince,
    NetworkVerdict Verdict,
    NetworkProblem Problem,
    int DropsToday,
    int DropsLastHour,
    /// <summary>How long the current problem has lasted (for tips: only sustained problems become tips).</summary>
    TimeSpan ProblemFor)
{
    public static NetworkState Empty { get; } = new(DateTimeOffset.MinValue, LinkKind.None, Connectivity.Disconnected, null, null, null,
        0, 0, PingStats.None, false, PingStats.None, false, true, null, NetworkVerdict.Unknown, NetworkProblem.None, 0, 0, TimeSpan.Zero);
}

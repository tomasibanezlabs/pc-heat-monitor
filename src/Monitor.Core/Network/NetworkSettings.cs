namespace PcHeatMonitor.Core.Network;

/// <summary>
/// Internet monitor settings (task 11). Thresholds are starting points with sources in PROGRESS.md (task 11):
/// latency from ITU-T G.114, loss and jitter from common VoIP guidance, Wi-Fi signal from Windows' linear mapping of
/// <c>wlanSignalQuality</c> (0 % = −100 dBm, 100 % = −50 dBm).
/// </summary>
public sealed record NetworkSettings
{
    /// <summary>Show the Internet card and measure at all. Off = no pings, no counters.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>"Also check the internet itself": OFF by default (privacy). Pings <see cref="InternetHost"/>.</summary>
    public bool CheckInternet { get; init; }
    /// <summary>The host pinged when <see cref="CheckInternet"/> is on: Cloudflare's public DNS by default.</summary>
    public string InternetHost { get; init; } = DefaultInternetHost;
    public const string DefaultInternetHost = "1.1.1.1";
    public int InternetIntervalSeconds { get; init; } = 15;
    /// <summary>One ping to the router every this many seconds (30 a minute: loss steps of ~3 %).</summary>
    public int RouterIntervalSeconds { get; init; } = 2;

    /// <summary>Offline this long → "Connection lost" (blips of a few seconds aren't worth a notification).</summary>
    public int LostSeconds { get; init; } = 20;
    /// <summary>Offline at least this long counts as a drop ("drops today"); shorter is a blip.</summary>
    public int DropSeconds { get; init; } = 3;
    /// <summary>This many drops within an hour → "keeps dropping" (one summary alert).</summary>
    public int RepeatedDrops { get; init; } = 3;

    /// <summary>Wi-Fi signal below this → Poor ("weak"), ≈ −82 dBm.</summary>
    public double WeakSignalPercent { get; init; } = 35;
    /// <summary>Wi-Fi signal below this → Fair, ≈ −72 dBm.</summary>
    public double FairSignalPercent { get; init; } = 55;
    /// <summary>A weak signal must last this long before it alerts.</summary>
    public int WeakSignalSeconds { get; init; } = 120;

    /// <summary>Lost pings over the last minute: Fair from 1 %, Poor from 5 %.</summary>
    public double FairLossPercent { get; init; } = 1;
    public double PoorLossPercent { get; init; } = 5;
    /// <summary>Router round trip (a home router answers in a few ms): Fair from 30 ms, Poor from 100 ms.</summary>
    public double FairRouterMs { get; init; } = 30;
    public double PoorRouterMs { get; init; } = 100;
    /// <summary>Internet round trip: Fair from 100 ms, Poor from 150 ms (G.114's interactive limit).</summary>
    public double FairInternetMs { get; init; } = 100;
    public double PoorInternetMs { get; init; } = 150;
    /// <summary>Ping-to-ping variation: Fair from 30 ms.</summary>
    public double FairJitterMs { get; init; } = 30;
    /// <summary>Loss/latency must stay Poor this long before it alerts.</summary>
    public int QualitySustainSeconds { get; init; } = 120;
    /// <summary>Weak-signal and poor-connection alerts: at most one per this many minutes.</summary>
    public int AlertCooldownMinutes { get; init; } = 30;

    /// <summary>Alerts per type (Settings → Internet).</summary>
    public bool AlertConnectionLost { get; init; } = true;
    public bool AlertWeakWifi { get; init; } = true;
    public bool AlertPoorConnection { get; init; } = true;
    public bool AlertRepeatedDrops { get; init; } = true;

    public static NetworkSettings Recommended { get; } = new();

    /// <summary>
    /// The internet host must be a plain IP address or host name (letters, digits, dots, dashes, colons for IPv6):
    /// never a URL, path or anything with spaces. Anything else falls back to the default.
    /// </summary>
    public static string SafeHost(string? host)
    {
        var h = (host ?? "").Trim();
        if (h.Length is 0 or > 253) return DefaultInternetHost;
        foreach (var ch in h)
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or ':')) return DefaultInternetHost;
        return h;
    }
}

namespace PcHeatMonitor.Core.Network;

/// <summary>Scripted connections for tests and screenshots (task 11). Never touches the real network.</summary>
public enum NetworkScenario
{
    /// <summary>Wi-Fi at 78 %, router 3 ms, ~12 Mbps download.</summary>
    Good,
    /// <summary>Wi-Fi at ~28 %: weak signal, a few lost pings.</summary>
    WeakWifi,
    /// <summary>Fine for 30 s, then the internet goes (router still answers); after 60 s more Windows says "no internet".</summary>
    InternetDown,
    /// <summary>Drops for 25 s every 3 minutes, starting at 1 min.</summary>
    Flapping,
    /// <summary>A network cable: no signal, 1 Gb/s link, router under 1 ms.</summary>
    Ethernet,
    /// <summary>Connected for 10 s, then disconnected.</summary>
    Offline,
}

/// <summary>
/// Deterministic: the same scenario and the same seconds give the same readings. One router ping every
/// <see cref="NetworkSettings.RouterIntervalSeconds"/>, one internet ping every <see cref="NetworkSettings.InternetIntervalSeconds"/>.
/// </summary>
public sealed class SyntheticNetworkProvider(NetworkScenario scenario, DateTimeOffset start, NetworkSettings? settings = null) : INetworkProvider
{
    public const string SyntheticName = "Synthetic Wi-Fi";
    public NetworkSettings Settings { get; set; } = settings ?? NetworkSettings.Recommended;

    private long _rx = 5_000_000_000, _tx = 400_000_000;

    public NetworkReading Read(DateTimeOffset now)
    {
        var t = (int)Math.Max(0, Math.Round((now - start).TotalSeconds));
        var wifi = scenario != NetworkScenario.Ethernet;
        var connected = scenario switch
        {
            NetworkScenario.Offline => t < 10,
            NetworkScenario.Flapping => !(t >= 60 && (t - 60) % 180 < 25),
            _ => true,
        };
        var internetUp = scenario != NetworkScenario.InternetDown || t < 30;
        var connectivity = !connected ? Connectivity.Disconnected
            : scenario == NetworkScenario.InternetDown && t >= 90 ? Connectivity.LocalOnly
            : Connectivity.Internet;

        // Traffic: a few Mbps with a slow wave (a video or a download), only while online.
        double downMbps = 0, upMbps = 0;
        if (connected && internetUp)
        {
            downMbps = scenario == NetworkScenario.WeakWifi ? 3 + Wave(t, 1) : 12 + 6 * Wave(t, 2);
            upMbps = 0.8 + 0.3 * Wave(t, 3);
        }
        _rx += (long)(Math.Max(0, downMbps) * 1e6 / 8);
        _tx += (long)(Math.Max(0, upMbps) * 1e6 / 8);

        var router = new List<PingSample>();
        if (connected && t % Math.Max(1, Settings.RouterIntervalSeconds) == 0)
        {
            var lost = scenario == NetworkScenario.WeakWifi && t % 14 == 0;   // ~1 in 7 pings: ~14 % loss
            var ms = scenario switch
            {
                NetworkScenario.Ethernet => 0.6 + 0.2 * Math.Abs(Wave(t, 4)),
                NetworkScenario.WeakWifi => 18 + 25 * Math.Abs(Wave(t, 5)),
                _ => 3 + 1.5 * Math.Abs(Wave(t, 6)),
            };
            router.Add(new PingSample(now, lost ? null : Math.Round(ms, 1)));
        }
        var internet = new List<PingSample>();
        if (Settings.CheckInternet && connected && t % Math.Max(1, Settings.InternetIntervalSeconds) == 0)
            internet.Add(new PingSample(now, internetUp ? Math.Round(18 + 4 * Math.Abs(Wave(t, 7)), 1) : null));

        return new NetworkReading(now,
            connected ? (wifi ? LinkKind.Wifi : LinkKind.Ethernet) : LinkKind.None,
            connectivity,
            connected && wifi ? SyntheticName : null,
            connected && wifi ? (scenario == NetworkScenario.WeakWifi ? 28 + (int)(3 * Wave(t, 8)) : 78 + (int)(2 * Wave(t, 9))) : null,
            connected ? (wifi ? (scenario == NetworkScenario.WeakWifi ? 58.5 : 866.7) : 1000) : null,
            connected ? _rx : null, connected ? _tx : null,
            router, internet,
            connected ? (wifi ? "synthetic-wifi" : "synthetic-ethernet") : "");
    }

    private static double Wave(int t, int channel) => 0.6 * Math.Sin(t * 0.05 + channel * 1.7) + 0.4 * Math.Sin(t * 0.13 + channel * 0.5);

    public void Dispose() { }
}

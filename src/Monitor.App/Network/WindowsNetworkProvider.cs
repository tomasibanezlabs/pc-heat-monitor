using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core.Network;
using WinConn = Windows.Networking.Connectivity;

namespace PcHeatMonitor.App.Network;

/// <summary>
/// The real connection, read from Windows by the tray app (normal user; the sensor service has no network code). Task 11.
/// <list type="bullet">
/// <item>Active adapter, type, link speed and byte counters: <see cref="NetworkInterface"/> (re-read every 5 s).</item>
/// <item>Windows' verdict: <c>NetworkInformation.GetInternetConnectionProfile().GetNetworkConnectivityLevel()</c>,
/// re-read every 5 s and whenever Windows says the network changed.</item>
/// <item>Wi-Fi signal %, name and link rate: Native Wi-Fi <c>WlanQueryInterface</c>. On Windows 11 24H2+ without location
/// consent that call is denied: then Windows' signal bars (0–5 → %) and, if Windows gives it, the name. The app never
/// asks for location, and never reads the access point's MAC address.</item>
/// <item>Pings: one tiny ICMP echo to the default gateway (the router) every 2 s; to the internet host only when the user
/// turned on "Also check the internet itself".</item>
/// </list>
/// Network names stay in memory for the card: never logged.
/// </summary>
public sealed class WindowsNetworkProvider : INetworkProvider
{
    private readonly ConcurrentQueue<PingSample> _router = new(), _internet = new();
    private readonly CancellationTokenSource _cts = new();
    private volatile NetworkSettings _settings;
    private volatile IPAddress? _gateway;
    private NetworkInterface? _adapter;
    private LinkKind _kind;
    private Connectivity _connectivity = Connectivity.Disconnected;
    private DateTimeOffset _lastRefresh;
    private volatile bool _dirty = true;
    private string? _name;
    private int? _signal;
    private double? _linkMbps;
    private DateTimeOffset _lastWifi;
    private IntPtr _wlan;
    private bool _wlanDenied, _loggedDenied;

    public WindowsNetworkProvider(NetworkSettings settings)
    {
        _settings = settings;
        try { WinConn.NetworkInformation.NetworkStatusChanged += OnStatusChanged; }
        catch (Exception ex) { Log.Warn($"Network: no change events ({ex.GetType().Name})"); }
        _ = Task.Run(() => RouterLoop(_cts.Token));
        _ = Task.Run(() => InternetLoop(_cts.Token));
    }

    public NetworkSettings Settings { get => _settings; set => _settings = value; }

    private void OnStatusChanged(object? sender) => _dirty = true;

    public NetworkReading Read(DateTimeOffset now)
    {
        if (_dirty || now - _lastRefresh >= TimeSpan.FromSeconds(5)) Refresh(now);
        if (_kind == LinkKind.Wifi && now - _lastWifi >= TimeSpan.FromSeconds(2)) ReadWifi(now);

        long? rx = null, tx = null;
        if (_adapter is { } a)
        {
            try
            {
                var st = a.GetIPStatistics();
                rx = st.BytesReceived;
                tx = st.BytesSent;
            }
            catch (NetworkInformationException) { _dirty = true; }
        }
        return new NetworkReading(now, _kind, _connectivity, _kind == LinkKind.Wifi ? _name : null, _kind == LinkKind.Wifi ? _signal : null,
            _linkMbps, rx, tx, Drain(_router), Drain(_internet), _adapter is null ? "" : $"{_adapter.Id}|{_name}");
    }

    private static List<PingSample> Drain(ConcurrentQueue<PingSample> q)
    {
        var list = new List<PingSample>();
        while (q.TryDequeue(out var p)) list.Add(p);
        return list;
    }

    private void Refresh(DateTimeOffset now)
    {
        _dirty = false;
        _lastRefresh = now;
        WinConn.ConnectionProfile? profile = null;
        try { profile = WinConn.NetworkInformation.GetInternetConnectionProfile(); }
        catch (Exception ex) { Log.Warn($"Network: profile unavailable ({ex.GetType().Name})"); }

        NetworkInterface? chosen = null;
        IPAddress? gateway = null;
        try
        {
            var candidates = NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                            && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                .Select(n => (Nic: n, Gw: Gateway(n)))
                .Where(x => x.Gw is not null)
                .ToList();
            var adapterId = profile?.NetworkAdapter?.NetworkAdapterId;
            var pick = candidates.FirstOrDefault(x => adapterId is { } id && Guid.TryParse(x.Nic.Id, out var g) && g == id);
            if (pick.Nic is null && candidates.Count > 0) pick = candidates[0];
            chosen = pick.Nic;
            gateway = pick.Gw;
        }
        catch (NetworkInformationException ex) { Log.Warn($"Network: adapters unreadable ({ex.Message})"); }

        var oldKind = _kind;
        _adapter = chosen;
        _gateway = gateway;
        _kind = chosen is null ? LinkKind.None
            : chosen.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? LinkKind.Wifi
            : chosen.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.Ethernet3Megabit ? LinkKind.Ethernet
            : LinkKind.Other;
        _linkMbps = chosen is not null && chosen.Speed > 0 ? Math.Round(chosen.Speed / 1e6, 1) : null;

        var old = _connectivity;
        try
        {
            _connectivity = chosen is null ? Connectivity.Disconnected
                : profile is null ? Connectivity.LocalOnly
                : profile.GetNetworkConnectivityLevel() switch
                {
                    WinConn.NetworkConnectivityLevel.InternetAccess => Connectivity.Internet,
                    WinConn.NetworkConnectivityLevel.ConstrainedInternetAccess => Connectivity.Limited,
                    WinConn.NetworkConnectivityLevel.LocalAccess => Connectivity.LocalOnly,
                    _ => Connectivity.Disconnected,
                };
        }
        catch (Exception ex) { Log.Warn($"Network: connectivity unreadable ({ex.GetType().Name})"); }
        if (_kind != LinkKind.Wifi) { _name = null; _signal = null; }
        else if (_kind != oldKind) ReadWifi(now, profile);
        // The type and Windows' verdict only: never the network's name.
        if (old != _connectivity || oldKind != _kind) Log.Info($"Network: {_kind}, {_connectivity}");
    }

    private static IPAddress? Gateway(NetworkInterface n)
    {
        try
        {
            return n.GetIPProperties().GatewayAddresses.Select(g => g.Address)
                .Where(a => !a.Equals(IPAddress.Any) && !a.Equals(IPAddress.IPv6Any))
                .OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1)
                .FirstOrDefault();
        }
        catch (NetworkInformationException) { return null; }
    }

    // ---------------- Wi-Fi ----------------

    private void ReadWifi(DateTimeOffset now, WinConn.ConnectionProfile? profile = null)
    {
        _lastWifi = now;
        if (_adapter is null || !Guid.TryParse(_adapter.Id, out var iface)) return;
        if (!_wlanDenied && TryWlan(iface)) return;
        // Fallback (location off on Windows 11 24H2+, or no WLAN service): Windows' bars and, if given, the name.
        try
        {
            profile ??= WinConn.NetworkInformation.GetInternetConnectionProfile();
            if (profile?.IsWlanConnectionProfile == true)
            {
                _signal = profile.GetSignalBars() is { } bars ? bars * 20 : null;
                try { _name = profile.WlanConnectionProfileDetails?.GetConnectedSsid(); } catch (Exception) { _name = null; }
            }
        }
        catch (Exception ex) { Log.Warn($"Network: Wi-Fi details unavailable ({ex.GetType().Name})"); }
    }

    private const int CurrentConnection = 7;   // wlan_intf_opcode_current_connection
    private const uint AccessDenied = 5;

    /// <summary>
    /// WLAN_CONNECTION_ATTRIBUTES, read by offset (wlanapi.h): the association attributes start at 520 (state 4 + mode 4 +
    /// profile name 512): SSID length 520, SSID 524 (32 bytes), signal quality 576, receive rate (kbps) 580. The BSSID (the
    /// access point's MAC address, at 560) is never read.
    /// </summary>
    private bool TryWlan(Guid iface)
    {
        try
        {
            if (_wlan == IntPtr.Zero && WlanOpenHandle(2, IntPtr.Zero, out _, out _wlan) != 0) { _wlanDenied = true; return false; }
            var err = WlanQueryInterface(_wlan, ref iface, CurrentConnection, IntPtr.Zero, out _, out var data, IntPtr.Zero);
            if (err != 0)
            {
                if (err == AccessDenied)
                {
                    _wlanDenied = true;
                    if (!_loggedDenied) Log.Info("Network: Windows hides Wi-Fi details (location off); using signal bars");
                    _loggedDenied = true;
                }
                return false;
            }
            try
            {
                var ssidLength = Math.Clamp(Marshal.ReadInt32(data, 520), 0, 32);
                var ssid = new byte[ssidLength];
                Marshal.Copy(data + 524, ssid, 0, ssidLength);
                _name = ssidLength > 0 ? System.Text.Encoding.UTF8.GetString(ssid) : null;
                _signal = Math.Clamp(Marshal.ReadInt32(data, 576), 0, 100);
                var rxKbps = (uint)Marshal.ReadInt32(data, 580);
                if (rxKbps > 0) _linkMbps = Math.Round(rxKbps / 1000.0, 1);
            }
            finally { WlanFreeMemory(data); }
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            _wlanDenied = true;
            return false;
        }
    }

    [DllImport("wlanapi.dll")]
    private static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr clientHandle);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanCloseHandle(IntPtr clientHandle, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    private static extern uint WlanQueryInterface(IntPtr clientHandle, ref Guid interfaceGuid, int opCode, IntPtr reserved,
        out uint dataSize, out IntPtr data, IntPtr opcodeValueType);
    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);

    // ---------------- pings ----------------

    private async Task RouterLoop(CancellationToken ct)
    {
        using var ping = new Ping();
        while (!ct.IsCancellationRequested)
        {
            if (_gateway is { } gw) _router.Enqueue(await PingOnce(ping, gw.ToString(), 1000));
            if (!await Wait(Math.Max(1, _settings.RouterIntervalSeconds), ct)) return;
        }
    }

    private async Task InternetLoop(CancellationToken ct)
    {
        using var ping = new Ping();
        while (!ct.IsCancellationRequested)
        {
            var s = _settings;
            if (s.Enabled && s.CheckInternet && _gateway is not null)
                _internet.Enqueue(await PingOnce(ping, NetworkSettings.SafeHost(s.InternetHost), 2000));
            if (!await Wait(Math.Clamp(s.InternetIntervalSeconds, 5, 300), ct)) return;
        }
    }

    private static async Task<PingSample> PingOnce(Ping ping, string host, int timeoutMs)
    {
        var at = DateTimeOffset.UtcNow;
        try
        {
            var r = await ping.SendPingAsync(host, timeoutMs);
            return new PingSample(at, r.Status == IPStatus.Success ? r.RoundtripTime : null);
        }
        catch (Exception ex) when (ex is PingException or InvalidOperationException or ArgumentException) { return new PingSample(at, null); }
    }

    private static async Task<bool> Wait(int seconds, CancellationToken ct)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(seconds), ct); return true; }
        catch (TaskCanceledException) { return false; }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { WinConn.NetworkInformation.NetworkStatusChanged -= OnStatusChanged; } catch (Exception) { }
        if (_wlan != IntPtr.Zero) { WlanCloseHandle(_wlan, IntPtr.Zero); _wlan = IntPtr.Zero; }
    }
}

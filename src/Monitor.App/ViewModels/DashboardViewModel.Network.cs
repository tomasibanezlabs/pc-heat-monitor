using System.Windows.Data;
using System.Windows.Media;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Network;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.App.ViewModels;

/// <summary>
/// The Internet card (task 11), next to the parts. Simple: status word and colour, Wi-Fi bars, "Using 12 Mbps now" (or,
/// when something's wrong, one plain sentence). Detailed adds router latency/jitter/loss, the internet check, download and
/// upload with MB/s, signal and link speed, drops today, a 5-minute chart and "Run a speed test".
/// </summary>
public sealed class InternetCardViewModel : ObservableObject
{
    private string _model = "", _statusWord = "", _plainLine = "", _routerLine = "", _internetLine = "", _downText = "", _upText = "", _linkLine = "";
    private Brush _statusBrush = Brushes.Gray;
    private int _bars;
    private bool _showBars, _problem;
    private IReadOnlyList<double> _down = [], _up = [];

    public string CardTitle => Loc.T("Net.Title");
    /// <summary>The Wi-Fi's name, "Ethernet" or "Not connected". Private: never logged or exported.</summary>
    public string Model { get => _model; private set => Set(ref _model, value); }
    public string SimpleStatusWord { get => _statusWord; private set => Set(ref _statusWord, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }
    /// <summary>Wi-Fi bars lit, 0–4.</summary>
    public int Bars { get => _bars; private set { if (Set(ref _bars, value)) { Raise(nameof(Bar1)); Raise(nameof(Bar2)); Raise(nameof(Bar3)); Raise(nameof(Bar4)); } } }
    public bool Bar1 => Bars >= 1;
    public bool Bar2 => Bars >= 2;
    public bool Bar3 => Bars >= 3;
    public bool Bar4 => Bars >= 4;
    public bool ShowBars { get => _showBars; private set => Set(ref _showBars, value); }
    public string PlainLine { get => _plainLine; private set => Set(ref _plainLine, value); }
    /// <summary>The plain line is a problem: drawn in the status colour.</summary>
    public bool HasProblem { get => _problem; private set => Set(ref _problem, value); }
    public string RouterLine { get => _routerLine; private set => Set(ref _routerLine, value); }
    public string InternetLine { get => _internetLine; private set => Set(ref _internetLine, value); }
    /// <summary>"↓ 12 Mbps (1.5 MB/s)" in the chart's download colour, "↑ 0.8 Mbps (0.1 MB/s)" in its upload colour: the
    /// line doubles as the chart's legend.</summary>
    public string DownText { get => _downText; private set => Set(ref _downText, value); }
    public string UpText { get => _upText; private set => Set(ref _upText, value); }
    /// <summary>"Signal 78 % · link 867 Mbps · drops today: 0".</summary>
    public string LinkLine { get => _linkLine; private set => Set(ref _linkLine, value); }
    public IReadOnlyList<double> RecentDown { get => _down; private set => Set(ref _down, value); }
    public IReadOnlyList<double> RecentUp { get => _up; private set => Set(ref _up, value); }
    /// <summary>Download and upload share one scale (the larger of the two), so upload isn't drawn as big as download.</summary>
    public double ChartRange { get => _chartRange; private set => Set(ref _chartRange, value); }
    private double _chartRange = 1;
    /// <summary>The cards' container style reads this (Simple hides some part cards); the Internet card always shows.</summary>
    public bool ShowTile => true;
    public string AccessibleName => $"{CardTitle}: {SimpleStatusWord}. {PlainLine}";

    public void Update(NetworkState st, IReadOnlyList<double> down, IReadOnlyList<double> up, string internetHost)
    {
        Raise(nameof(CardTitle));
        Model = st.Kind switch
        {
            LinkKind.Wifi => string.IsNullOrEmpty(st.NetworkName) ? Loc.T("Net.Wifi") : st.NetworkName,
            LinkKind.Ethernet => Loc.T("Net.Ethernet"),
            LinkKind.Other => Loc.T("Net.OtherLink"),
            _ => "",   // the plain line already says "Not connected to any network"
        };
        SimpleStatusWord = Loc.T($"Net.Verdict.{st.Verdict}");
        StatusBrush = Format.StatusBrush(VerdictStatus(st.Verdict));
        ShowBars = st.Kind == LinkKind.Wifi && st.SignalPercent is not null;
        Bars = SignalBars(st.SignalPercent);
        var problem = ProblemLine(st);
        HasProblem = problem.Length > 0;
        PlainLine = HasProblem ? problem : Loc.T("Net.Using", Mbps(st.DownMbps + st.UpMbps));

        var c = Loc.Instance.Culture;
        RouterLine = !st.Online && st.Router.Sent == 0 ? ""
            : st.RouterSilent ? Loc.T("Net.Router.Silent")
            : st.Router.LatencyMs is null ? Loc.T("Net.Router.Measuring")
            : Loc.T("Net.Router.Line", Ms(st.Router.LatencyMs), Ms(st.Router.JitterMs), Pct(st.Router.LossPercent));
        InternetLine = !st.InternetCheckOn ? ""
            : st.Internet.Sent == 0 ? Loc.T("Net.Internet.Measuring", internetHost)
            : st.Internet.LatencyMs is null ? Loc.T("Net.Internet.NoAnswer", internetHost)
            : Loc.T("Net.Internet.Line", internetHost, Ms(st.Internet.LatencyMs), Pct(st.Internet.LossPercent));
        DownText = st.Online ? Loc.T("Net.Down", Mbps(st.DownMbps), MBps(st.DownMbps)) : "";
        UpText = st.Online ? Loc.T("Net.Up", Mbps(st.UpMbps), MBps(st.UpMbps)) : "";
        var link = st.Kind switch
        {
            LinkKind.Wifi when st.SignalPercent is { } sig => Loc.T("Net.Link.Wifi", Pct(sig), LinkSpeed(st.LinkMbps)),
            LinkKind.Wifi => Loc.T("Net.Link.WifiHidden", LinkSpeed(st.LinkMbps)),
            LinkKind.Ethernet or LinkKind.Other when st.LinkMbps is not null => Loc.T("Net.Link.Cable", LinkSpeed(st.LinkMbps)),
            _ => "",
        };
        LinkLine = string.Join("  ·  ", new[] { link, Loc.T("Net.DropsToday", st.DropsToday.ToString(c)) }.Where(x => x.Length > 0));
        RecentDown = down;
        RecentUp = up;
        ChartRange = Math.Max(1, Math.Max(down.DefaultIfEmpty(0).Max(), up.DefaultIfEmpty(0).Max()));
        Raise(nameof(AccessibleName));
    }

    internal static HeatStatus VerdictStatus(NetworkVerdict v) => v switch
    {
        NetworkVerdict.Good => HeatStatus.Fine,
        NetworkVerdict.Fair => HeatStatus.Warm,
        NetworkVerdict.Poor => HeatStatus.Hot,
        NetworkVerdict.Offline => HeatStatus.Critical,
        _ => HeatStatus.Unknown,
    };

    /// <summary>Four bars: 75 % and up all four, then 55, 35 (the Fair/Poor thresholds) and 10.</summary>
    internal static int SignalBars(double? signal) => signal switch
    {
        null => 0,
        >= 75 => 4,
        >= 55 => 3,
        >= 35 => 2,
        >= 10 => 1,
        _ => 0,
    };

    /// <summary>One plain sentence for the problem, or "" when there is none.</summary>
    internal static string ProblemLine(NetworkState st) => st.Problem switch
    {
        NetworkProblem.None => "",
        NetworkProblem.Dropping => Loc.T(st.Kind == LinkKind.Wifi ? "Net.Problem.Dropping.Wifi" : "Net.Problem.Dropping", st.DropsLastHour.ToString(Loc.Instance.Culture)),
        NetworkProblem.WeakSignal or NetworkProblem.FairSignal => Loc.T($"Net.Problem.{st.Problem}", Pct(st.SignalPercent ?? 0)),
        NetworkProblem.RouterLoss => Loc.T("Net.Problem.RouterLoss", Pct(st.Router.LossPercent)),
        NetworkProblem.RouterSlow => Loc.T("Net.Problem.RouterSlow", Ms(st.Router.LatencyMs)),
        NetworkProblem.Jitter => Loc.T("Net.Problem.Jitter", Ms(st.Router.JitterMs)),
        NetworkProblem.InternetLoss => Loc.T("Net.Problem.InternetLoss", Pct(st.Internet.LossPercent)),
        NetworkProblem.InternetSlow => Loc.T("Net.Problem.InternetSlow", Ms(st.Internet.LatencyMs)),
        _ => Loc.T($"Net.Problem.{st.Problem}"),
    };

    /// <summary>Megabits per second, how internet plans are sold: "12 Mbps", "0.8 Mbps".</summary>
    internal static string Mbps(double v) => $"{v.ToString(v >= 10 ? "0" : "0.0", Loc.Instance.Culture)}{Format.Nb}Mbps";
    /// <summary>Megabytes per second (what a download dialog shows): Mbps ÷ 8.</summary>
    internal static string MBps(double mbps) { var v = mbps / 8; return $"{v.ToString(v >= 10 ? "0" : "0.0", Loc.Instance.Culture)}{Format.Nb}MB/s"; }
    internal static string Ms(double? v) => v switch
    {
        null => "—",
        < 1 => $"<1{Format.Nb}ms",
        { } x => $"{x.ToString("0", Loc.Instance.Culture)}{Format.Nb}ms",
    };
    private static string Pct(double v) => $"{v.ToString("0", Loc.Instance.Culture)}{Format.Nb}%";
    private static string LinkSpeed(double? mbps) => mbps is { } v ? (v >= 1000
        ? $"{(v / 1000).ToString("0.#", Loc.Instance.Culture)}{Format.Nb}Gbps"
        : $"{v.ToString("0", Loc.Instance.Culture)}{Format.Nb}Mbps") : "—";
}

public sealed partial class DashboardViewModel
{
    private NetworkCoordinator? _network;

    /// <summary>The parts' cards and, at the end, the Internet card: one grid, same size everywhere.</summary>
    public CompositeCollection AllCards { get; } = [];
    public InternetCardViewModel Internet { get; } = new();
    private bool _showInternet;
    public bool ShowInternet
    {
        get => _showInternet;
        private set
        {
            if (!Set(ref _showInternet, value)) return;
            if (value) AllCards.Add(Internet); else AllCards.Remove(Internet);
            VisibleCards = CountVisibleCards();
        }
    }

    private void AttachNetwork(NetworkCoordinator? network)
    {
        AllCards.Add(new CollectionContainer { Collection = Cards });
        _network = network;
        if (network is null) return;
        network.Changed += RefreshNetwork;
        RefreshNetwork();
    }

    private void DetachNetwork()
    {
        if (_network is not null) _network.Changed -= RefreshNetwork;
    }

    public void RefreshNetwork()
    {
        if (_network is null) return;
        ShowInternet = _network.Enabled;
        if (!ShowInternet) return;
        var s = CurrentSettings?.Network ?? NetworkSettings.Recommended;
        Internet.Update(_network.State, _network.RecentDown, _network.RecentUp, NetworkSettings.SafeHost(s.InternetHost));
        if (DetailsOpen && Details.IsInternet) RefreshDetails();
        // Its tips join the heat tips (same list, same feedback buttons) when they change.
        if (!_network.Tips.Select(t => t.Key).SequenceEqual(_lastNetworkTips))
        {
            _lastNetworkTips = [.. _network.Tips.Select(t => t.Key)];
            RefreshTips();
        }
    }

    private IReadOnlyList<string> _lastNetworkTips = [];

    /// <summary>Opens the speed test website in the browser (a hard-coded link; the app itself makes no request).</summary>
    public static void OpenSpeedTest() => WebLinks.Open(WebLink.SpeedTest);
}

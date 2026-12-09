using PcHeatMonitor.Core.Alerts;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.Tests;

/// <summary>
/// Task 11: the internet monitor's rules over scripted connections (one reading per second, like the app). Nothing here
/// touches the real network.
/// </summary>
public class NetworkTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private sealed record Run(List<NetworkState> States, List<AlertItem> Items, List<Alert> Alerts, NetworkTracker Tracker);

    /// <summary>Feeds <paramref name="seconds"/> readings through tracker → rules → alert engine.</summary>
    private static Run Simulate(INetworkProvider p, int seconds, NetworkSettings? s = null, Func<int, AlertContext>? ctx = null,
        AlertEngine? engine = null)
    {
        s ??= NetworkSettings.Recommended;
        var tracker = new NetworkTracker(s);
        var rules = new NetworkAlertRules(s);
        engine ??= new AlertEngine();
        var states = new List<NetworkState>();
        var items = new List<AlertItem>();
        var alerts = new List<Alert>();
        for (var t = 0; t < seconds; t++)
        {
            var now = T0.AddSeconds(t);
            var st = tracker.Update(p.Read(now)).State;
            var found = rules.Evaluate(st);
            states.Add(st);
            items.AddRange(found);
            alerts.AddRange(engine.Evaluate(now, [], null, ctx?.Invoke(t) ?? new AlertContext(), found));
        }
        return new Run(states, items, alerts, tracker);
    }

    private static Run Scenario(NetworkScenario sc, int seconds, NetworkSettings? s = null, Func<int, AlertContext>? ctx = null) =>
        Simulate(new SyntheticNetworkProvider(sc, T0, s ?? NetworkSettings.Recommended), seconds, s, ctx);

    /// <summary>Good Wi-Fi with the adapter switched off between <paramref name="offFrom"/> and <paramref name="offTo"/> (seconds).</summary>
    private sealed class WifiOff(int offFrom, int offTo) : INetworkProvider
    {
        private readonly SyntheticNetworkProvider _good = new(NetworkScenario.Good, T0);
        public NetworkReading Read(DateTimeOffset now)
        {
            var r = _good.Read(now);
            var t = (now - T0).TotalSeconds;
            return t >= offFrom && t < offTo
                ? new NetworkReading(now, LinkKind.None, Connectivity.Disconnected, null, null, null, null, null, [], [], "")
                : r;
        }
        public void Dispose() { }
    }

    // ---------------- the "done when" real-run case, simulated ----------------

    [Fact]
    public void Wifi_off_for_30_seconds_gives_exactly_one_lost_and_one_back_alert()
    {
        var run = Simulate(new WifiOff(120, 150), 600);
        var types = run.Alerts.SelectMany(a => a.Items).Select(i => i.Type).ToList();
        Assert.Equal([AlertType.ConnectionLost, AlertType.ConnectionBack], types);
        var back = run.Alerts.SelectMany(a => a.Items).Single(i => i.Type == AlertType.ConnectionBack);
        Assert.InRange(back.Duration.TotalSeconds, 29, 31);
        Assert.Equal(1, run.States[^1].DropsToday);
    }

    [Fact]
    public void A_10_second_blip_alerts_nothing_but_counts_as_a_drop()
    {
        var run = Simulate(new WifiOff(100, 110), 300);
        Assert.Empty(run.Alerts);
        Assert.Equal(1, run.States[^1].DropsToday);
    }

    // ---------------- scenarios ----------------

    [Fact]
    public void Good_wifi_is_Good_with_a_download_rate()
    {
        var run = Scenario(NetworkScenario.Good, 120);
        var st = run.States[^1];
        Assert.Equal(NetworkVerdict.Good, st.Verdict);
        Assert.Equal(NetworkProblem.None, st.Problem);
        Assert.Equal(LinkKind.Wifi, st.Kind);
        Assert.InRange(st.DownMbps, 5, 25);
        Assert.InRange(st.Router.LatencyMs ?? -1, 1, 10);
        Assert.Empty(run.Alerts);
        Assert.InRange(run.Tracker.RecentDown.Count, 115, 121);   // one point a second, 2 min in (the chart keeps 5 min)
    }

    [Fact]
    public void Weak_wifi_is_Poor_and_alerts_once_after_two_minutes()
    {
        var run = Scenario(NetworkScenario.WeakWifi, 1800);
        Assert.Equal(NetworkVerdict.Poor, run.States[^1].Verdict);
        Assert.Equal(NetworkProblem.WeakSignal, run.States[^1].Problem);
        var weak = Assert.Single(run.Items, i => i.Type == AlertType.WeakWifi);
        Assert.InRange(weak.Value ?? 0, 20, 35);
        Assert.InRange(weak.Duration.TotalSeconds, 120, 125);
        Assert.Single(run.Alerts);   // one notification in 30 minutes
    }

    [Fact]
    public void Router_fine_but_internet_down_says_its_the_provider_with_the_check_on()
    {
        var s = NetworkSettings.Recommended with { CheckInternet = true };
        var run = Scenario(NetworkScenario.InternetDown, 85, s);
        var st = run.States[^1];
        Assert.Equal(NetworkProblem.InternetDown, st.Problem);
        Assert.Equal(NetworkVerdict.Offline, st.Verdict);
        Assert.NotNull(st.Router.LatencyMs);
        Assert.Single(run.Items, i => i.Type == AlertType.ConnectionLost);
    }

    [Fact]
    public void Without_the_internet_check_the_app_waits_for_Windows_and_never_claims_it_is_the_provider()
    {
        var run = Scenario(NetworkScenario.InternetDown, 200);
        Assert.DoesNotContain(run.States, x => x.Problem == NetworkProblem.InternetDown);
        Assert.False(run.States[60].InternetCheckOn);
        Assert.Equal(NetworkProblem.NoInternet, run.States[^1].Problem);   // Windows says "no internet" from 90 s
        Assert.Single(run.Items, i => i.Type == AlertType.ConnectionLost);
    }

    [Fact]
    public void Flapping_gives_one_lost_one_back_then_one_summary_not_an_alert_per_drop()
    {
        // Down 25 s every 3 minutes for an hour: 20 drops.
        var run = Scenario(NetworkScenario.Flapping, 3600);
        var types = run.Items.Select(i => i.Type).ToList();
        Assert.Equal(1, types.Count(t => t == AlertType.RepeatedDrops));
        Assert.Equal(2, types.Count(t => t == AlertType.ConnectionLost));   // the first two drops; the third ends in the summary
        Assert.Equal(2, types.Count(t => t == AlertType.ConnectionBack));
        // In an hour of a connection dropping every 3 minutes: "back (down 25 s)" twice (lost and back fall in one merge
        // window), then one summary.
        Assert.Equal([AlertType.ConnectionBack, AlertType.ConnectionBack, AlertType.RepeatedDrops],
            run.Alerts.Select(a => Assert.Single(a.Items).Type));
        Assert.Contains(run.States, x => x.Problem == NetworkProblem.Dropping);
        var summary = run.Items.First(i => i.Type == AlertType.RepeatedDrops);
        Assert.True(summary.Count >= 3);
    }

    [Fact]
    public void Ethernet_is_Good_with_no_signal_and_a_gigabit_link()
    {
        var st = Scenario(NetworkScenario.Ethernet, 90).States[^1];
        Assert.Equal(LinkKind.Ethernet, st.Kind);
        Assert.Null(st.SignalPercent);
        Assert.Null(st.NetworkName);
        Assert.Equal(1000, st.LinkMbps);
        Assert.Equal(NetworkVerdict.Good, st.Verdict);
    }

    [Fact]
    public void Offline_alerts_lost_once_and_stays_quiet()
    {
        var run = Scenario(NetworkScenario.Offline, 1800);
        Assert.Equal(NetworkVerdict.Offline, run.States[^1].Verdict);
        Assert.Equal(NetworkProblem.Disconnected, run.States[^1].Problem);
        var lost = Assert.Single(run.Items);
        Assert.Equal(AlertType.ConnectionLost, lost.Type);
        Assert.Single(run.Alerts);
    }

    [Fact]
    public void Synthetic_scenarios_are_deterministic()
    {
        var a = Scenario(NetworkScenario.WeakWifi, 200).States.Select(s => (s.Verdict, s.SignalPercent, s.DownMbps));
        var b = Scenario(NetworkScenario.WeakWifi, 200).States.Select(s => (s.Verdict, s.SignalPercent, s.DownMbps));
        Assert.Equal(a, b);
    }

    // ---------------- quality rules ----------------

    [Fact]
    public void The_verdict_never_comes_from_the_download_rate_alone()
    {
        // An idle PC (0 Mbps) on a perfect link is Good, not Poor.
        var p = new FuncProvider(t => new NetworkReading(T0.AddSeconds(t), LinkKind.Ethernet, Connectivity.Internet, null, null, 1000,
            1_000, 1_000, t % 2 == 0 ? [new PingSample(T0.AddSeconds(t), 2)] : [], [], "eth"));
        var st = Simulate(p, 120).States[^1];
        Assert.Equal(0, st.DownMbps);
        Assert.Equal(NetworkVerdict.Good, st.Verdict);
    }

    [Fact]
    public void A_router_that_never_answers_pings_is_not_a_problem()
    {
        var p = new FuncProvider(t => new NetworkReading(T0.AddSeconds(t), LinkKind.Ethernet, Connectivity.Internet, null, null, 1000,
            1_000, 1_000, t % 2 == 0 ? [new PingSample(T0.AddSeconds(t), null)] : [], [], "eth"));
        var st = Simulate(p, 300).States[^1];
        Assert.True(st.RouterSilent);
        Assert.Equal(NetworkVerdict.Good, st.Verdict);
    }

    [Theory]
    [InlineData(0, 3, NetworkVerdict.Good)]
    [InlineData(1, 3, NetworkVerdict.Fair)]     // 1 in 30 = 3 % loss → Fair (from 1 %)
    [InlineData(2, 3, NetworkVerdict.Poor)]     // 2 in 30 = 7 % → Poor (from 5 %)
    [InlineData(0, 50, NetworkVerdict.Fair)]    // router 30 ms → Fair
    [InlineData(0, 140, NetworkVerdict.Poor)]   // router 100 ms → Poor
    public void Router_loss_and_latency_thresholds(int lostOf30, double ms, NetworkVerdict expected)
    {
        var p = new FuncProvider(t => new NetworkReading(T0.AddSeconds(t), LinkKind.Ethernet, Connectivity.Internet, null, null, 1000,
            1_000, 1_000, t % 2 == 0 ? [new PingSample(T0.AddSeconds(t), (t / 2) % 30 < lostOf30 ? null : ms)] : [], [], "eth"));
        Assert.Equal(expected, Simulate(p, 180).States[^1].Verdict);
    }

    [Fact]
    public void Ping_stats_loss_latency_and_jitter()
    {
        var s = NetworkTracker.Stats([new(T0, 10), new(T0, 20), new(T0, null), new(T0, 10)]);
        Assert.Equal(4, s.Sent);
        Assert.Equal(1, s.Lost);
        Assert.Equal(25, s.LossPercent);
        Assert.Equal(13.3, s.LatencyMs!.Value, 1);
        Assert.Equal(10, s.JitterMs);   // |20−10|, |10−20| → mean 10
        Assert.Equal(PingStats.None.Sent, NetworkTracker.Stats([]).Sent);
    }

    [Fact]
    public void Turning_the_monitor_off_stops_its_alerts()
    {
        var s = NetworkSettings.Recommended with { Enabled = false };
        Assert.Empty(Scenario(NetworkScenario.Offline, 300, s).Items);
    }

    [Fact]
    public void Per_type_switches_silence_only_their_type()
    {
        var s = NetworkSettings.Recommended with { AlertWeakWifi = false };
        Assert.DoesNotContain(Scenario(NetworkScenario.WeakWifi, 600, s).Items, i => i.Type == AlertType.WeakWifi);
        s = NetworkSettings.Recommended with { AlertConnectionLost = false };
        Assert.Empty(Simulate(new WifiOff(60, 120), 300, s).Items);
    }

    // ---------------- alert engine gating ----------------

    [Fact]
    public void In_a_fullscreen_game_only_connection_lost_and_back_notify()
    {
        var run = Simulate(new WifiOff(120, 150), 600, ctx: _ => new AlertContext(FullscreenAppRunning: true));
        Assert.Equal([AlertType.ConnectionLost, AlertType.ConnectionBack], run.Alerts.SelectMany(a => a.Items).Select(i => i.Type));

        var weak = Scenario(NetworkScenario.WeakWifi, 600, ctx: t => new AlertContext(FullscreenAppRunning: t < 400));
        var held = Assert.Single(weak.Alerts);   // held during the game, delivered as the summary afterwards
        Assert.True(held.HeldSummary);
        Assert.Equal(T0.AddSeconds(400), held.Time);
    }

    [Fact]
    public void Connection_lost_gets_through_the_hourly_cap()
    {
        var engine = new AlertEngine(AlertSettings.Recommended with { MaxPerHour = 1 });
        var filler = new AlertItem(AlertType.WeakWifi, NetworkAlertRules.ComponentId, "", PcHeatMonitor.Core.Model.ComponentKind.Other);
        Assert.Single(engine.Evaluate(T0, [], null, new AlertContext(), [filler]).Concat(engine.Evaluate(T0.AddSeconds(6), [], null, new AlertContext())));
        var run = Simulate(new WifiOff(120, 150), 600, engine: engine);
        Assert.Equal([AlertType.ConnectionLost, AlertType.ConnectionBack], run.Alerts.SelectMany(a => a.Items).Select(i => i.Type));
    }

    [Fact]
    public void Heat_alerts_off_still_lets_internet_alerts_through()
    {
        var engine = new AlertEngine(AlertSettings.Recommended with { Enabled = false });
        var run = Simulate(new WifiOff(120, 150), 600, engine: engine);
        Assert.Equal(2, run.Alerts.Count);
    }

    [Fact]
    public void Pausing_alerts_pauses_internet_alerts_too()
    {
        var run = Simulate(new WifiOff(120, 150), 600, ctx: _ => new AlertContext(PausedUntil: T0.AddHours(1)));
        Assert.Empty(run.Alerts);
    }

    // ---------------- settings, tips, history ----------------

    [Theory]
    [InlineData("1.1.1.1", "1.1.1.1")]
    [InlineData("dns.google", "dns.google")]
    [InlineData("2606:4700:4700::1111", "2606:4700:4700::1111")]
    [InlineData("", NetworkSettings.DefaultInternetHost)]
    [InlineData(null, NetworkSettings.DefaultInternetHost)]
    [InlineData("http://evil.example/x", NetworkSettings.DefaultInternetHost)]
    [InlineData("a b", NetworkSettings.DefaultInternetHost)]
    [InlineData("-c 999 host", NetworkSettings.DefaultInternetHost)]
    public void Only_a_plain_address_is_accepted_as_the_internet_host(string? input, string expected) =>
        Assert.Equal(expected, NetworkSettings.SafeHost(input));

    [Fact]
    public void The_internet_check_is_off_by_default_and_the_router_check_is_local()
    {
        Assert.False(NetworkSettings.Recommended.CheckInternet);
        Assert.True(NetworkSettings.Recommended.Enabled);
        var p = new SyntheticNetworkProvider(NetworkScenario.Good, T0);
        Assert.All(Enumerable.Range(0, 60).Select(t => p.Read(T0.AddSeconds(t))), r => Assert.Empty(r.InternetPings));
    }

    [Fact]
    public void Tips_come_only_for_lasting_problems_and_are_safe_for_anyone()
    {
        var s = NetworkSettings.Recommended;
        var run = Scenario(NetworkScenario.WeakWifi, 300);
        Assert.Empty(NetworkTips.Evaluate(run.States[30], s));   // too soon
        var tip = Assert.Single(NetworkTips.Evaluate(run.States[^1], s));
        Assert.Equal("Net.WeakSignal", tip.RuleId);
        Assert.Equal(TipSafety.SafeForAnyone, tip.Safety);
        Assert.NotEmpty(tip.Evidence);

        Assert.Empty(NetworkTips.Evaluate(Scenario(NetworkScenario.Good, 300).States[^1], s));
        var offline = Assert.Single(NetworkTips.Evaluate(Scenario(NetworkScenario.Offline, 120).States[^1], s));
        Assert.Equal(TipSeverity.Warning, offline.Severity);
        var provider = NetworkTips.Evaluate(Scenario(NetworkScenario.InternetDown, 85, s with { CheckInternet = true }).States[^1], s);
        Assert.Equal("Net.InternetDown", Assert.Single(provider).RuleId);
    }

    [Fact]
    public void Every_tip_and_evidence_key_has_text_in_both_languages()
    {
        var en = Strings("en");
        var es = Strings("es");
        var scenarios = Enum.GetValues<NetworkScenario>();
        var s = NetworkSettings.Recommended with { CheckInternet = true };
        var tips = scenarios.SelectMany(sc => Scenario(sc, 900, s).States.SelectMany(st => NetworkTips.Evaluate(st, s))).ToList();
        Assert.NotEmpty(tips);
        foreach (var key in tips.SelectMany(t => new[] { $"Tip.{t.RuleId}.Title", $"Tip.{t.RuleId}.Why", $"Tip.{t.RuleId}.Do" }
                     .Concat(t.Evidence.Select(e => $"Evidence.{e.Key}"))).Distinct())
        {
            Assert.True(en.ContainsKey(key), $"EN missing {key}");
            Assert.True(es.ContainsKey(key), $"ES missing {key}");
        }
        foreach (var p in Enum.GetValues<NetworkProblem>().Where(p => p != NetworkProblem.None))
            Assert.True(en.ContainsKey($"Net.Problem.{p}") || en.ContainsKey($"Net.Problem.{p}.Wifi"), $"EN missing Net.Problem.{p}");
    }

    private static Dictionary<string, string> Strings(string lang) =>
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(Repo.Root, "src", "Monitor.App", "Localization", $"Strings.{lang}.json")))!;

    [Fact]
    public void History_keeps_minutes_and_drops_without_names_and_honours_retention()
    {
        var path = Path.Combine(Path.GetTempPath(), $"pchm-net-{Guid.NewGuid():N}.db");
        try
        {
            using (var h = new NetworkHistory(path))
            {
                h.AddMinute(new NetworkMinute(T0.AddDays(-40), 5, 1, 3, 1, 0, 70, NetworkVerdict.Good));
                h.AddMinute(new NetworkMinute(T0, 12, 0.8, 3.5, 0.7, 0, 78, NetworkVerdict.Good));
                h.SaveDrop(new NetworkDrop(T0.AddMinutes(-10), null));
                h.SaveDrop(new NetworkDrop(T0.AddMinutes(-10), T0.AddMinutes(-9)));
                h.SaveDrop(new NetworkDrop(T0.AddDays(-35), T0.AddDays(-35).AddMinutes(1)));
                h.Maintain(T0);
                Assert.Single(h.Minutes(T0.AddDays(-60)));
                var drop = Assert.Single(h.Drops(T0.AddDays(-60)));
                Assert.Equal(TimeSpan.FromMinutes(1), drop.Length(T0));
            }
            var bytes = File.ReadAllBytes(path);
            Assert.DoesNotContain(SyntheticNetworkProvider.SyntheticName, System.Text.Encoding.UTF8.GetString(bytes));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var f in Directory.EnumerateFiles(Path.GetTempPath(), Path.GetFileName(path) + "*")) File.Delete(f);
        }
    }

    [Fact]
    public void Drops_seeded_from_history_count_today()
    {
        var tracker = new NetworkTracker();
        tracker.Seed([new NetworkDrop(T0.AddMinutes(-30), T0.AddMinutes(-29)), new NetworkDrop(T0.AddMinutes(-20), T0.AddMinutes(-19))]);
        var st = tracker.Update(new SyntheticNetworkProvider(NetworkScenario.Good, T0).Read(T0)).State;
        Assert.Equal(2, st.DropsLastHour);
    }

    private sealed class FuncProvider(Func<int, NetworkReading> at) : INetworkProvider
    {
        public NetworkReading Read(DateTimeOffset now) => at((int)Math.Round((now - T0).TotalSeconds));
        public void Dispose() { }
    }
}

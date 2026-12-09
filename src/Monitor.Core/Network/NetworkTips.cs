using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Tips;
using static PcHeatMonitor.Core.Tips.EvidenceArg;

namespace PcHeatMonitor.Core.Network;

/// <summary>
/// Internet tips (task 11), in the same format as the heat tips: evidence first, then what to do, every one "Safe for
/// anyone" (move closer, use a cable, restart the router, check other devices, contact the provider). Only problems
/// that last become tips: offline for <see cref="NetworkSettings.LostSeconds"/>, anything else Poor for a minute.
/// Fair (so-so) never makes a tip; the card already says it.
/// </summary>
public static class NetworkTips
{
    public static readonly TimeSpan Sustain = TimeSpan.FromMinutes(1);

    public static IReadOnlyList<Finding> Evaluate(NetworkState st, NetworkSettings s)
    {
        if (!s.Enabled || st.Problem == NetworkProblem.None || st.Verdict is not (NetworkVerdict.Poor or NetworkVerdict.Offline)) return [];
        var need = st.Verdict == NetworkVerdict.Offline ? TimeSpan.FromSeconds(s.LostSeconds) : Sustain;
        if (st.ProblemFor < need) return [];

        var from = st.Time - st.ProblemFor;
        var evidence = new List<EvidenceItem>();
        string rule;
        var severity = TipSeverity.Advice;
        switch (st.Problem)
        {
            case NetworkProblem.Disconnected:
                rule = "Net.Disconnected";
                evidence.Add(new("Net.Offline", [Sec(st.ProblemFor.TotalSeconds)]));
                break;
            case NetworkProblem.NoInternet:
                rule = "Net.NoInternet";
                evidence.Add(new("Net.Offline", [Sec(st.ProblemFor.TotalSeconds)]));
                if (st.Router.LatencyMs is { } rl) evidence.Add(new("Net.RouterOk", [N(Math.Round(rl))]));
                break;
            case NetworkProblem.InternetDown:
                rule = "Net.InternetDown";
                evidence.Add(new("Net.Offline", [Sec(st.ProblemFor.TotalSeconds)]));
                evidence.Add(new("Net.RouterOk", [N(Math.Round(st.Router.LatencyMs ?? 0))]));
                break;
            case NetworkProblem.Limited:
                rule = "Net.Limited";
                evidence.Add(new("Net.LimitedSeen", [Sec(st.ProblemFor.TotalSeconds)]));
                break;
            case NetworkProblem.Dropping:
                rule = "Net.Dropping";
                evidence.Add(new("Net.Drops", [N(st.DropsLastHour)]));
                break;
            case NetworkProblem.WeakSignal:
                rule = "Net.WeakSignal";
                evidence.Add(new("Net.Signal", [Pct(st.SignalPercent ?? 0), Sec(st.ProblemFor.TotalSeconds)]));
                break;
            case NetworkProblem.RouterLoss or NetworkProblem.RouterSlow:
                rule = "Net.Router";
                evidence.Add(Pings("Net.RouterPings", st.Router));
                if (st.Kind == LinkKind.Wifi && st.SignalPercent is { } sig) evidence.Add(new("Net.SignalNow", [Pct(sig)]));
                break;
            case NetworkProblem.InternetLoss or NetworkProblem.InternetSlow:
                rule = "Net.Internet";
                evidence.Add(Pings("Net.InternetPings", st.Internet));
                evidence.Add(Pings("Net.RouterPings", st.Router));
                break;
            default:
                return [];
        }
        if (st.Verdict == NetworkVerdict.Offline) severity = TipSeverity.Warning;
        return [new Finding(rule, NetworkAlertRules.ComponentId, ComponentKind.Other, severity, TipSafety.SafeForAnyone, from, st.Time, evidence)];
    }

    private static EvidenceItem Pings(string key, PingStats p) =>
        new(key, [N(Math.Round(p.LatencyMs ?? 0)), N(Math.Round(p.JitterMs ?? 0)), Pct(p.LossPercent), N(p.Sent)]);
}

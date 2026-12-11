using System.Text.RegularExpressions;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.Core.Assistant;

/// <summary>
/// Task 15: the app's internal codes in plain English, for the PC summary sent to an AI. A tester saw "problem
/// 'RouterSlow'" in an answer: the summary sent enum names, and the model repeated them. Nothing that leaves the PC
/// (or shows in a bubble) is a code name now; <see cref="Identifiers"/> lists every one for the tests and for
/// <see cref="CleanAnswer"/>.
/// </summary>
public static partial class PlainWords
{
    public static string Part(ComponentKind k) => k switch
    {
        ComponentKind.Cpu => "processor (CPU)",
        ComponentKind.Gpu => "graphics card (GPU)",
        ComponentKind.Storage => "drive",
        ComponentKind.Memory => "memory (RAM)",
        ComponentKind.Motherboard => "motherboard",
        _ => "other part",
    };

    public static string Status(HeatStatus s) => s switch
    {
        HeatStatus.Fine => "fine",
        HeatStatus.Warm => "warm",
        HeatStatus.Hot => "hot",
        HeatStatus.Throttling => "slowing itself down to stay cool (throttling)",
        HeatStatus.Critical => "above its limit",
        _ => "no temperature limit known",
    };

    public static string Link(LinkKind k) => k switch
    {
        LinkKind.Wifi => "Wi-Fi",
        LinkKind.Ethernet => "cable (Ethernet)",
        LinkKind.None => "not connected",
        _ => "other",
    };

    public static string Windows(Connectivity c) => c switch
    {
        Connectivity.Internet => "internet access",
        Connectivity.Limited => "limited (maybe a sign-in page)",
        Connectivity.LocalOnly => "local network only, no internet",
        _ => "disconnected",
    };

    public static string Verdict(NetworkVerdict v) => v switch
    {
        NetworkVerdict.Good => "good",
        NetworkVerdict.Fair => "fair",
        NetworkVerdict.Poor => "poor",
        NetworkVerdict.Offline => "offline",
        _ => "not measured yet",
    };

    public static string Problem(NetworkProblem p) => p switch
    {
        NetworkProblem.None => "none",
        NetworkProblem.Disconnected => "the PC is disconnected",
        NetworkProblem.NoInternet => "connected to the network, but Windows sees no internet",
        NetworkProblem.InternetDown => "the router answers but the internet doesn't",
        NetworkProblem.Limited => "Windows says internet is limited (often a sign-in page)",
        NetworkProblem.Dropping => "the connection dropped several times in the last hour",
        NetworkProblem.WeakSignal => "the Wi-Fi signal is weak",
        NetworkProblem.RouterLoss => "some pings to the router get lost",
        NetworkProblem.RouterSlow => "the router is slow to respond",
        NetworkProblem.InternetLoss => "some pings to the internet get lost",
        NetworkProblem.InternetSlow => "the internet is slow to respond",
        NetworkProblem.FairSignal => "the Wi-Fi signal is so-so",
        NetworkProblem.Jitter => "ping times vary a lot",
        _ => Words(p.ToString()),
    };

    public static string Pattern(BottleneckKind b) => b switch
    {
        BottleneckKind.CpuLimited => "the processor holds the graphics card back",
        BottleneckKind.GpuLimited => "the graphics card is the busiest part (normal in games)",
        BottleneckKind.Balanced => "processor and graphics card both busy",
        _ => "none",
    };

    /// <summary>"RouterSlow" → "router slow": the fallback for any code without its own words.</summary>
    public static string Words(string code) => SplitCase().Replace(code, " $1").Trim().ToLowerInvariant();

    /// <summary>
    /// Every internal code name that must never reach an AI or a bubble: the enum names the app uses in its own
    /// logic that look like code (two or more capitalised words run together, such as "RouterSlow" or "CpuLimited").
    /// Single plain words ("Fine", "Warm", "Wifi") are excluded: they are ordinary English too.
    /// </summary>
    public static IReadOnlyList<string> Identifiers { get; } =
    [
        .. new[] { typeof(ComponentKind), typeof(HeatStatus), typeof(StatusReason), typeof(LinkKind), typeof(Connectivity), typeof(NetworkVerdict),
                   typeof(NetworkProblem), typeof(BottleneckKind), typeof(TipSeverity), typeof(TipSafety), typeof(Intent), typeof(ProviderError) }
            .SelectMany(Enum.GetNames)
            .Where(n => PascalCode().IsMatch(n))
            .Distinct()
    ];

    /// <summary>
    /// A safety net for AI answers: any code name that still slips through (an old summary in the history, a model
    /// guessing) is replaced with its plain words before the bubble shows it.
    /// </summary>
    public static string CleanAnswer(string text)
    {
        foreach (var id in Identifiers)
        {
            var plain = Enum.TryParse<NetworkProblem>(id, out var p) ? Problem(p)
                : Enum.TryParse<BottleneckKind>(id, out var b) ? Pattern(b)
                : Words(id);
            text = Regex.Replace(text, $@"(['""“‘]?)\b{id}\b(['""”’]?)", plain);
        }
        return text;
    }

    [GeneratedRegex(@"(?<=[a-z])([A-Z])")] private static partial Regex SplitCase();
    [GeneratedRegex(@"^[A-Z][a-z]+[A-Z][A-Za-z]*$")] private static partial Regex PascalCode();
}

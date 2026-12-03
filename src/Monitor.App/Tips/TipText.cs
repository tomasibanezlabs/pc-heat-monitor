using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.App.Tips;

/// <summary>Turns findings (keys + numbers) into plain words in the current language.</summary>
public static class TipText
{
    private static System.Globalization.CultureInfo C => Loc.Instance.Culture;

    public static string Arg(EvidenceArg a)
    {
        if (a.Unit == EvidenceUnit.Text) return a.Text ?? "";
        return a.Number is { } n ? Number(a.Unit, n) : "—";
    }

    private static string Number(EvidenceUnit unit, double n) => unit switch
    {
        EvidenceUnit.Celsius => Format.Temp(n),
        EvidenceUnit.CelsiusDelta => Format.Delta(n),
        EvidenceUnit.Percent => $"{n.ToString("0", C)}{Format.Nb}%",
        EvidenceUnit.MHz => Format.Clock(n),
        EvidenceUnit.Seconds => Format.Duration(TimeSpan.FromSeconds(n)),
        EvidenceUnit.Minutes => Format.Duration(TimeSpan.FromMinutes(n)),
        EvidenceUnit.MB => $"{n.ToString("N0", C)}{Format.Nb}MB",
        EvidenceUnit.GB => $"{n.ToString("0.0", C)}{Format.Nb}GB",
        _ => n.ToString("0.#", C),
    };

    public static string Evidence(EvidenceItem e) => Loc.T($"Evidence.{e.Key}", [.. e.Args.Select(Arg)]);

    public static string Title(Finding f) => Loc.T($"Tip.{f.RuleId}.Title", [.. (f.TitleArgs ?? []).Select(Arg)]);
    public static string Why(Finding f) => Loc.T($"Tip.{f.RuleId}.Why");
    public static string Do(Finding f) => Loc.T($"Tip.{f.RuleId}.Do");
    public static string Safety(TipSafety s) => Loc.T($"Safety.{s}");
}

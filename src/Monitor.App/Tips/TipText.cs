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
        if (a.Unit == EvidenceUnit.Key) return a.Text is { } k ? Loc.T(k) : "";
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
        EvidenceUnit.Time => Format.DayTime(DateTimeOffset.FromUnixTimeSeconds((long)n)),
        EvidenceUnit.Mbps => $"{n.ToString(n >= 10 ? "0" : "0.#", C)}{Format.Nb}Mbps",
        EvidenceUnit.Ms => n < 1 ? $"<1{Format.Nb}ms" : $"{n.ToString("0", C)}{Format.Nb}ms",
        EvidenceUnit.Watts => $"{n.ToString("0", C)}{Format.Nb}W",
        EvidenceUnit.Rpm => $"{n.ToString("N0", C)}{Format.Nb}RPM",
        _ => n.ToString("0.#", C),
    };

    public static string Evidence(EvidenceItem e) => Loc.T($"Evidence.{e.Key}", [.. e.Args.Select(Arg)]);

    public static string Title(Finding f) => Loc.T($"Tip.{f.RuleId}.Title", [.. (f.TitleArgs ?? []).Select(Arg)]);
    public static string Why(Finding f) => Loc.T($"Tip.{f.RuleId}.Why");
    public static string Do(Finding f) => Loc.T($"Tip.{f.RuleId}.Do");
    public static string Safety(TipSafety s) => Loc.T($"Safety.{s}");

    /// <summary>
    /// Simple view: a short title with no model names ("Claude Code warmed up your processor", "Your graphics card is
    /// working at full speed"). Every part rule puts the part's name first in its title; Simple says "your …" instead.
    /// </summary>
    public static string ShortTitle(Finding f)
    {
        if (f.RuleId == "WhoHeatedItUp" && f.TitleArgs is { Count: >= 2 } t)
            return Loc.T("Tip.WhoHeatedItUp.Short", Ui.Friendly.Lower(f.Kind), Arg(t[1]));
        if (f.TitleArgs is not { Count: > 0 } args || args[0].Unit != EvidenceUnit.Text || f.RuleId.StartsWith("Program.", StringComparison.Ordinal))
            return Title(f);
        var parts = args.Select(Arg).ToArray();
        parts[0] = Loc.T("Part.Your", Ui.Friendly.Lower(f.Kind));
        var title = Loc.T($"Tip.{f.RuleId}.Title", parts);
        return title.Length > 0 ? char.ToUpper(title[0], Loc.Instance.Culture) + title[1..] : title;
    }

    /// <summary>Detailed view's title: the friendly part name, or the model when another part shares its kind.</summary>
    public static string DetailedTitle(Finding f, bool sameKindTwice) => sameKindTwice ? Title(f) : ShortTitle(f);

    /// <summary>Simple view: one line ("Peak 88 °C for 21 s. Normal for a build or a game: nothing to do.").</summary>
    public static string ShortLine(Finding f)
    {
        if (f.RuleId == "WhoHeatedItUp" && f.Evidence.FirstOrDefault(e => e.Key == "Episode") is { Args.Count: >= 2 } ep)
            return Loc.T("Tip.WhoHeatedItUp.Line", Arg(ep.Args[1]), Arg(ep.Args[0]));
        return Do(f);
    }
}

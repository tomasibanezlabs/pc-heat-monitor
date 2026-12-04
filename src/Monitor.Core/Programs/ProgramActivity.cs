using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.Core.Programs;

/// <summary>How hard a program works the PC right now, in one word (Simple view).</summary>
public enum ProgramLevel { Light, Medium, Heavy }

/// <summary>What kind of program it is: picks the plain-words tip shown when it's Heavy for a while.</summary>
public enum ProgramKind { Browser, BuildOrAi, Media, Game, Windows, Unknown }

/// <summary>
/// Rules for "What's using your PC" (task 09). Pure functions over the service's per-program usage
/// (<see cref="ProgramUsage"/>: already grouped by process tree, names only).
/// </summary>
public static class ProgramActivity
{
    /// <summary>
    /// Never listed: the monitor itself (app + sensor service) and the idle pseudo-processes. Same matching as the
    /// "who heated it up" tip, so the two never disagree.
    /// </summary>
    public static bool IsExcluded(string program) =>
        WhoHeatedItUpRule.IsOwnProcess(program)
        || program is "Idle" or "System Idle Process" or "?" or "";

    /// <summary>The bar's value: the larger of CPU and GPU share (both are % of the whole PC).</summary>
    public static double Weight(ProgramUsage p) => Math.Max(p.CpuPercent, p.GpuPercent ?? 0);

    /// <summary>
    /// Light / Medium / Heavy from the smoothed shares. Heavy: at least <see cref="TipSettings.ProgramHeavyCpuAtLeast"/> %
    /// of all CPU (3 busy cores on a 12-thread CPU) or <see cref="TipSettings.ProgramHeavyGpuAtLeast"/> % GPU. Medium from
    /// a fifth of those (about one busy core). Starting points, logged in PROGRESS.md; the Heavy ones are settings.
    /// </summary>
    public static ProgramLevel Level(ProgramUsage p, TipSettings s)
    {
        var gpu = p.GpuPercent ?? 0;
        if (p.CpuPercent >= s.ProgramHeavyCpuAtLeast || gpu >= s.ProgramHeavyGpuAtLeast) return ProgramLevel.Heavy;
        if (p.CpuPercent >= s.ProgramHeavyCpuAtLeast / 5 || gpu >= s.ProgramHeavyGpuAtLeast / 3) return ProgramLevel.Medium;
        return ProgramLevel.Light;
    }

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
        { "Chrome", "Edge", "Firefox", "Brave", "Opera", "Opera GX", "Vivaldi", "Arc", "Chromium" };

    private static readonly HashSet<string> BuildOrAi = new(StringComparer.OrdinalIgnoreCase)
    {
        "Claude Code", "Codex CLI", "Gemini CLI", "VS Code", "Cursor", "Visual Studio", "Rider", "IntelliJ IDEA",
        ".NET", "Node.js", "Python", "Ollama", "LM Studio", "ComfyUI", "Stable Diffusion WebUI", "Whisper", "Jupyter",
        "MSBuild", "cl", "link", "rustc", "cargo", "go", "java", "gradle", "javac", "npm", "WSL", "WSL / virtual machine",
    };

    private static readonly HashSet<string> Media = new(StringComparer.OrdinalIgnoreCase)
    {
        "ffmpeg", "OBS", "DaVinci Resolve", "Premiere Pro", "Adobe Media Encoder", "After Effects", "Blender", "HandBrake",
        "Shotcut", "Kdenlive", "Audacity", "VOD Clipper",
    };

    private static readonly HashSet<string> Launchers = new(StringComparer.OrdinalIgnoreCase)
        { "Steam", "Epic Games", "Battle.net", "Riot Client", "EA", "EA app", "Ubisoft Connect", "GOG Galaxy", "Xbox" };

    private static readonly HashSet<string> WindowsParts = new(StringComparer.OrdinalIgnoreCase)
    {
        WindowsGroup, "Microsoft Defender", "Windows Update", "Windows Search", "System", "Registry", "Memory Compression",
        "Explorer", "Antimalware Service Executable", "Desktop Window Manager", "dwm", "audiodg", "WmiPrvSE",
        "svchost", "services", "wininit", "winlogon", "csrss", "smss", "lsass", "fontdrvhost", "spoolsv", "sihost",
        "taskhostw", "RuntimeBroker", "ctfmon", "conhost", "SearchHost", "SearchIndexer", "StartMenuExperienceHost",
        "ShellExperienceHost", "TextInputHost", "Secure System", "Interrupts", "MsMpEng", "TiWorker", "TrustedInstaller",
        "SecurityHealthService", "WUDFHost", "dllhost", "LsaIso", "Widgets", "WidgetService", "PhoneExperienceHost",
    };

    /// <summary>The one name Windows' own processes are shown under, and only when together they're Heavy (task 10).</summary>
    public const string WindowsGroup = "Windows";

    /// <summary>Windows' own processes (dwm, Memory Compression, System, Defender…): hidden from the list by default.</summary>
    public static bool IsWindowsPart(string program) =>
        WindowsParts.Contains(program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? program[..^4] : program);

    /// <summary>
    /// Folds Windows' own processes into one "Windows" entry, kept only when that entry is Heavy: they are part of
    /// the PC, not something the user runs, so they only earn a row when together they really work it.
    /// </summary>
    public static IReadOnlyList<ProgramUsage> FoldWindows(IReadOnlyList<ProgramUsage> list, TipSettings s)
    {
        var win = list.Where(p => IsWindowsPart(p.Program)).ToList();
        if (win.Count == 0) return list;
        var rest = list.Where(p => !IsWindowsPart(p.Program)).ToList();
        var folded = new ProgramUsage(WindowsGroup,
            win.OrderByDescending(Weight).Select(p => p.Program).Take(6).ToList(),
            Math.Round(win.Sum(p => p.CpuPercent), 1),
            win.Any(p => p.GpuPercent is not null) ? Math.Round(win.Sum(p => p.GpuPercent ?? 0), 1) : null,
            win.Any(p => p.MemoryMb is not null) ? win.Sum(p => p.MemoryMb ?? 0) : null);
        if (Level(folded, s) == ProgramLevel.Heavy) rest.Add(folded);
        return rest;
    }

    /// <summary>
    /// Program type from its (friendly) name and the processes it ran. Games are recognised only through their
    /// launcher or an obvious game exe: a GPU-heavy unknown program could be anything, so it stays Unknown.
    /// </summary>
    public static ProgramKind KindOf(ProgramUsage p)
    {
        var name = p.Program;
        if (Browsers.Contains(name)) return ProgramKind.Browser;
        if (WindowsParts.Contains(name)) return ProgramKind.Windows;
        if (Launchers.Contains(name) || p.Processes.Any(x => x.Equals("game.exe", StringComparison.OrdinalIgnoreCase)))
            return ProgramKind.Game;
        if (Media.Contains(name)) return ProgramKind.Media;
        if (BuildOrAi.Contains(name)) return ProgramKind.BuildOrAi;
        return ProgramKind.Unknown;
    }

    /// <summary>
    /// Keeps the top list calm: the new list is sorted by value, but two neighbours only swap, and a newcomer only
    /// replaces an incumbent, when the gap is real (at least <paramref name="margin"/> of the smaller value and at least
    /// <paramref name="minPoints"/> points). Returns at most <paramref name="count"/> names.
    /// </summary>
    public static IReadOnlyList<string> StableTop(IReadOnlyList<string> previous, IReadOnlyDictionary<string, double> values,
        int count = 5, double margin = 0.25, double minPoints = 1.5)
    {
        var prevRank = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < previous.Count; i++) prevRank.TryAdd(previous[i], i);
        int Rank(string n) => prevRank.TryGetValue(n, out var r) ? r : int.MaxValue;

        var list = values.OrderByDescending(kv => kv.Value).ThenBy(kv => Rank(kv.Key)).ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Key).ToList();
        // Bubble passes: put a pair back in its previous order while the one now ahead isn't clearly ahead.
        for (var pass = 0; pass < list.Count; pass++)
        {
            var swapped = false;
            for (var i = 0; i + 1 < list.Count; i++)
            {
                string a = list[i], b = list[i + 1];
                if (Rank(b) >= Rank(a)) continue;                       // already in the previous order
                var gap = values[a] - values[b];
                if (gap < Math.Max(minPoints, margin * values[b])) { list[i] = b; list[i + 1] = a; swapped = true; }
            }
            if (!swapped) break;
        }
        return list.Take(count).ToList();
    }
}

/// <summary>
/// Averages each program's use over the last <paramref name="window"/> samples (the service samples every 2 s, so
/// 10 samples = 20 s): bars that don't jump around. Programs missing from a sample count as 0 for it.
/// </summary>
public sealed class ProgramSmoother(int window = 10)
{
    private readonly Queue<IReadOnlyList<ProgramUsage>> _samples = new();

    public int Count => _samples.Count;

    public void Add(IReadOnlyList<ProgramUsage> sample)
    {
        _samples.Enqueue(sample.Where(p => !ProgramActivity.IsExcluded(p.Program)).ToList());
        while (_samples.Count > window) _samples.Dequeue();
    }

    /// <summary>The average of the window, busiest first, at most <paramref name="top"/> programs.</summary>
    public IReadOnlyList<ProgramUsage> Average(int top = 10)
    {
        if (_samples.Count == 0) return [];
        var n = _samples.Count;
        return _samples.SelectMany(s => s)
            .GroupBy(t => t.Program)
            .Select(g => new ProgramUsage(g.Key,
                g.SelectMany(t => t.Processes).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList(),
                Math.Round(g.Sum(t => t.CpuPercent) / n, 1),
                g.Any(t => t.GpuPercent is not null) ? Math.Round(g.Sum(t => t.GpuPercent ?? 0) / n, 1) : null,
                // Memory: the latest value, not an average (it doesn't flicker, and a program that just closed shouldn't linger).
                g.Last().MemoryMb))
            .OrderByDescending(ProgramActivity.Weight).ThenByDescending(p => p.MemoryMb ?? 0)
            .Take(top)
            .ToList();
    }
}

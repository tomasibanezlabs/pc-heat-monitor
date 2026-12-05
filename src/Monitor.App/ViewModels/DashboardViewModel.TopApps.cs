using System.Collections.ObjectModel;
using System.Windows.Media;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Tips;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Programs;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.App.ViewModels;

/// <summary>
/// One program in "What's using your PC" (task 09). Updated in place so the bars glide and an open "Processes ▸"
/// or "Why? ▸" stays open while the numbers refresh.
/// </summary>
public sealed class TopAppRowViewModel(string name) : ObservableObject
{
    private double _bar;
    private string _level = "", _details = "", _processes = "";
    private Brush _levelBrush = Brushes.Gray;
    private IReadOnlyList<double> _trend = [];
    private TipRowViewModel? _tip;

    public string Name { get; } = name;
    public Brush Accent { get; } = DashboardViewModel.ProgramBrush(name);
    /// <summary>Bar length, 0–1 of the widget's scale.</summary>
    public double Bar { get => _bar; set => Set(ref _bar, value); }
    public string Level { get => _level; set => Set(ref _level, value); }
    private bool _showLevel;
    /// <summary>The level word only when it says something: no column of "Light" (task 10).</summary>
    public bool ShowLevel { get => _showLevel; set => Set(ref _showLevel, value); }
    public Brush LevelBrush { get => _levelBrush; set => Set(ref _levelBrush, value); }
    /// <summary>Detailed: "CPU 12 % · RAM 1.4 GB · GPU 3 %".</summary>
    public string Details { get => _details; set => Set(ref _details, value); }
    public string Processes { get => _processes; set => Set(ref _processes, value); }
    public IReadOnlyList<double> Trend { get => _trend; set => Set(ref _trend, value); }
    /// <summary>The program's tip (when it's been Heavy for a while), in the tips engine's format.</summary>
    public TipRowViewModel? Tip { get => _tip; set { if (Set(ref _tip, value)) Raise(nameof(HasTip)); } }
    public bool HasTip => Tip is not null;
    // Open/closed state lives on the row, not the tip: the tip is rebuilt every refresh (its duration grows).
    private bool _whyOpen, _processesOpen;
    public bool WhyOpen { get => _whyOpen; set => Set(ref _whyOpen, value); }
    public bool ProcessesOpen { get => _processesOpen; set => Set(ref _processesOpen, value); }
    public string AccessibleName => $"{Name}: {Level}";
}

public sealed partial class DashboardViewModel
{
    /// <summary>The top programs, busiest first; at most 5.</summary>
    public ObservableCollection<TopAppRowViewModel> TopApps { get; } = [];
    private string _topAppsEmpty = "";
    /// <summary>Shown instead of the list: nothing busy, or an older service without per-program data.</summary>
    public string TopAppsEmpty { get => _topAppsEmpty; private set => Set(ref _topAppsEmpty, value); }

    /// <summary>App palette for programs: blue, violet, teal, pink, sky. Status colours (green…red) are kept for heat.</summary>
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0x5A, 0xA9, 0xFF), Color.FromRgb(0xA7, 0x8B, 0xFA), Color.FromRgb(0x2D, 0xD4, 0xBF),
        Color.FromRgb(0xF4, 0x72, 0xB6), Color.FromRgb(0x7D, 0xD3, 0xFC),
    ];

    private static readonly Dictionary<string, Brush> ProgramBrushes = new(StringComparer.Ordinal);

    /// <summary>
    /// A program keeps its colour while the app runs: colours are handed out in the order programs first appear, so
    /// the first five on screen all differ (a hash of the name collided too often with five colours).
    /// </summary>
    internal static Brush ProgramBrush(string name)
    {
        lock (ProgramBrushes)
        {
            if (ProgramBrushes.TryGetValue(name, out var known)) return known;
            var b = new SolidColorBrush(Palette[ProgramBrushes.Count % Palette.Length]);
            b.Freeze();
            return ProgramBrushes[name] = b;
        }
    }

    /// <summary>Bars share one scale: at least 25 % of the PC, so a quiet PC shows short bars and a busy one long bars.</summary>
    internal static double BarScale(IEnumerable<ProgramUsage> top) => Math.Max(25, top.Select(ProgramActivity.Weight).DefaultIfEmpty(0).Max());

    private bool _topAppsAttention, _showAllApps;
    private string _topAppsQuietLine = "";

    /// <summary>
    /// Task 10: "What's using your PC" stays one quiet line until a program has been Medium or Heavy for the tip wait.
    /// Then it moves up under the parts, gets an accent border and lists only the programs that matter.
    /// </summary>
    public bool TopAppsAttention { get => _topAppsAttention; private set { if (Set(ref _topAppsAttention, value)) Raise(nameof(TopAppsQuiet)); } }
    public bool TopAppsQuiet => !TopAppsAttention;
    /// <summary>"Nothing heavy running right now. Most active: Claude Code."</summary>
    public string TopAppsQuietLine { get => _topAppsQuietLine; private set => Set(ref _topAppsQuietLine, value); }
    /// <summary>"Show top apps ▸" in the quiet state.</summary>
    public bool ShowAllApps { get => _showAllApps; set { if (Set(ref _showAllApps, value)) RefreshTopApps(); } }
    public bool CanShowAllApps => _tips.TopApps.Top.Count > 0;
    /// <summary>"Show top apps" / "Hide top apps": the link says what a click will do.</summary>
    public string ShowAllLabel => Loc.T(ShowAllApps ? "TopApps.HideAll" : "TopApps.ShowAll");

    /// <summary>
    /// The program named in the quiet line. The busiest level wins (a short Medium burst); when all are Light, a 1 % CPU
    /// difference says nothing, so the one using the most memory is named (Claude Code, not a 1 MB vendor helper).
    /// </summary>
    internal static ProgramUsage MostActive(IReadOnlyList<ProgramUsage> top, Func<ProgramUsage, ProgramLevel> level) =>
        top.OrderByDescending(level).ThenByDescending(p => p.MemoryMb ?? 0).ThenByDescending(ProgramActivity.Weight).First();

    /// <summary>GPU % per program only when it's above 0 or the PC has a graphics card of its own (task 10).</summary>
    internal static bool ShowGpu(double? gpu, bool dedicatedGpu) => gpu is { } g && (g >= 0.5 || dedicatedGpu);

    public void RefreshTopApps()
    {
        var tracker = _tips.TopApps;
        TopAppsAttention = tracker.Available && !tracker.Quiet;
        var top = TopAppsAttention ? tracker.Notable : ShowAllApps ? tracker.Top : [];
        TopAppsQuietLine = !tracker.Available ? Loc.T("TopApps.Unavailable")
            : tracker.Top.Count == 0 ? Loc.T("TopApps.Empty")
            : Loc.T("TopApps.Quiet", MostActive(tracker.Top, tracker.LevelOf).Program);
        Raise(nameof(CanShowAllApps));
        Raise(nameof(ShowAllLabel));
        TopAppsEmpty = "";
        var dedicatedGpu = Cards.Any(c => c.Kind == ComponentKind.Gpu && !c.IsIntegrated);
        var scale = BarScale(top);
        var c = Loc.Instance.Culture;
        var now = _connection.Latest?.Snapshot.Timestamp ?? DateTimeOffset.UtcNow;

        for (var i = 0; i < top.Count; i++)
        {
            var p = top[i];
            var row = TopApps.FirstOrDefault(r => r.Name == p.Program);
            if (row is null) TopApps.Insert(Math.Min(i, TopApps.Count), row = new TopAppRowViewModel(p.Program));
            else if (TopApps.IndexOf(row) != i) TopApps.Move(TopApps.IndexOf(row), i);

            var level = tracker.LevelOf(p);
            row.Bar = Math.Clamp(ProgramActivity.Weight(p) / scale, 0.02, 1);
            row.Level = Loc.T($"TopApps.Level.{level}");
            row.ShowLevel = level != ProgramLevel.Light;
            row.LevelBrush = Format.StatusBrush(level switch
            {
                ProgramLevel.Heavy => HeatStatus.Hot,
                ProgramLevel.Medium => HeatStatus.Warm,
                _ => HeatStatus.Unknown,
            });
            var parts = new List<string> { Loc.T("TopApps.Cpu", $"{p.CpuPercent.ToString("0", c)}{Format.Nb}%") };
            if (p.MemoryMb is { } mb) parts.Add(Loc.T("TopApps.Ram", mb >= 1024 ? Format.Sensor(SensorKind.Data, mb / 1024) : Format.Sensor(SensorKind.SmallData, mb)));
            if (ShowGpu(p.GpuPercent, dedicatedGpu) && p.GpuPercent is { } g) parts.Add(Loc.T("TopApps.Gpu", $"{g.ToString("0", c)}{Format.Nb}%"));
            row.Details = string.Join("  ·  ", parts.Select(x => x.Replace(" ", Format.Nb)));
            row.Processes = p.Processes.Count > 0 ? Loc.T("TopApps.ProcessList", string.Join(", ", p.Processes)) : "";
            row.Trend = tracker.History(p.Program);
            row.Tip = tracker.Tips.TryGetValue(p.Program, out var f) ? Row(f, true, now) : null;
        }
        while (TopApps.Count > top.Count) TopApps.RemoveAt(TopApps.Count - 1);
    }

    /// <summary>"Open Task Manager": the only action offered. The app never ends or changes a process itself.</summary>
    public static void OpenTaskManager()
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("taskmgr.exe") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { Services.Log.Warn($"Couldn't open Task Manager: {ex.Message}"); }
    }
}

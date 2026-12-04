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
    /// <summary>A coloured initial instead of the program's icon (icons would need the exe path, which we never collect).</summary>
    public string Initial { get; } = name.TrimStart('.') is { Length: > 0 } n ? char.ToUpperInvariant(n[0]).ToString() : "?";
    public Brush Accent { get; } = DashboardViewModel.ProgramBrush(name);
    /// <summary>Bar length, 0–1 of the widget's scale.</summary>
    public double Bar { get => _bar; set => Set(ref _bar, value); }
    public string Level { get => _level; set => Set(ref _level, value); }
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

    public void RefreshTopApps()
    {
        var tracker = _tips.TopApps;
        var top = tracker.Top;
        TopAppsEmpty = !tracker.Available ? Loc.T("TopApps.Unavailable") : top.Count == 0 ? Loc.T("TopApps.Empty") : "";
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
            row.LevelBrush = Format.StatusBrush(level switch
            {
                ProgramLevel.Heavy => HeatStatus.Hot,
                ProgramLevel.Medium => HeatStatus.Warm,
                _ => HeatStatus.Unknown,
            });
            var parts = new List<string> { Loc.T("TopApps.Cpu", $"{p.CpuPercent.ToString("0", c)}{Format.Nb}%") };
            if (p.MemoryMb is { } mb) parts.Add(Loc.T("TopApps.Ram", mb >= 1024 ? Format.Sensor(SensorKind.Data, mb / 1024) : Format.Sensor(SensorKind.SmallData, mb)));
            if (p.GpuPercent is { } g) parts.Add(Loc.T("TopApps.Gpu", $"{g.ToString("0", c)}{Format.Nb}%"));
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

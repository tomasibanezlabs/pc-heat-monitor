using PcHeatMonitor.Core.Programs;
using PcHeatMonitor.Core.Tips;
using PcHeatMonitor.Service.Processes;

namespace PcHeatMonitor.Tests;

/// <summary>Task 09: "What's using your PC": grouping, smoothing, a calm top 5, exclusions, levels and per-program tips.</summary>
public class TopAppsTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private static ProgramUsage P(string name, double cpu, double? gpu = null, double? mb = null, params string[] procs) =>
        new(name, procs.Length > 0 ? procs : [name.ToLowerInvariant() + ".exe"], cpu, gpu, mb);

    // ---- grouping (process tree) ----

    [Fact]
    public void Claude_Code_and_what_it_launched_are_one_program()
    {
        // explorer → WindowsTerminal → pwsh → claude.exe → node.exe → pwsh → dotnet.exe
        var procs = new Dictionary<int, ProcessInfo>
        {
            [1] = new(1, 0, "explorer.exe", 1, 0),
            [2] = new(2, 1, "WindowsTerminal.exe", 2, 0),
            [3] = new(3, 2, "pwsh.exe", 3, 0),
            [4] = new(4, 3, "claude.exe", 4, 0),
            [5] = new(5, 4, "node.exe", 5, 0),
            [6] = new(6, 5, "pwsh.exe", 6, 0),
            [7] = new(7, 6, "dotnet.exe", 7, 0),
            [8] = new(8, 1, "chrome.exe", 8, 0),
            [9] = new(9, 8, "chrome.exe", 9, 0),
        };
        Assert.Equal("Claude Code", ProgramGrouping.RootOf(7, procs).Label);
        Assert.Equal("Claude Code", ProgramGrouping.RootOf(5, procs).Label);
        Assert.Equal("Chrome", ProgramGrouping.RootOf(9, procs).Label);
    }

    // ---- exclusions ----

    [Theory]
    [InlineData("PcHeatMonitor", true)]
    [InlineData("PcHeatMonitor.Service", true)]
    [InlineData("Idle", true)]
    [InlineData("System Idle Process", true)]
    [InlineData("Chrome", false)]
    public void The_monitor_and_idle_are_never_listed(string name, bool excluded) =>
        Assert.Equal(excluded, ProgramActivity.IsExcluded(name));

    [Fact]
    public void Excluded_programs_never_reach_the_list()
    {
        var smoother = new ProgramSmoother();
        smoother.Add([P("PcHeatMonitor.Service", 3), P("Idle", 90), P("Chrome", 2)]);
        Assert.Equal(["Chrome"], smoother.Average().Select(p => p.Program));

        var tracker = new TopAppsTracker(TipSettings.Recommended);
        tracker.Update(T0, [P("PcHeatMonitor", 5), P("Chrome", 2)]);
        Assert.Equal(["Chrome"], tracker.Top.Select(p => p.Program));
    }

    // ---- smoothing ----

    [Fact]
    public void Use_is_averaged_over_the_window_and_missing_samples_count_as_zero()
    {
        var smoother = new ProgramSmoother(window: 4);
        smoother.Add([P("Chrome", 40, mb: 1000)]);
        smoother.Add([P("Chrome", 0, mb: 1100)]);
        smoother.Add([]);                                   // Chrome used nothing in this sample
        smoother.Add([P("Chrome", 20, gpu: 8, mb: 1200)]);
        var chrome = Assert.Single(smoother.Average());
        Assert.Equal(15, chrome.CpuPercent);               // (40 + 0 + 0 + 20) / 4
        Assert.Equal(2, chrome.GpuPercent);                 // 8 / 4
        Assert.Equal(1200, chrome.MemoryMb);                // memory: the latest, not an average

        // A spike of one sample moves the average only a little: no jumping bars.
        for (var i = 0; i < 4; i++) smoother.Add([P("Chrome", 10)]);
        smoother.Add([P("Chrome", 90)]);
        Assert.Equal(30, smoother.Average()[0].CpuPercent); // (10·3 + 90) / 4
    }

    // ---- top 5 ordering stability ----

    [Fact]
    public void Small_changes_do_not_reorder_the_list()
    {
        var order = ProgramActivity.StableTop([], new Dictionary<string, double> { ["A"] = 20, ["B"] = 18, ["C"] = 5 });
        Assert.Equal(["A", "B", "C"], order);
        // B edges past A by a little: the order stays.
        order = ProgramActivity.StableTop(order, new Dictionary<string, double> { ["A"] = 18, ["B"] = 20, ["C"] = 5 });
        Assert.Equal(["A", "B", "C"], order);
        // B is now clearly ahead: they swap.
        order = ProgramActivity.StableTop(order, new Dictionary<string, double> { ["A"] = 10, ["B"] = 30, ["C"] = 5 });
        Assert.Equal(["B", "A", "C"], order);
    }

    [Fact]
    public void A_newcomer_needs_a_real_lead_to_push_into_the_top_5()
    {
        var start = new Dictionary<string, double> { ["A"] = 30, ["B"] = 20, ["C"] = 10, ["D"] = 8, ["E"] = 6 };
        var order = ProgramActivity.StableTop([], start);
        Assert.Equal(["A", "B", "C", "D", "E"], order);

        var withF = new Dictionary<string, double>(start) { ["F"] = 6.5 };     // just above E: E keeps its place
        Assert.Equal(["A", "B", "C", "D", "E"], ProgramActivity.StableTop(order, withF));
        withF["F"] = 12;                                                        // clearly busy: F gets in, E leaves
        var next = ProgramActivity.StableTop(order, withF);
        Assert.Equal(5, next.Count);
        Assert.Contains("F", next);
        Assert.DoesNotContain("E", next);
        Assert.Equal(["A", "B"], next.Take(2));
    }

    [Fact]
    public void The_widget_refreshes_at_most_every_2_5_seconds()
    {
        var tracker = new TopAppsTracker(TipSettings.Recommended);
        Assert.True(tracker.Update(T0, [P("Chrome", 5)]));
        Assert.False(tracker.Update(T0.AddSeconds(1), [P("Chrome", 50)]));
        Assert.True(tracker.Update(T0.AddSeconds(3), [P("Chrome", 50)]));
        Assert.Equal(2, tracker.History("Chrome").Count);
    }

    // ---- levels ----

    [Theory]
    [InlineData(1, null, ProgramLevel.Light)]
    [InlineData(6, null, ProgramLevel.Medium)]
    [InlineData(30, null, ProgramLevel.Heavy)]
    [InlineData(2, 20.0, ProgramLevel.Medium)]
    [InlineData(2, 80.0, ProgramLevel.Heavy)]
    public void Levels_follow_cpu_and_gpu_share(double cpu, double? gpu, ProgramLevel expected) =>
        Assert.Equal(expected, ProgramActivity.Level(P("X", cpu, gpu), TipSettings.Recommended));

    // ---- tip rules + cooldown ----

    [Theory]
    [InlineData("Chrome", ProgramKind.Browser)]
    [InlineData("Claude Code", ProgramKind.BuildOrAi)]
    [InlineData(".NET", ProgramKind.BuildOrAi)]
    [InlineData("ffmpeg", ProgramKind.Media)]
    [InlineData("Steam", ProgramKind.Game)]
    [InlineData("Windows Update", ProgramKind.Windows)]
    [InlineData("SomeTool", ProgramKind.Unknown)]
    public void Programs_get_the_right_kind_of_tip(string name, ProgramKind kind) =>
        Assert.Equal(kind, ProgramActivity.KindOf(P(name, 1)));

    private static (TopAppsTracker Tracker, DateTimeOffset Now) Run(TopAppsTracker tracker, DateTimeOffset from, double seconds, params ProgramUsage[] programs)
    {
        var t = from;
        for (; t <= from.AddSeconds(seconds); t = t.AddSeconds(2.5)) tracker.Update(t, programs);
        return (tracker, t);
    }

    [Fact]
    public void A_tip_shows_only_after_a_minute_of_Heavy_with_its_evidence()
    {
        var tracker = new TopAppsTracker(TipSettings.Recommended);
        var (_, now) = Run(tracker, T0, 50, P("Chrome", 40));
        Assert.Empty(tracker.Tips);                       // Heavy for 50 s: not yet
        Run(tracker, now, 15, P("Chrome", 40));
        var tip = Assert.Single(tracker.Tips).Value;
        Assert.Equal("Program.Browser", tip.RuleId);
        Assert.Equal(TipSafety.SafeForAnyone, tip.Safety);
        Assert.Equal("ProgramCpu", tip.Evidence[0].Key);   // evidence first
        Assert.Equal(40, tip.Evidence[0].Args[1].Number);
        Assert.True(tip.Evidence[0].Args[2].Number >= 60);
    }

    [Fact]
    public void Light_programs_and_short_bursts_get_no_tip()
    {
        var tracker = new TopAppsTracker(TipSettings.Recommended);
        var (_, now) = Run(tracker, T0, 120, P("Chrome", 3));
        Assert.Empty(tracker.Tips);
        // 40 s heavy, 30 s quiet, 40 s heavy: the streak restarts, so still no tip.
        (_, now) = Run(tracker, now, 40, P("Claude Code", 40));
        (_, now) = Run(tracker, now, 30, P("Claude Code", 1));
        Run(tracker, now, 40, P("Claude Code", 40));
        Assert.Empty(tracker.Tips);
    }

    [Fact]
    public void The_same_tip_does_not_come_back_within_15_minutes()
    {
        var tracker = new TopAppsTracker(TipSettings.Recommended);
        var (_, now) = Run(tracker, T0, 70, P("Chrome", 40));
        Assert.Single(tracker.Tips);
        (_, now) = Run(tracker, now, 30, P("Chrome", 1));       // calms down: the tip goes away
        Assert.Empty(tracker.Tips);
        (_, now) = Run(tracker, now, 120, P("Chrome", 40));     // heavy again, 2 min later: cooldown holds
        Assert.Empty(tracker.Tips);
        (_, now) = Run(tracker, now, 30, P("Chrome", 1));
        Run(tracker, now.AddMinutes(15), 70, P("Chrome", 40)); // after the cooldown it may show again
        Assert.Single(tracker.Tips);
    }

    [Fact]
    public void An_unknown_program_needs_five_times_longer_and_counts_from_Medium()
    {
        var tracker = new TopAppsTracker(TipSettings.Recommended);
        var (_, now) = Run(tracker, T0, 120, P("SomeTool", 8));
        Assert.Empty(tracker.Tips);
        Run(tracker, now, 200, P("SomeTool", 8));
        Assert.Equal("Program.Unknown", Assert.Single(tracker.Tips).Value.RuleId);
    }

    [Fact]
    public void The_wait_before_a_tip_is_a_setting()
    {
        var tracker = new TopAppsTracker(TipSettings.Recommended with { ProgramHeavySeconds = 20 });
        Run(tracker, T0, 25, P("ffmpeg", 60));
        Assert.Equal("Program.Media", Assert.Single(tracker.Tips).Value.RuleId);
    }
}

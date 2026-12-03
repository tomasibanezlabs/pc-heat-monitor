using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;
using PcHeatMonitor.Service.Processes;

namespace PcHeatMonitor.Tests;

public class ProgramGroupingTests
{
    private static Dictionary<int, ProcessInfo> Tree(params (int Pid, int Parent, string Name)[] ps) =>
        ps.Select((p, i) => new ProcessInfo(p.Pid, p.Parent, p.Name, 1000 + i, 0)).ToDictionary(p => p.Pid);

    [Fact]
    public void Build_started_by_claude_code_is_attributed_to_claude_code()
    {
        // explorer → WindowsTerminal → pwsh (user) → node (Claude Code) → pwsh (tool) → dotnet → MSBuild
        var t = Tree((1, 0, "explorer.exe"), (2, 1, "WindowsTerminal.exe"), (3, 2, "pwsh.exe"), (4, 3, "node.exe"),
                     (5, 4, "pwsh.exe"), (6, 5, "dotnet.exe"), (7, 6, "MSBuild.exe"));
        var label = (int pid, string exe) => pid == 4 ? "Claude Code" : null;   // what the command-line check returns
        Assert.Equal((4, "Claude Code"), ProgramGrouping.RootOf(7, t, label));
        Assert.Equal((4, "Claude Code"), ProgramGrouping.RootOf(6, t, label));
        Assert.Equal((4, "Claude Code"), ProgramGrouping.RootOf(4, t, label));
    }

    [Fact]
    public void Vs_code_terminal_builds_count_for_vs_code()
    {
        var t = Tree((1, 0, "explorer.exe"), (2, 1, "Code.exe"), (3, 2, "Code.exe"), (4, 3, "powershell.exe"), (5, 4, "npm.exe"), (6, 5, "node.exe"));
        Assert.Equal("VS Code", ProgramGrouping.RootOf(6, t).Label);
    }

    [Fact]
    public void A_game_under_steam_and_a_service_child()
    {
        var t = Tree((1, 0, "explorer.exe"), (2, 1, "steam.exe"), (3, 2, "game.exe"), (10, 0, "services.exe"), (11, 10, "svchost.exe"), (12, 11, "TiWorker.exe"));
        Assert.Equal("Steam", ProgramGrouping.RootOf(3, t).Label);
        Assert.Equal("Windows Update", ProgramGrouping.RootOf(12, t).Label);
    }

    [Fact]
    public void Reused_parent_pid_does_not_adopt_unrelated_processes()
    {
        // pid 2 was reused by a process that started after its "child": stop there.
        var t = new Dictionary<int, ProcessInfo>
        {
            [2] = new(2, 0, "chrome.exe", CreateTime: 5000, 0),
            [3] = new(3, 2, "blender.exe", CreateTime: 1000, 0),
        };
        Assert.Equal("Blender", ProgramGrouping.RootOf(3, t).Label);
    }

    [Fact]
    public void Only_shells_up_to_the_terminal_means_the_shell_is_the_program()
    {
        var t = Tree((1, 0, "explorer.exe"), (2, 1, "WindowsTerminal.exe"), (3, 2, "pwsh.exe"));
        Assert.Equal("pwsh", ProgramGrouping.RootOf(3, t).Label);
    }

    [Fact]
    public void Accumulator_gives_shares_of_cpu_time_over_the_episode()
    {
        var acc = new ProgramAccumulator();
        var t0 = DateTimeOffset.UnixEpoch;
        for (var i = 0; i < 10; i++)
            acc.Add(new ProgramSample(t0.AddSeconds(i * 2), 2,
            [
                new("Claude Code", ["node.exe", "dotnet.exe"], CpuSeconds: 7, CpuPercent: 29, GpuPercent: null),
                new("Chrome", ["chrome.exe"], CpuSeconds: 3, CpuPercent: 12, GpuPercent: null),
            ]));
        var top = acc.Top();
        Assert.Equal("Claude Code", top[0].Program);
        Assert.Equal(70, top[0].CpuPercent);
        Assert.Equal(30, top[1].CpuPercent);
        Assert.Contains("dotnet.exe", top[0].Processes);
    }

    [Fact]
    public void Reads_the_real_process_list_of_this_pc()
    {
        var procs = ProcessTable.Read();
        Assert.True(procs.Count >= 20);
        var me = procs.Single(p => p.Pid == Environment.ProcessId);
        Assert.True(me.CpuTime100ns > 0);
        Assert.Contains(procs, p => p.Pid == me.ParentPid);
    }

    [Fact]
    public void Gpu_attribution_is_cheap_and_never_throws()
    {
        // "GPU Engine" counters exist on Windows 10 1709+ with a WDDM 2.x driver; if not, the monitor falls back to CPU only.
        var m = new ProcessMonitor();
        m.Sample(DateTimeOffset.UtcNow, includeGpu: true);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var s = m.Sample(DateTimeOffset.UtcNow.AddSeconds(2), includeGpu: true);
        sw.Stop();
        Assert.NotNull(s);
        Assert.True(sw.ElapsedMilliseconds < 1500, $"sample with GPU took {sw.ElapsedMilliseconds} ms");
        TestContext.Current.SendDiagnosticMessage($"Process sample incl. GPU counters: {sw.ElapsedMilliseconds} ms, {s!.Programs.Count} programs, gpu values: {s.Programs.Any(p => p.GpuPercent is not null)}");
    }

    [Fact]
    public void Process_monitor_attributes_cpu_to_a_program_on_this_pc()
    {
        var m = new ProcessMonitor();
        Assert.Null(m.Sample(DateTimeOffset.UtcNow, includeGpu: false));   // first call primes
        var until = DateTime.UtcNow.AddMilliseconds(400);
        while (DateTime.UtcNow < until) { }                               // burn some CPU in this test process
        var s = m.Sample(DateTimeOffset.UtcNow.AddSeconds(1), includeGpu: false);
        Assert.NotNull(s);
        Assert.Contains(s!.Programs, p => p.CpuSeconds > 0.1);
    }
}

public sealed class EpisodeProgramsStorageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("phm-ep-").FullName;
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [Fact]
    public void Episode_programs_survive_storage_and_old_databases_are_upgraded()
    {
        var path = Path.Combine(_dir, "h.db");
        // An "old" (task 02) database without the programs column.
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE components (id INTEGER PRIMARY KEY, key TEXT NOT NULL UNIQUE, name TEXT NOT NULL, kind TEXT NOT NULL);
                CREATE TABLE episodes (id INTEGER PRIMARY KEY, comp INTEGER NOT NULL, start INTEGER NOT NULL, end INTEGER NOT NULL,
                    peak REAL NOT NULL, peak_status INTEGER NOT NULL, throttled INTEGER NOT NULL, critical INTEGER NOT NULL);
                """;
            cmd.ExecuteNonQuery();
        }
        var now = DateTimeOffset.UtcNow;
        using var h = new HistoryStore(path);
        h.AddEpisode(new HeatEpisode("/cpu/0", "CPU", ComponentKind.Cpu, now.AddMinutes(-10), now, 91, HeatStatus.Hot, 0, 0,
            TopPrograms: [new ProgramUsage("Claude Code", ["node.exe", "dotnet.exe"], 70, null)]));
        var e = Assert.Single(h.GetEpisodes(now.AddHours(-1), now.AddHours(1)));
        Assert.Equal("Claude Code", Assert.Single(e.TopPrograms!).Program);
    }
}

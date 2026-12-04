using System.Diagnostics;
using System.Management;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.Service.Processes;

/// <summary>One program's usage over one sampling interval (memory: private working set of all its processes).</summary>
public sealed record ProgramTick(string Program, IReadOnlyList<string> Processes, double CpuSeconds, double CpuPercent, double? GpuPercent,
    double MemoryMb = 0);

/// <summary>Usage of every program over one interval (~2 s).</summary>
public sealed record ProgramSample(DateTimeOffset Time, double IntervalSeconds, IReadOnlyList<ProgramTick> Programs);

/// <summary>
/// "Who heated it up": samples per-process CPU time every call (~2 s) and, when asked, per-process GPU use
/// (Windows "GPU Engine" counters, like Task Manager), and groups both by program (<see cref="ProgramGrouping"/>).
/// Processes that live only between two samples (&lt; 2 s) are missed; anything longer is counted from its
/// first sample. Names only: command lines are read (once per program) just to recognise it, never stored.
/// </summary>
public sealed class ProcessMonitor(ILogger<ProcessMonitor>? log = null) : IDisposable
{
    private readonly Dictionary<(int Pid, long Create), long> _lastCpu = new();
    private readonly Dictionary<int, string?> _labelCache = new();   // pid → refined label (null = none)
    private Dictionary<string, CounterSample> _lastGpu = new();
    private DateTimeOffset? _lastTime;
    private PerformanceCounterCategory? _gpuCategory;
    private bool _gpuUnavailable;
    /// <summary>Processes using no CPU/GPU in an interval are still grouped when they hold at least this much memory.</summary>
    private const long MinMemoryBytes = 20L * 1024 * 1024;

    public ProgramSample? Sample(DateTimeOffset now, bool includeGpu)
    {
        List<ProcessInfo> procs;
        try { procs = ProcessTable.Read(); }
        catch (Exception ex)
        {
            log?.LogWarning(ex, "Process list unavailable");
            return null;
        }
        var byPid = new Dictionary<int, ProcessInfo>(procs.Count);
        foreach (var p in procs) byPid[p.Pid] = p;
        var gpu = includeGpu ? ReadGpuByPid() : null;

        var interval = _lastTime is { } t ? (now - t).TotalSeconds : 0;
        _lastTime = now;
        var cores = Environment.ProcessorCount;
        var current = new Dictionary<(int, long), long>(procs.Count);
        var groups = new Dictionary<string, (double Cpu, double Gpu, long Memory, Dictionary<string, double> Members)>();
        var roots = new Dictionary<int, string>();

        foreach (var p in procs)
        {
            var key = (p.Pid, p.CreateTime);
            current[key] = p.CpuTime100ns;
            if (ProgramGrouping.IsIdle(p)) continue;
            var cpuDelta = _lastCpu.TryGetValue(key, out var prev) ? Math.Max(0, p.CpuTime100ns - prev) / 1e7 : 0;
            var gpuPct = gpu?.GetValueOrDefault(p.Pid) ?? 0;
            // Idle processes still count for memory ("What's using your PC"), if they hold a noticeable amount.
            if (cpuDelta <= 0 && gpuPct <= 0 && p.PrivateBytes < MinMemoryBytes) continue;

            if (!roots.TryGetValue(p.Pid, out var label))
                roots[p.Pid] = label = ProgramGrouping.RootOf(p.Pid, byPid, Refine).Label;
            if (!groups.TryGetValue(label, out var g)) g = (0, 0, 0, new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase));
            g.Members[p.Name] = g.Members.GetValueOrDefault(p.Name) + cpuDelta + gpuPct / 100;
            groups[label] = (g.Cpu + cpuDelta, g.Gpu + gpuPct, g.Memory + p.PrivateBytes, g.Members);
        }

        // Forget processes that exited.
        _lastCpu.Clear();
        foreach (var kv in current) _lastCpu[kv.Key] = kv.Value;
        foreach (var pid in _labelCache.Keys.Where(pid => !byPid.ContainsKey(pid)).ToList()) _labelCache.Remove(pid);

        if (interval <= 0) return null;   // first call only primes the counters
        var ticks = groups
            .Select(kv => new ProgramTick(kv.Key,
                kv.Value.Members.OrderByDescending(m => m.Value).Select(m => m.Key).Take(6).ToList(),
                kv.Value.Cpu,
                Math.Round(kv.Value.Cpu / (interval * cores) * 100, 1),
                gpu is null ? null : Math.Round(Math.Min(100, kv.Value.Gpu), 1),
                Math.Round(kv.Value.Memory / 1048576.0)))
            .OrderByDescending(t => t.CpuPercent + (t.GpuPercent ?? 0))
            .ToList();
        return new ProgramSample(now, interval, ticks);
    }

    /// <summary>Recognise programs that run inside a generic host (node.exe, python.exe) from their command line.</summary>
    private string? Refine(int pid, string exe)
    {
        if (!exe.Equals("node.exe", StringComparison.OrdinalIgnoreCase) && !exe.StartsWith("python", StringComparison.OrdinalIgnoreCase)) return null;
        if (_labelCache.TryGetValue(pid, out var cached)) return cached;
        string? label = null;
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT CommandLine, CreationDate FROM Win32_Process WHERE ProcessId = {pid}");
            foreach (ManagementObject mo in searcher.Get())
            {
                var cmd = (mo["CommandLine"] as string ?? "").ToLowerInvariant();
                label = cmd switch
                {
                    _ when cmd.Contains("claude") => "Claude Code",
                    _ when cmd.Contains("comfyui") => "ComfyUI",
                    _ when cmd.Contains("stable-diffusion") || cmd.Contains("webui") => "Stable Diffusion WebUI",
                    _ when cmd.Contains("whisper") => "Whisper",
                    _ when cmd.Contains("jupyter") => "Jupyter",
                    _ when cmd.Contains("codex") => "Codex CLI",
                    _ when cmd.Contains("gemini") => "Gemini CLI",
                    _ => null,
                };
            }
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            log?.LogDebug(ex, "Command line unavailable for pid {Pid}", pid);
        }
        _labelCache[pid] = label;
        return label;
    }

    /// <summary>GPU use per process, % (busiest engine type per process, like Task Manager). Null if unavailable.</summary>
    private Dictionary<int, double>? ReadGpuByPid()
    {
        if (_gpuUnavailable) return null;
        try
        {
            _gpuCategory ??= new PerformanceCounterCategory("GPU Engine");
            var data = _gpuCategory.ReadCategory()["utilization percentage"];
            if (data is null) return null;
            var now = new Dictionary<string, CounterSample>(data.Count);
            var perPidEngine = new Dictionary<(int Pid, string Engine), double>();
            foreach (InstanceData inst in data.Values)
            {
                now[inst.InstanceName] = inst.Sample;
                if (!_lastGpu.TryGetValue(inst.InstanceName, out var prev)) continue;
                var value = CounterSample.Calculate(prev, inst.Sample);
                if (value <= 0) continue;
                // "pid_1234_luid_0x…_phys_0_eng_0_engtype_3D"
                var parts = inst.InstanceName.Split('_');
                var pidAt = Array.IndexOf(parts, "pid");
                var typeAt = Array.IndexOf(parts, "engtype");
                if (pidAt < 0 || pidAt + 1 >= parts.Length || !int.TryParse(parts[pidAt + 1], out var pid)) continue;
                var engine = typeAt >= 0 && typeAt + 1 < parts.Length ? parts[typeAt + 1] : "?";
                perPidEngine[(pid, engine)] = perPidEngine.GetValueOrDefault((pid, engine)) + value;
            }
            _lastGpu = now;
            return perPidEngine.GroupBy(kv => kv.Key.Pid).ToDictionary(g => g.Key, g => g.Max(kv => kv.Value));
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _gpuUnavailable = true;   // no "GPU Engine" counters (old driver / counters disabled): CPU only
            log?.LogInformation("GPU per-process counters unavailable: {Message}", ex.Message);
            return null;
        }
    }

    public void Dispose() { }
}

/// <summary>Accumulates program usage over a hot episode and turns it into the "who heated it up" list.</summary>
public sealed class ProgramAccumulator
{
    private readonly Dictionary<string, (double CpuSeconds, double GpuSum, int GpuSamples, Dictionary<string, double> Members)> _programs = new();
    private double _totalCpuSeconds;
    private int _samples;

    public void Add(ProgramSample s)
    {
        _samples++;
        foreach (var t in s.Programs)
        {
            if (t.CpuSeconds <= 0 && (t.GpuPercent ?? 0) <= 0) continue;   // memory only: didn't heat anything
            var cur = _programs.GetValueOrDefault(t.Program, (0, 0, 0, new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)));
            foreach (var m in t.Processes) cur.Members[m] = cur.Members.GetValueOrDefault(m) + t.CpuSeconds + (t.GpuPercent ?? 0) / 100;
            _programs[t.Program] = (cur.CpuSeconds + t.CpuSeconds, cur.GpuSum + (t.GpuPercent ?? 0), cur.GpuSamples + (t.GpuPercent is null ? 0 : 1), cur.Members);
            _totalCpuSeconds += t.CpuSeconds;
        }
    }

    /// <summary>Top programs by share of all CPU time used during the episode (and average GPU %).</summary>
    public IReadOnlyList<ProgramUsage> Top(int count = 5) => _programs
        .Select(kv => new ProgramUsage(kv.Key,
            kv.Value.Members.OrderByDescending(m => m.Value).Select(m => m.Key).Take(6).ToList(),
            _totalCpuSeconds > 0 ? Math.Round(kv.Value.CpuSeconds / _totalCpuSeconds * 100, 1) : 0,
            kv.Value.GpuSamples > 0 ? Math.Round(kv.Value.GpuSum / Math.Max(1, _samples), 1) : null))
        .OrderByDescending(p => Math.Max(p.CpuPercent, p.GpuPercent ?? 0))
        .Take(count)
        .ToList();
}

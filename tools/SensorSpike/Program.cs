// Sensor spike (task 01): lists every hardware item and sensor every second, records which of the
// sensors the app cares about exist on this PC, and measures the cost of sampling once per second.
// Usage: SensorSpike [--seconds 30] [--measure-minutes 5] [--out <file>]
// Output never contains serial numbers (LibreHardwareMonitor sensors don't expose them; we print names,
// types, values and generic ids like /amdcpu/0/temperature/2 only).

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using LibreHardwareMonitor.Hardware;
using PcHeatMonitor.Core;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Sensors;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

var seconds = IntArg("--seconds", 30);
var measureMinutes = IntArg("--measure-minutes", 0);
var outPath = StrArg("--out") ?? Path.Combine(FindRepoRoot(), "docs", "internal", "sensor-dump.txt");
Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);

var sb = new StringBuilder();
void Log(string line = "") { sb.AppendLine(line); Console.WriteLine(line); }

var lhmVersion = typeof(Computer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                 ?? typeof(Computer).Assembly.GetName().Version?.ToString();
Log($"# {AppInfo.Name} {AppInfo.Version} sensor spike");
Log($"# Date (UTC): {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}");
Log($"# OS: {Environment.OSVersion.VersionString}, 64-bit: {Environment.Is64BitOperatingSystem}");
Log($"# Elevated (administrator): {LibreHardwareMonitorProvider.IsElevated}");
Log($"# LibreHardwareMonitorLib: {lhmVersion}");
Log($"# Sampling every 1 s for {seconds} s");
Log();

var openWatch = Stopwatch.StartNew();
using var provider = new LibreHardwareMonitorProvider();
Log($"# Open() took {openWatch.ElapsedMilliseconds} ms");

Snapshot? last = null;
for (var t = 0; t < seconds; t++)
{
    var tick = Stopwatch.StartNew();
    last = provider.Sample();
    var sampleMs = tick.Elapsed.TotalMilliseconds;
    Log($"=== t={t,3}s  sample took {sampleMs:F1} ms");
    foreach (var hw in provider.RawHardware) DumpHardware(hw, "");
    var wait = 1000 - (int)tick.ElapsedMilliseconds;
    if (wait > 0) Thread.Sleep(wait);
}

Log();
Log("=== Checklist (does this PC expose it?)");
if (last is not null) Checklist(last);

if (measureMinutes > 0) Measure(measureMinutes);

File.WriteAllText(outPath, sb.ToString());
Console.WriteLine($"\nSaved to {outPath}");
return 0;

// ---------- helpers ----------

void DumpHardware(IHardware hw, string indent)
{
    Log($"{indent}[{hw.HardwareType}] {hw.Name}  ({hw.Identifier})");
    foreach (var s in hw.Sensors.OrderBy(s => s.SensorType).ThenBy(s => s.Index))
    {
        var val = s.Value is { } v ? v.ToString("F2") : "n/a";
        Log($"{indent}    {s.SensorType,-12} {s.Name,-34} {val,10}  {s.Identifier}");
    }
    foreach (var sub in hw.SubHardware) DumpHardware(sub, indent + "    ");
}

void Checklist(Snapshot s)
{
    var all = s.Components.SelectMany(c => c.Sensors.Select(x => (c, x))).ToList();
    bool HasRole(SensorRole r) => all.Any(p => p.x.Role == r && p.x.Value is not null);
    void Item(string what, bool ok, string note = "") => Log($"  [{(ok ? "x" : " ")}] {what}{(note.Length > 0 ? "  — " + note : "")}");

    Item("CPU package temp (Tctl/Tdie or Package)", HasRole(SensorRole.CpuPackageTemp));
    Item("CPU per-core temps", HasRole(SensorRole.CpuCoreTemp), "Ryzen usually has none (only Tctl/Tdie, CCD)");
    Item("CPU CCD temps", HasRole(SensorRole.CpuCcdTemp));
    Item("CPU TjMax from hardware", all.Any(p => p.x.Role == SensorRole.CpuPackageTemp && p.x.Limit?.Source == LimitSource.Hardware),
        "AMD: not exposed, default 95 °C used");
    Item("CPU hotspot", false, "not a separate sensor in LibreHardwareMonitor");
    Item("CPU per-core load", HasRole(SensorRole.CpuCoreLoad));
    Item("CPU package power", HasRole(SensorRole.CpuPackagePower));
    Item("GPU core temp", HasRole(SensorRole.GpuCoreTemp));
    Item("GPU hotspot / junction", HasRole(SensorRole.GpuHotspotTemp));
    Item("GPU memory temp", HasRole(SensorRole.GpuMemoryTemp));
    Item("GPU load", HasRole(SensorRole.GpuLoad));
    Item("GPU core clock", HasRole(SensorRole.GpuCoreClock));
    Item("GPU power", HasRole(SensorRole.GpuPower));
    Item("GPU VRAM used/total", HasRole(SensorRole.GpuVramUsed) && HasRole(SensorRole.GpuVramTotal));
    Item("GPU throttle reasons", false, "LibreHardwareMonitor doesn't expose them; infer from clock/power drop at limit");
    Item("Storage (NVMe/SSD) temps", HasRole(SensorRole.StorageTemp));
    Item("Fans (any)", all.Any(p => p.x.Kind == SensorKind.Fan && p.x.Value is not null));
    Item("Motherboard / VRM temps", HasRole(SensorRole.BoardTemp));
    Item("RAM load", HasRole(SensorRole.MemoryLoad));

    Log();
    Log("  Components found:");
    foreach (var c in s.Components)
        Log($"    {c.Kind,-12} {c.Name}  ({c.Sensors.Count} sensors, hottest {c.HottestTemperature()?.ToString("F1") ?? "n/a"} °C)");
}

void Measure(int minutes)
{
    Log();
    Log($"=== Sampling cost: 1 sample/s for {minutes} min");
    var proc = Process.GetCurrentProcess();
    var cpu0 = proc.TotalProcessorTime;
    var wall = Stopwatch.StartNew();
    var durations = new List<double>();
    long peakWs = 0;
    var end = TimeSpan.FromMinutes(minutes);
    while (wall.Elapsed < end)
    {
        var tick = Stopwatch.StartNew();
        provider.Sample();
        durations.Add(tick.Elapsed.TotalMilliseconds);
        proc.Refresh();
        peakWs = Math.Max(peakWs, proc.WorkingSet64);
        var wait = 1000 - (int)tick.ElapsedMilliseconds;
        if (wait > 0) Thread.Sleep(wait);
    }
    proc.Refresh();
    var cpuPct = (proc.TotalProcessorTime - cpu0).TotalMilliseconds / wall.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100;
    durations.Sort();
    Log($"  samples: {durations.Count}");
    Log($"  sample duration ms: median {durations[durations.Count / 2]:F1}, p95 {durations[(int)(durations.Count * 0.95)]:F1}, max {durations[^1]:F1}");
    Log($"  process CPU (of whole machine, {Environment.ProcessorCount} logical CPUs): {cpuPct:F2} %");
    Log($"  working set now {proc.WorkingSet64 / 1048576.0:F1} MB, peak {peakWs / 1048576.0:F1} MB, private {proc.PrivateMemorySize64 / 1048576.0:F1} MB");
}

int IntArg(string name, int def) { var v = StrArg(name); return v is null ? def : int.Parse(v, CultureInfo.InvariantCulture); }
string? StrArg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "global.json"))) dir = dir.Parent;
    return dir?.FullName ?? Directory.GetCurrentDirectory();
}

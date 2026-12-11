using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.App.Assistant;

/// <summary>
/// Reads blue screens (event 1001, BugCheck) and unexpected restarts (Kernel-Power 41) from Windows' System log, on
/// this PC, as the signed-in user (no admin needed; checked 2026-12-11). Read-only: only the time, the event id and
/// the stop code are kept; the dump file path and the rest of the record are never read into memory beyond the query.
/// </summary>
public static class CrashLogReader
{
    /// <summary>At most this many records (a PC crash-looping all week would otherwise read thousands).</summary>
    private const int MaxRecords = 200;

    /// <summary>Development renders only: a made-up crash log, so screenshots never show this PC's real crashes.</summary>
    internal static Func<CrashLog>? Override { get; set; }

    /// <summary>For renders: two blue screens with the same stop code and one restart without one, in the last 2 days.</summary>
    internal static CrashLog Synthetic(DateTimeOffset now) => CrashLogBuilder.Build(
    [
        new(now.AddHours(-3).AddMinutes(-12), CrashLogBuilder.KernelPowerId, CrashLogBuilder.KernelPowerProvider),
        new(now.AddHours(-3).AddMinutes(-12).AddSeconds(5), CrashLogBuilder.BugCheckId, CrashLogBuilder.BugCheckProvider, "0x0000007e (0xffffffffc0000005, 0x0)"),
        new(now.AddDays(-1).AddHours(-2), CrashLogBuilder.KernelPowerId, CrashLogBuilder.KernelPowerProvider),
        new(now.AddDays(-1).AddHours(-2).AddSeconds(5), CrashLogBuilder.BugCheckId, CrashLogBuilder.BugCheckProvider, "0x0000007e (0xffffffffc0000005, 0x0)"),
        new(now.AddDays(-2).AddHours(-5), CrashLogBuilder.KernelPowerId, CrashLogBuilder.KernelPowerProvider),
    ]);

    public static CrashLog Read(TimeSpan within)
    {
        if (Override is { } fake) return fake();
        var sw = Stopwatch.StartNew();
        try
        {
            var ms = (long)within.TotalMilliseconds;
            var xpath = $"*[System[(EventID={CrashLogBuilder.KernelPowerId} or EventID={CrashLogBuilder.BugCheckId}) and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
            using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath) { ReverseDirection = true });
            var list = new List<SystemLogRecord>();
            for (var e = reader.ReadEvent(); e is not null && list.Count < MaxRecords; e = reader.ReadEvent())
            {
                using (e)
                {
                    if (e.TimeCreated is not { } t) continue;
                    var provider = e.ProviderName ?? "";
                    string? first = null;
                    if (e.Id == CrashLogBuilder.BugCheckId && provider == CrashLogBuilder.BugCheckProvider && e.Properties.Count > 0)
                        first = e.Properties[0].Value?.ToString();
                    list.Add(new SystemLogRecord(new DateTimeOffset(t), e.Id, provider, first));
                }
            }
            var log = CrashLogBuilder.Build(list);
            Log.Info($"Assistant: read the System log ({log.Events.Count} crash(es) in {within.TotalDays:0} days, {sw.ElapsedMilliseconds} ms).");
            return log;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException)
        {
            Log.Warn($"Assistant: System log unavailable ({ex.GetType().Name}); crash questions say so.");
            return CrashLog.Unreadable;
        }
    }

    /// <summary>"Open Reliability Monitor": Windows' own crash history (perfmon /rel). Opens a Windows tool; changes nothing.</summary>
    public static void OpenReliabilityMonitor()
    {
        try { Process.Start(new ProcessStartInfo("perfmon.exe", "/rel") { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"Assistant: couldn't open Reliability Monitor ({ex.GetType().Name}).");
        }
    }
}

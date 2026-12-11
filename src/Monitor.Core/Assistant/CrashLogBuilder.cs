using System.Text.RegularExpressions;

namespace PcHeatMonitor.Core.Assistant;

/// <summary>One record read from Windows' System log: when, its event id, and its first data field (the stop code).</summary>
public sealed record SystemLogRecord(DateTimeOffset At, int EventId, string Provider, string? FirstField = null);

/// <summary>
/// Turns System-log records into crashes (task 13). Checked on Windows 10/11 as a normal user (no admin needed):
/// <list type="bullet">
/// <item>Event 1001 from <c>Microsoft-Windows-WER-SystemErrorReporting</c> ("BugCheck"): a blue screen; its first field
///   starts with the stop code ("0x0000007e (…)"). Logged a few seconds after the restart.</item>
/// <item>Event 41 from <c>Microsoft-Windows-Kernel-Power</c>: the PC restarted without shutting down cleanly. With a
///   1001 close by it's the same blue screen; alone it's a power cut, a hard freeze or a held power button (we don't
///   say which: the log doesn't).</item>
/// <item>Event 6008 from <c>EventLog</c> ("the previous shutdown was unexpected") repeats 41, so it isn't counted.</item>
/// </list>
/// Windows doesn't log USB plug/unplug where a normal user can read it by default, so crashes are never linked to USB.
/// </summary>
public static partial class CrashLogBuilder
{
    public const string BugCheckProvider = "Microsoft-Windows-WER-SystemErrorReporting";
    public const string KernelPowerProvider = "Microsoft-Windows-Kernel-Power";
    public const int BugCheckId = 1001, KernelPowerId = 41;

    /// <summary>A 41 and a 1001 this close together are one blue screen.</summary>
    public static readonly TimeSpan SameCrash = TimeSpan.FromMinutes(5);

    public static CrashLog Build(IEnumerable<SystemLogRecord> records)
    {
        var list = records.ToList();
        var blue = list.Where(r => r.EventId == BugCheckId && r.Provider == BugCheckProvider)
                       .Select(r => new CrashEvent(r.At, CrashKind.BlueScreen, StopCode(r.FirstField))).ToList();
        var restarts = list.Where(r => r.EventId == KernelPowerId && r.Provider == KernelPowerProvider)
                           .Where(r => !blue.Any(b => (b.At - r.At).Duration() <= SameCrash))
                           .Select(r => new CrashEvent(r.At, CrashKind.UnexpectedRestart));
        return new([.. blue.Concat(restarts).OrderByDescending(e => e.At)]);
    }

    /// <summary>"0x0000007e (0xffff…, …)" → "0x0000007E"; anything else → null.</summary>
    public static string? StopCode(string? field)
    {
        if (field is null) return null;
        var m = StopCodePattern().Match(field);
        return m.Success ? "0x" + m.Groups[1].Value.PadLeft(8, '0').ToUpperInvariant() : null;
    }

    /// <summary>Windows' own names for common stop codes (not translated: they are what Windows shows).</summary>
    public static string? StopCodeName(string? code) => code is null ? null : Names.GetValueOrDefault(code);

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0x0000000A"] = "IRQL_NOT_LESS_OR_EQUAL",
        ["0x00000019"] = "BAD_POOL_HEADER",
        ["0x0000001A"] = "MEMORY_MANAGEMENT",
        ["0x0000001E"] = "KMODE_EXCEPTION_NOT_HANDLED",
        ["0x0000003B"] = "SYSTEM_SERVICE_EXCEPTION",
        ["0x00000050"] = "PAGE_FAULT_IN_NONPAGED_AREA",
        ["0x0000007E"] = "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED",
        ["0x0000009F"] = "DRIVER_POWER_STATE_FAILURE",
        ["0x000000C2"] = "BAD_POOL_CALLER",
        ["0x000000D1"] = "DRIVER_IRQL_NOT_LESS_OR_EQUAL",
        ["0x000000EF"] = "CRITICAL_PROCESS_DIED",
        ["0x00000116"] = "VIDEO_TDR_FAILURE",
        ["0x00000124"] = "WHEA_UNCORRECTABLE_ERROR",
        ["0x00000133"] = "DPC_WATCHDOG_VIOLATION",
        ["0x00000139"] = "KERNEL_SECURITY_CHECK_FAILURE",
        ["0x000001CA"] = "SYNTHETIC_WATCHDOG_TIMEOUT",
    };

    [GeneratedRegex(@"^\s*0x([0-9a-fA-F]{1,8})\b")]
    private static partial Regex StopCodePattern();
}

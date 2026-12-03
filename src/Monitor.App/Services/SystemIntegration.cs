using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.App.Services;

/// <summary>Talks to Windows about the sensor service. Reads only; "Repair" asks Windows to start it (UAC).</summary>
public static class ServiceControl
{
    /// <summary>Services are listed under HKLM\SYSTEM\CurrentControlSet\Services, readable by normal users.</summary>
    public static bool IsInstalled()
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{AppInfo.ServiceName}");
        return key is not null;
    }

    /// <summary>The installed service exe (next to the app), or null in development.</summary>
    public static string? ServiceExe =>
        Path.Combine(AppContext.BaseDirectory, "PcHeatMonitor.Service.exe") is var p && File.Exists(p) && StartupRegistration.IsInstalledCopy ? p : null;

    /// <summary>History retention lives in the service's admin-only config: one UAC prompt to change it.</summary>
    public static async Task<bool> TrySetRetentionAsync(int days)
    {
        if (ServiceExe is not { } exe) return false;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, $"--set-retention-days {days}")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden });
            if (p is null) return false;
            await p.WaitForExitAsync();
            Log.Info($"Retention change to {days} days exited with {p.ExitCode}");
            return p.ExitCode == 0;
        }
        catch (Win32Exception ex)
        {
            Log.Warn($"Retention change cancelled or failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Starts the service through an elevated <c>sc.exe start</c> (one UAC prompt). Returns false if it failed or was cancelled.</summary>
    public static async Task<bool> TryStartAsync()
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), $"start {AppInfo.ServiceName}")
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            await p.WaitForExitAsync();
            // 0 = started, 1056 = already running.
            Log.Info($"Repair: sc start exited with {p.ExitCode}");
            return p.ExitCode is 0 or 1056;
        }
        catch (Win32Exception ex)
        {
            Log.Warn($"Repair cancelled or failed: {ex.Message}");
            return false;
        }
    }
}

/// <summary>
/// "Start with Windows" through HKCU\…\Run (no admin, no UAC at login). Only for an installed copy:
/// registering a development build in bin\ would leave a broken entry behind.
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PcHeatMonitor";

    public static string ExePath => Environment.ProcessPath ?? "";

    public static bool IsInstalledCopy =>
        ExePath.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase);

    public static void Remove()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public static void Apply(bool enabled)
    {
        if (!IsInstalledCopy) return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{ExePath}\" --tray");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}

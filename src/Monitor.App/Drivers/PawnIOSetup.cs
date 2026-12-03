using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.App.Drivers;

/// <summary>What the dashboard shows about the PawnIO driver (needed for CPU temperature).</summary>
public enum PawnIOState
{
    /// <summary>CPU temperature reads fine: no card.</summary>
    Installed,
    /// <summary>Not installed: offer [Install driver].</summary>
    Missing,
    /// <summary>The download/install helper is running (one UAC prompt).</summary>
    Installing,
    /// <summary>Installed but not loaded yet: "Restart to finish".</summary>
    RestartPending,
    DownloadFailed,
    HashMismatch,
    InstallFailed,
}

/// <summary>
/// Downloads the pinned PawnIO installer, checks its SHA-256 and runs it silently. Runs elevated, from the
/// installer or from the app's [Install driver] button (<c>PcHeatMonitor.exe --install-pawnio</c>); the service is
/// never involved and stays offline. The result is passed back as the process exit code.
/// Every outside dependency is injectable so each state is tested with fakes.
/// </summary>
public sealed class PawnIOSetup(HttpMessageHandler http, Func<bool> isInstalled, Func<string, int> runInstaller, Func<string> newWorkFolder)
{
    public const int ExitOk = 0;
    public const int ExitRestartRequired = 3010;   // ERROR_SUCCESS_REBOOT_REQUIRED, returned by PawnIO setup 2.2.0+ in silent mode
    public const int ExitDownloadFailed = 20;
    public const int ExitHashMismatch = 21;
    public const int ExitInstallFailed = 22;
    public const int ExitNotElevated = 23;
    public const string InstallerArguments = "-install -silent";
    private const long MaxDownloadBytes = 32 * 1024 * 1024;

    public string Url { get; init; } = AppInfo.PawnIO.Url;
    public string Sha256 { get; init; } = AppInfo.PawnIO.Sha256;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(90);

    /// <summary>The real thing: GitHub over HTTPS, the registry, a locked-down folder, the downloaded setup.</summary>
    public static PawnIOSetup CreateDefault() => new(new HttpClientHandler(), IsInstalled, RunInstaller, NewAdminOnlyFolder);

    public async Task<int> InstallAsync(CancellationToken ct = default)
    {
        if (isInstalled())
        {
            Log.Info("PawnIO is already installed; nothing to do.");
            return ExitOk;
        }

        byte[] bytes;
        try
        {
            using var client = new HttpClient(http, disposeHandler: false) { Timeout = Timeout };
            client.DefaultRequestHeaders.UserAgent.ParseAdd($"PcHeatMonitor/{AppInfo.Version}");
            using var response = await client.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxDownloadBytes) throw new HttpRequestException("Download too large");
            bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > MaxDownloadBytes) throw new HttpRequestException("Download too large");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            Log.Warn($"PawnIO download failed: {ex.GetType().Name}: {ex.Message}");
            return ExitDownloadFailed;
        }

        if (!HashMatches(SHA256.HashData(bytes), Sha256))
        {
            Log.Warn($"PawnIO download rejected: SHA-256 {Convert.ToHexStringLower(SHA256.HashData(bytes))} is not the pinned {Sha256}.");
            return ExitHashMismatch;
        }

        string folder;
        try { folder = newWorkFolder(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"PawnIO: no work folder: {ex.Message}");
            return ExitInstallFailed;
        }
        var path = Path.Combine(folder, "PawnIO_setup.exe");
        try
        {
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) fs.Write(bytes);
            // Re-check what's on disk while holding it open read-only: nobody can swap it before it runs.
            using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!HashMatches(SHA256.HashData(locked), Sha256))
            {
                Log.Warn("PawnIO: the file on disk changed after download; not running it.");
                return ExitHashMismatch;
            }
            var code = runInstaller(path);
            Log.Info($"PawnIO setup {AppInfo.PawnIO.Version} exited with {code}.");
            return code switch
            {
                ExitOk => ExitOk,
                ExitRestartRequired => ExitRestartRequired,
                _ => ExitInstallFailed,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Log.Warn($"PawnIO install failed: {ex.GetType().Name}: {ex.Message}");
            return ExitInstallFailed;
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool HashMatches(byte[] sha256, string expected) =>
        expected.Length == 64 && string.Equals(Convert.ToHexStringLower(sha256), expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>What an exit code of <c>--install-pawnio</c> means for the dashboard.</summary>
    public static PawnIOState StateFor(int exitCode) => exitCode switch
    {
        ExitOk => PawnIOState.Installed,
        ExitRestartRequired => PawnIOState.RestartPending,
        ExitDownloadFailed => PawnIOState.DownloadFailed,
        ExitHashMismatch => PawnIOState.HashMismatch,
        _ => PawnIOState.InstallFailed,
    };

    /// <summary>
    /// The card's state when nothing is running: no card while the CPU reads; "restart to finish" when PawnIO is
    /// installed but the CPU still can't be read (the driver loads after a restart); otherwise "install".
    /// </summary>
    public static PawnIOState StateFor(bool cpuTemperatureMissing, bool pawnIOInstalled) =>
        !cpuTemperatureMissing ? PawnIOState.Installed : pawnIOInstalled ? PawnIOState.RestartPending : PawnIOState.Missing;

    /// <summary>PawnIO registers itself here (the same key LibreHardwareMonitor checks).</summary>
    public const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO";

    public static bool IsInstalled()
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = hklm.OpenSubKey(UninstallKey);
            return key is not null;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static int RunInstaller(string path)
    {
        using var p = Process.Start(new ProcessStartInfo(path, InstallerArguments) { UseShellExecute = false, CreateNoWindow = true })
                      ?? throw new InvalidOperationException("PawnIO setup didn't start");
        if (!p.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            try { p.Kill(); } catch (InvalidOperationException) { }
            return -1;
        }
        return p.ExitCode;
    }

    /// <summary>A fresh folder only SYSTEM and Administrators can write to, so the checked file can't be replaced.</summary>
    private static string NewAdminOnlyFolder()
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppInfo.DataFolderName);
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "driver-setup-" + Guid.NewGuid().ToString("N"));
        if (Directory.Exists(path)) throw new IOException("Work folder already exists");
        new DirectoryInfo(path).Create(sec);
        return path;
    }

    /// <summary>Stops and starts our sensor service (if installed) so LibreHardwareMonitor re-opens with the driver.</summary>
    public static void RestartSensorService()
    {
        static int Sc(string args)
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"), args)
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true });
            if (p is null) return -1;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10_000);
            return output.Contains("STOPPED", StringComparison.Ordinal) ? 1 : p.ExitCode == 0 ? 0 : -1;
        }
        try
        {
            if (Sc($"query {AppInfo.ServiceName}") < 0) return;   // not installed (development)
            Sc($"stop {AppInfo.ServiceName}");
            for (var i = 0; i < 30 && Sc($"query {AppInfo.ServiceName}") != 1; i++) Thread.Sleep(500);
            Sc($"start {AppInfo.ServiceName}");
            Log.Info("Sensor service restarted after the PawnIO install.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            Log.Warn($"Couldn't restart the sensor service: {ex.Message}");
        }
    }

    public static bool IsElevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

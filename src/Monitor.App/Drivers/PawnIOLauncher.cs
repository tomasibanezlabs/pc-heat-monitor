using System.ComponentModel;
using System.Diagnostics;
using PcHeatMonitor.App.Services;

namespace PcHeatMonitor.App.Drivers;

/// <summary>
/// The dashboard's [Install driver]: starts <c>PcHeatMonitor.exe --install-pawnio</c> elevated (one UAC prompt)
/// and turns its exit code into the card's next state.
/// </summary>
public static class PawnIOLauncher
{
    /// <summary>Null when the user said No at the UAC prompt (the card goes back to "install").</summary>
    public static async Task<PawnIOState?> InstallAsync()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, "--install-pawnio") { UseShellExecute = true, Verb = "runas" });
            if (p is null) return PawnIOState.InstallFailed;
            await p.WaitForExitAsync();
            return PawnIOSetup.StateFor(p.ExitCode);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)   // ERROR_CANCELLED: UAC declined
        {
            Log.Info("PawnIO install: the permission prompt was declined.");
            return null;
        }
        catch (Win32Exception ex)
        {
            Log.Warn($"PawnIO install couldn't start: {ex.Message}");
            return PawnIOState.InstallFailed;
        }
    }
}

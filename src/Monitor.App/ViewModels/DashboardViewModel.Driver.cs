using PcHeatMonitor.App.Drivers;
using PcHeatMonitor.App.Localization;

namespace PcHeatMonitor.App.ViewModels;

/// <summary>
/// The calm "CPU temperature needs a small driver (PawnIO)" card (task 07; it replaces the yellow warning).
/// States: install → installing → restart to finish, or a clear failure with "try again".
/// </summary>
public sealed partial class DashboardViewModel
{
    private PawnIOState _driverState = PawnIOState.Installed;
    private PawnIOState? _lastAttempt;   // result of this session's install, until the service says otherwise

    /// <summary>For tests: whether PawnIO is registered on this PC.</summary>
    internal Func<bool> PawnIOInstalledProbe { get; set; } = PawnIOSetup.IsInstalled;

    public PawnIOState DriverState
    {
        get => _driverState;
        private set
        {
            if (!Set(ref _driverState, value)) return;
            Raise(nameof(ShowDriverCard)); Raise(nameof(DriverText)); Raise(nameof(DriverCanInstall)); Raise(nameof(DriverInstalling)); Raise(nameof(DriverFailed));
        }
    }

    public bool ShowDriverCard => DriverState != PawnIOState.Installed;
    public bool DriverCanInstall => DriverState is PawnIOState.Missing or PawnIOState.DownloadFailed or PawnIOState.HashMismatch or PawnIOState.InstallFailed;
    public bool DriverInstalling => DriverState == PawnIOState.Installing;
    public bool DriverFailed => DriverState is PawnIOState.InstallFailed;

    public string DriverText => DriverTextFor(DriverState);

    internal static string DriverTextFor(PawnIOState s) => s switch
    {
        PawnIOState.Installing => Loc.T("Driver.Installing"),
        PawnIOState.RestartPending => Loc.T("Driver.Restart"),
        PawnIOState.DownloadFailed => Loc.T("Driver.DownloadFailed"),
        PawnIOState.HashMismatch => Loc.T("Driver.HashMismatch"),
        PawnIOState.InstallFailed => Loc.T("Driver.InstallFailed"),
        _ => Loc.T("Driver.Body"),
    };

    /// <summary>Called on every service update with whether the CPU temperature is missing.</summary>
    private void UpdateDriverState(bool cpuTemperatureMissing)
    {
        if (DriverState == PawnIOState.Installing) return;
        DriverState = Resolve(PawnIOSetup.StateFor(cpuTemperatureMissing, cpuTemperatureMissing && PawnIOInstalledProbe()), _lastAttempt);
    }

    /// <summary>Once the CPU reads, or PawnIO shows up installed, the system's answer wins over this session's failure.</summary>
    internal static PawnIOState Resolve(PawnIOState fromSystem, PawnIOState? lastAttempt) =>
        fromSystem != PawnIOState.Missing || lastAttempt is null ? fromSystem : lastAttempt.Value;

    /// <summary>
    /// The card after [Install driver]: UAC declined → back to "install"; setup finished → "restart to finish"
    /// until the CPU reads (then the card goes away); a failure says what went wrong.
    /// </summary>
    internal static PawnIOState AfterInstall(PawnIOState? result) => result switch
    {
        null => PawnIOState.Missing,
        PawnIOState.Installed => PawnIOState.RestartPending,
        var r => r.Value,
    };

    /// <summary>[Install driver]: one UAC prompt, then download + hash check + silent install.</summary>
    public async Task InstallDriverAsync(Func<Task<PawnIOState?>>? install = null)
    {
        if (DriverState == PawnIOState.Installing) return;
        DriverState = PawnIOState.Installing;
        var result = await (install ?? PawnIOLauncher.InstallAsync)();
        DriverState = AfterInstall(result);
        _lastAttempt = result is null ? null : DriverState;
    }
}

using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Providers;

/// <summary>
/// The single seam between the hardware and the rest of the app. Three implementations:
/// the real LibreHardwareMonitor provider (Monitor.Sensors), <see cref="ReplayProvider"/> and
/// <see cref="SyntheticProvider"/>. Everything above this interface is testable without a hot PC.
/// Providers are strictly read-only: they never write to hardware.
/// </summary>
public interface ISensorProvider : IDisposable
{
    /// <summary>Short name for logs ("LibreHardwareMonitor", "Synthetic: ThrottlingGpu", "Replay: file.jsonl").</summary>
    string Name { get; }

    /// <summary>Reads every sensor once. Called about once per second by the sampling loop.</summary>
    Snapshot Sample();
}

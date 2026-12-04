using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Service.Processes;

namespace PcHeatMonitor.Service;

/// <summary>Samples once per second → limits → status → history/episodes. Never writes to hardware.</summary>
public sealed class SamplingWorker(
    ISensorProvider provider,
    MonitorState state,
    LimitOverrides overrides,
    bool elevated,
    ILogger<SamplingWorker> log,
    ILogger<Processes.ProcessMonitor>? processLog = null) : BackgroundService
{
    private readonly StatusEvaluator _evaluator = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        log.LogInformation("Sampling with {Provider} (elevated: {Elevated})", provider.Name, elevated);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        using var processes = new ProcessMonitor(processLog);
        var failures = 0;
        var tick = 0L;
        do
        {
            try
            {
                var snapshot = overrides.Apply(provider.Sample());
                var statuses = _evaluator.Evaluate(snapshot);
                // Programs every 2 s (enough to catch build steps that run a few seconds; cheaper than every second).
                // Synthetic sensors get synthetic programs too: demos and screenshots never show the real PC's programs.
                var programs = tick++ % 2 != 0 ? null
                    : provider is SyntheticProvider synthetic ? SyntheticPrograms.Sample(synthetic.Scenario, snapshot.Timestamp)
                    // GPU per program every time (task 09: measured ~1 ms extra per sample, ~0.005 % of the PC).
                    : processes.Sample(snapshot.Timestamp, includeGpu: true);
                state.Update(snapshot, statuses, Warnings(snapshot), programs);
                failures = 0;
            }
            catch (Exception ex)
            {
                // A failing read must never stop the service; log the first few, then stay quiet.
                if (++failures <= 3) log.LogWarning(ex, "Sample failed");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Machine-readable warnings; the app turns them into plain words.</summary>
    private IReadOnlyList<string> Warnings(Snapshot s)
    {
        var w = new List<string>();
        if (provider.Name == "LibreHardwareMonitor" && !elevated) w.Add(ServiceWarnings.NotElevated);
        var cpuTemp = s.First(ComponentKind.Cpu)?.Find(SensorRole.CpuPackageTemp);
        if (cpuTemp is not null && cpuTemp.Value is null) w.Add(ServiceWarnings.CpuTemperatureUnavailable);
        return w;
    }

    public override void Dispose()
    {
        provider.Dispose();
        base.Dispose();
    }
}

public static class ServiceWarnings
{
    /// <summary>Running without administrator rights: CPU temperatures and storage sensors are missing.</summary>
    public const string NotElevated = "NotElevated";
    /// <summary>The CPU temperature sensor exists but reads nothing: usually the PawnIO driver is missing.</summary>
    public const string CpuTemperatureUnavailable = "CpuTemperatureUnavailable";
}

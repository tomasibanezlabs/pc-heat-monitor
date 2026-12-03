using System.Security.Principal;
using PcHeatMonitor.Ipc;

namespace PcHeatMonitor.Service;

/// <summary>Hosts the read-only pipe server. The only way into the service.</summary>
public sealed class PipeHost(MonitorState state, IReadOnlyList<SecurityIdentifier> allowed, ILogger<PipeServer> log) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (allowed.Count == 0)
            log.LogWarning("No allowed users configured in service.json: only SYSTEM can connect to the pipe.");
        else
            log.LogInformation("Pipe {Pipe} open for {Count} allowed user(s)", PipeProtocol.PipeName, allowed.Count);
        var server = new PipeServer(state.Handle, PipeServer.CreateSecurity(allowed), log: log);
        return server.RunAsync(stoppingToken);
    }
}

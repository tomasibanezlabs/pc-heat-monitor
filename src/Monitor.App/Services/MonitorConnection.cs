using System.Windows.Threading;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Ipc;

namespace PcHeatMonitor.App.Services;

public enum ConnectionState { Connecting, Connected, NotRunning, NotInstalled, AccessDenied }

/// <summary>
/// Polls the service once per second on a background thread and raises <see cref="Updated"/> on the UI
/// thread. The single source of live data for the tray and the dashboard.
/// </summary>
public sealed class MonitorConnection : IDisposable
{
    private readonly PipeClient _client;
    private readonly DispatcherTimer _timer;
    private bool _busy;
    private int _failures;

    public MonitorConnection(string? pipeName = null)
    {
        // Installed copy: only talk to the real service (pipe-squatting protection). Development: any local dev service.
        _client = new PipeClient(pipeName ?? PipeProtocol.PipeName,
            verifyServer: StartupRegistration.IsInstalledCopy ? ServiceIdentity.IsOurService : null);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += async (_, _) => await PollAsync();
    }

    public ConnectionState State { get; private set; } = ConnectionState.Connecting;
    public SnapshotPayload? Latest { get; private set; }
    public event Action? Updated;

    public void Start()
    {
        _timer.Start();
        _ = PollAsync();
    }

    public async Task PollAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var response = await Task.Run(() => _client.GetSnapshotAsync());
            if (response.Ok && response.Snapshot is { } payload)
            {
                Latest = payload;
                State = ConnectionState.Connected;
                _failures = 0;
            }
            else if (State != ConnectionState.Connected)
            {
                State = ConnectionState.Connecting;   // service is up but still starting
            }
        }
        catch (ServiceUnavailableException ex)
        {
            // One missed poll (service restarting) keeps the last data; after that, say so.
            if (++_failures >= 2 || State != ConnectionState.Connected)
            {
                Latest = null;
                State = ex.Reason == ServiceUnavailableReason.AccessDenied ? ConnectionState.AccessDenied
                      : ServiceControl.IsInstalled() ? ConnectionState.NotRunning
                      : ConnectionState.NotInstalled;
            }
        }
        finally
        {
            _busy = false;
        }
        Updated?.Invoke();
    }

    public Task<PipeResponse> GetHistoryAsync(string component, HistoryRange range) => Task.Run(() => _client.GetHistoryAsync(component, range));
    public Task<PipeResponse> GetEventsAsync(int days) => Task.Run(() => _client.GetEventsAsync(days));

    /// <summary>The hottest component by status, then by temperature (what the tray shows).</summary>
    public ComponentStatus? Hottest() =>
        Latest?.Statuses.Where(s => s.Temperature is not null && s.Status != HeatStatus.Unknown)
            .OrderByDescending(s => s.Status).ThenByDescending(s => s.Temperature).FirstOrDefault();

    public void Dispose()
    {
        _timer.Stop();
        _client.Dispose();
    }
}

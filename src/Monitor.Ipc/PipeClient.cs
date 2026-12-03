using System.IO.Pipes;
using System.Text.Json;
using PcHeatMonitor.Core.History;

namespace PcHeatMonitor.Ipc;

/// <summary>
/// Client used by the (non-elevated) app. One connection, reused; reconnects on demand.
/// Throws <see cref="ServiceUnavailableException"/> when the service isn't reachable.
/// </summary>
/// <param name="verifyServer">Optional check of the process that owns the pipe (its pid): the installed app only
/// talks to the real service exe from its admin-only install folder, so a squatting process can't feed it data.</param>
public sealed class PipeClient(string pipeName = PipeProtocol.PipeName, int connectTimeoutMs = 700, Func<int, bool>? verifyServer = null) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private NamedPipeClientStream? _pipe;
    private int _nextId;

    public Task<PipeResponse> GetSnapshotAsync(CancellationToken ct = default) => SendAsync(RequestType.GetSnapshot, ct: ct);
    public Task<PipeResponse> GetHardwareInfoAsync(CancellationToken ct = default) => SendAsync(RequestType.GetHardwareInfo, ct: ct);
    public Task<PipeResponse> GetHistoryAsync(string component, HistoryRange range, CancellationToken ct = default) =>
        SendAsync(RequestType.GetHistory, component, range, ct: ct);
    public Task<PipeResponse> GetEventsAsync(int days, CancellationToken ct = default) => SendAsync(RequestType.GetEvents, days: days, ct: ct);

    public async Task<PipeResponse> SendAsync(RequestType type, string? component = null, HistoryRange? range = null,
        int? days = null, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var request = new PipeRequest(PipeProtocol.Version, Interlocked.Increment(ref _nextId) & int.MaxValue, type, component, range, days);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(request, PipeProtocol.RequestJson);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var pipe = await ConnectAsync(ct).ConfigureAwait(false);
                    await PipeProtocol.WriteFrameAsync(pipe, bytes, ct).ConfigureAwait(false);
                    var frame = await PipeProtocol.ReadFrameAsync(pipe, PipeProtocol.MaxResponseBytes, ct).ConfigureAwait(false)
                                ?? throw new IOException("service closed the connection");
                    return JsonSerializer.Deserialize<PipeResponse>(frame, PipeProtocol.ResponseJson)
                           ?? throw new IOException("empty response");
                }
                catch (Exception ex) when (ex is IOException or ProtocolException or JsonException or TimeoutException or UnauthorizedAccessException)
                {
                    Drop();
                    // A stale connection (service restarted) fails once; retry with a fresh one.
                    if (attempt >= 1 || ex is TimeoutException or UnauthorizedAccessException)
                        throw new ServiceUnavailableException(ex is UnauthorizedAccessException
                            ? ServiceUnavailableReason.AccessDenied : ServiceUnavailableReason.NotRunning, ex);
                }
            }
        }
        finally { _gate.Release(); }
    }

    private async Task<NamedPipeClientStream> ConnectAsync(CancellationToken ct)
    {
        if (_pipe is { IsConnected: true }) return _pipe;
        Drop();
        var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(connectTimeoutMs, ct).ConfigureAwait(false);
            if (verifyServer is not null)
            {
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid))
                    throw new UnauthorizedAccessException($"Couldn't identify the pipe owner (Win32 error {System.Runtime.InteropServices.Marshal.GetLastWin32Error()}).");
                if (!verifyServer((int)pid))
                    throw new UnauthorizedAccessException("The process answering on the pipe is not the PC Heat Monitor service.");
            }
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        return _pipe = pipe;
    }

    private void Drop()
    {
        _pipe?.Dispose();
        _pipe = null;
    }

    public void Dispose()
    {
        Drop();
        _gate.Dispose();
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint serverProcessId);
}

public enum ServiceUnavailableReason { NotRunning, AccessDenied }

public sealed class ServiceUnavailableException(ServiceUnavailableReason reason, Exception inner)
    : Exception($"Sensor service unavailable: {reason}", inner)
{
    public ServiceUnavailableReason Reason { get; } = reason;
}

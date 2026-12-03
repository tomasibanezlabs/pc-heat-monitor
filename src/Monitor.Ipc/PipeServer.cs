using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace PcHeatMonitor.Ipc;

/// <summary>
/// Named pipe server for the read-only protocol. Each connection: read a request frame, validate it, answer
/// it. Oversized/truncated frames close the connection; malformed or invalid requests get an error reply.
/// Idle connections are closed. The handler must be read-only and fast (it runs once per request).
/// </summary>
public sealed class PipeServer(
    Func<PipeRequest, PipeResponse> handler,
    PipeSecurity security,
    string pipeName = PipeProtocol.PipeName,
    int maxInstances = 4,
    ILogger? log = null)
{
    private readonly ILogger _log = log ?? NullLogger.Instance;

    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromSeconds(30);

    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes once the first pipe instance exists and clients can connect.</summary>
    public Task Ready => _ready.Task;

    /// <summary>Runs until cancelled, serving up to <c>maxInstances</c> clients at once.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        // The first instance is created alone; the others start once it exists (found in testing: creating
        // several instances of a brand-new pipe at the same moment made early clients get "access denied").
        var first = Task.Run(() => ListenLoopAsync(ct), ct);
        await Task.WhenAny(Ready, first).ConfigureAwait(false);
        var rest = Enumerable.Range(1, maxInstances - 1).Select(_ => Task.Run(() => ListenLoopAsync(ct), ct));
        await Task.WhenAll(rest.Append(first)).ConfigureAwait(false);
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                // The very first instance must be the first one of that name: if another process created the pipe
                // before us (squatting), fail loudly instead of sharing a name we don't own.
                var options = PipeOptions.Asynchronous | (_ready.Task.IsCompleted ? PipeOptions.None : PipeOptions.FirstPipeInstance);
                pipe = NamedPipeServerStreamAcl.Create(pipeName, PipeDirection.InOut, maxInstances,
                    PipeTransmissionMode.Byte, options, 64 * 1024, 64 * 1024, security);
                _ready.TrySetResult();
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                await ServeAsync(pipe, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Pipe connection ended with an error");
                try { await Task.Delay(200, ct).ConfigureAwait(false); } catch (OperationCanceledException) { }
            }
            finally
            {
                if (pipe is not null) await pipe.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        while (pipe.IsConnected && !ct.IsCancellationRequested)
        {
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
            idle.CancelAfter(IdleTimeout);
            byte[]? frame;
            try
            {
                frame = await PipeProtocol.ReadFrameAsync(pipe, PipeProtocol.MaxRequestBytes, idle.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return; }   // idle client
            catch (ProtocolException ex)
            {
                _log.LogWarning("Rejected request frame: {Reason}", ex.Message);
                return;   // can't resynchronise a byte stream: drop the client
            }
            if (frame is null) return;   // client closed

            var response = Handle(frame);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(response, PipeProtocol.ResponseJson);
            if (bytes.Length > PipeProtocol.MaxResponseBytes)
                bytes = JsonSerializer.SerializeToUtf8Bytes(PipeResponse.Fail(response.Id, "response too large"), PipeProtocol.ResponseJson);
            await PipeProtocol.WriteFrameAsync(pipe, bytes, ct).ConfigureAwait(false);
        }
    }

    internal PipeResponse Handle(byte[] frame)
    {
        PipeRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<PipeRequest>(frame, PipeProtocol.RequestJson);
        }
        catch (JsonException)
        {
            return PipeResponse.Fail(0, "malformed request");
        }
        if (request is null) return PipeResponse.Fail(0, "malformed request");
        if (PipeProtocol.Validate(request) is { } error) return PipeResponse.Fail(Math.Max(0, request.Id), error);
        try
        {
            return handler(request);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Request {Type} failed", request.Type);
            return PipeResponse.Fail(request.Id, "internal error");
        }
    }

    /// <summary>
    /// ACL: SYSTEM full control; the allowed users may only read/write the pipe (not create instances);
    /// network logons are denied outright. When the server runs as an ordinary user (development), that
    /// user gets full control so it can create the pipe instances.
    /// </summary>
    public static PipeSecurity CreateSecurity(IEnumerable<SecurityIdentifier> allowedUsers)
    {
        var sec = new PipeSecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        sec.AddAccessRule(new PipeAccessRule(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        using var me = WindowsIdentity.GetCurrent();
        if (me.User is { } self && self != system)
            sec.AddAccessRule(new PipeAccessRule(self, PipeAccessRights.FullControl, AccessControlType.Allow));
        foreach (var sid in allowedUsers.Distinct())
            if (sid != system && sid != me.User)
                sec.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        return sec;
    }
}

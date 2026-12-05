using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Ipc;

namespace PcHeatMonitor.Tests;

/// <summary>Integration: real named pipe server + client in this process, synthetic data.</summary>
public sealed class PipeTests : IAsyncLifetime
{
    private readonly string _name = $"PcHeatMonitor.Test.{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _server;
    private readonly PipeServer _pipe;
    private readonly SyntheticProvider _provider = new(SyntheticScenario.ThrottlingGpu);
    private readonly StatusEvaluator _evaluator = new();

    public PipeTests()
    {
        _pipe = new PipeServer(Handle, PipeServer.CreateSecurity([]), _name, maxInstances: 2)
        {
            IdleTimeout = TimeSpan.FromSeconds(2),
        };
        _server = _pipe.RunAsync(_cts.Token);
    }

    // Wait until the pipe exists: on a slow machine (CI) a client could otherwise connect before it does.
    public async ValueTask InitializeAsync() => await _pipe.Ready.WaitAsync(TimeSpan.FromSeconds(15));

    private PipeResponse Handle(PipeRequest r)
    {
        var snap = _provider.At(400);
        return r.Type switch
        {
            RequestType.GetSnapshot => new PipeResponse(1, r.Id, true, Snapshot: new SnapshotPayload(snap, _evaluator.Evaluate(snap), [],
                new ServiceInfo("0.1.0", _provider.Name, DateTimeOffset.UnixEpoch, false, []))),
            RequestType.GetHistory => new PipeResponse(1, r.Id, true, History: [new HistoryPoint(DateTimeOffset.UnixEpoch, 1, 2, 3, 4, HeatStatus.Hot)]),
            _ => new PipeResponse(1, r.Id, true),
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        try { await _server; } catch (OperationCanceledException) { }
        _cts.Dispose();
    }

    private async Task<NamedPipeClientStream> RawConnect()
    {
        var p = new NamedPipeClientStream(".", _name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await p.ConnectAsync(2000, TestContext.Current.CancellationToken);
        return p;
    }

    private static async Task<PipeResponse?> RawSend(Stream p, string json)
    {
        await PipeProtocol.WriteFrameAsync(p, Encoding.UTF8.GetBytes(json), default);
        var frame = await PipeProtocol.ReadFrameAsync(p, PipeProtocol.MaxResponseBytes, default);
        return frame is null ? null : JsonSerializer.Deserialize<PipeResponse>(frame, PipeProtocol.ResponseJson);
    }

    [Fact]
    public async Task Snapshot_round_trips_with_statuses()
    {
        using var client = new PipeClient(_name);
        var r = await client.GetSnapshotAsync(TestContext.Current.CancellationToken);
        Assert.True(r.Ok, r.Error);
        Assert.Equal(5, r.Snapshot!.Snapshot.Components.Count);
        Assert.Equal(5, r.Snapshot.Statuses.Count);
        Assert.Equal("Synthetic: ThrottlingGpu", r.Snapshot.Service.Provider);

        var h = await client.GetHistoryAsync("/synthetic/gpu/0", HistoryRange.Day, TestContext.Current.CancellationToken);
        Assert.True(h.Ok);
        Assert.Equal(HeatStatus.Hot, Assert.Single(h.History!).Worst);
    }

    [Fact]
    public async Task Connection_is_reused_for_many_requests()
    {
        using var client = new PipeClient(_name);
        for (var i = 0; i < 50; i++) Assert.True((await client.GetSnapshotAsync(TestContext.Current.CancellationToken)).Ok);
    }

    [Theory]
    [InlineData("{ not json", "malformed request")]
    [InlineData("""{"v":1,"id":1,"type":"GetSnapshot","extra":"x"}""", "malformed request")]       // unknown field
    [InlineData("""{"v":1,"id":1,"type":1}""", "malformed request")]                                 // enum by number
    [InlineData("""{"v":1,"id":1,"type":"DeleteEverything"}""", "malformed request")]
    [InlineData("""{"v":2,"id":1,"type":"GetSnapshot"}""", "unsupported protocol version 2")]
    [InlineData("""{"v":1,"id":1,"type":"GetHistory","component":"..\\..\\Windows","range":"Hour"}""", "invalid component")]
    [InlineData("""{"v":1,"id":1,"type":"GetHistory","component":"/gpu/0"}""", "invalid range")]
    [InlineData("""{"v":1,"id":1,"type":"GetEvents","days":365}""", "invalid days")]
    [InlineData("""{"v":1,"id":1,"type":"GetSnapshot","component":"/gpu/0"}""", "unexpected field")]
    public async Task Invalid_requests_get_an_error_and_the_connection_stays_usable(string json, string error)
    {
        await using var p = await RawConnect();
        var r = await RawSend(p, json);
        Assert.False(r!.Ok);
        Assert.Equal(error, r.Error);
        Assert.True((await RawSend(p, """{"v":1,"id":7,"type":"GetSnapshot"}"""))!.Ok);
    }

    [Fact]
    public async Task Oversized_frame_closes_the_connection()
    {
        await using var p = await RawConnect();
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, PipeProtocol.MaxRequestBytes + 1);
        await p.WriteAsync(header, TestContext.Current.CancellationToken);
        await p.FlushAsync(TestContext.Current.CancellationToken);
        var buf = new byte[1];
        var n = await p.ReadAsync(buf, TestContext.Current.CancellationToken);   // server hangs up
        Assert.Equal(0, n);
    }

    [Fact]
    public async Task Idle_clients_are_disconnected()
    {
        await using var p = await RawConnect();
        var buf = new byte[1];
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.Equal(0, await p.ReadAsync(buf, timeout.Token));
    }

    [Fact]
    public async Task Client_reports_service_not_running()
    {
        using var client = new PipeClient($"PcHeatMonitor.Nobody.{Guid.NewGuid():N}", connectTimeoutMs: 200);
        var ex = await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.GetSnapshotAsync(TestContext.Current.CancellationToken));
        Assert.Equal(ServiceUnavailableReason.NotRunning, ex.Reason);
    }

    [Fact]
    public async Task A_user_not_in_the_acl_cannot_connect()
    {
        // Pipe whose ACL allows only SYSTEM: this (non-SYSTEM) test user must be refused.
        var name = $"PcHeatMonitor.AclTest.{Guid.NewGuid():N}";
        var sec = new PipeSecurity();
        sec.SetAccessRuleProtection(true, false);
        sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        await using var server = NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, 0, sec);
        _ = server.WaitForConnectionAsync(TestContext.Current.CancellationToken);

        using var client = new PipeClient(name, connectTimeoutMs: 500);
        var ex = await Assert.ThrowsAsync<ServiceUnavailableException>(() => client.GetSnapshotAsync(TestContext.Current.CancellationToken));
        Assert.Equal(ServiceUnavailableReason.AccessDenied, ex.Reason);
    }

    [Fact]
    public void Production_acl_allows_only_system_the_listed_users_and_denies_network()
    {
        var user = new SecurityIdentifier("S-1-5-21-1111111111-2222222222-3333333333-1001");
        var rules = PipeServer.CreateSecurity([user]).GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
        Assert.All(rules, r => Assert.False(r.IsInherited));
        var allowed = rules.Where(r => r.AccessControlType == AccessControlType.Allow).Select(r => r.IdentityReference.Value).ToList();
        Assert.Contains("S-1-5-18", allowed);                 // SYSTEM
        Assert.Contains(user.Value, allowed);
        Assert.DoesNotContain("S-1-1-0", allowed);            // Everyone
        Assert.DoesNotContain("S-1-5-32-545", allowed);       // Users
        Assert.DoesNotContain("S-1-5-11", allowed);           // Authenticated Users
        var userRule = rules.Single(r => r.IdentityReference.Value == user.Value);
        Assert.Equal(0, (int)(userRule.PipeAccessRights & PipeAccessRights.CreateNewInstance));
        Assert.Contains(rules, r => r.AccessControlType == AccessControlType.Deny && r.IdentityReference.Value == "S-1-5-2");   // NETWORK
    }
}

using System.IO.Pipes;
using System.Reflection;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Ipc;

namespace PcHeatMonitor.Tests;

/// <summary>Security review checks (task 05) that can be automated.</summary>
public class SecurityTests
{
    private static PipeResponse Ok(PipeRequest r) => new(PipeProtocol.Version, r.Id, true);

    [Fact]
    public async Task Client_refuses_a_pipe_owned_by_an_unexpected_process()
    {
        var name = $"PcHeatMonitor.Sec.{Guid.NewGuid():N}";
        using var cts = new CancellationTokenSource();
        var server = new PipeServer(Ok, PipeServer.CreateSecurity([]), name, maxInstances: 2);
        var run = server.RunAsync(cts.Token);
        await server.Ready;

        using var trusting = new PipeClient(name);
        Assert.True((await trusting.GetSnapshotAsync(TestContext.Current.CancellationToken)).Ok);

        int? seenPid = null;
        using var strict = new PipeClient(name, verifyServer: pid => { seenPid = pid; return false; });
        var ex = await Assert.ThrowsAsync<ServiceUnavailableException>(() => strict.GetSnapshotAsync(TestContext.Current.CancellationToken));
        Assert.True(seenPid == Environment.ProcessId, $"pid seen {seenPid}; {ex.InnerException?.Message}");   // the pipe owner's pid is what gets checked
        Assert.Equal(ServiceUnavailableReason.AccessDenied, ex.Reason);

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }

    [Fact]
    public async Task A_server_cannot_take_over_a_pipe_name_that_already_exists()
    {
        // A "squatter" holds the name first; our server's first instance (FirstPipeInstance) must not join it.
        var name = $"PcHeatMonitor.Squat.{Guid.NewGuid():N}";
        await using var squatter = new NamedPipeServerStream(name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var server = new PipeServer(Ok, PipeServer.CreateSecurity([]), name, maxInstances: 2);
        var run = server.RunAsync(cts.Token);
        await Task.Delay(1000, TestContext.Current.CancellationToken);
        Assert.False(server.Ready.IsCompleted);   // never became "ready": it refused to share the name
        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }

    [Fact]
    public void Service_identity_lookup_works_without_admin()
    {
        // Not installed on the dev PC at this point → null; installed → a pid. Either way: no exception, no elevation.
        var pid = ServiceIdentity.ServicePid();
        Assert.True(pid is null or > 0);
        Assert.False(ServiceIdentity.IsOurService(Environment.ProcessId));
    }

    [Fact]
    public void Sid_hand_over_file_owner_rules()
    {
        // Regression (installed-app test): setup started elevated → the file is owned by Administrators.
        var user = new System.Security.Principal.SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var other = new System.Security.Principal.SecurityIdentifier("S-1-5-21-1-2-3-1002");
        var admins = new System.Security.Principal.SecurityIdentifier("S-1-5-32-544");
        Assert.True(PcHeatMonitor.Service.Setup.InstallCommands.SidFileOwnerAcceptable(user, user, out _));
        Assert.True(PcHeatMonitor.Service.Setup.InstallCommands.SidFileOwnerAcceptable(admins, user, out _));
        Assert.False(PcHeatMonitor.Service.Setup.InstallCommands.SidFileOwnerAcceptable(other, user, out _));   // another user planting a SID
        Assert.False(PcHeatMonitor.Service.Setup.InstallCommands.SidFileOwnerAcceptable(null, user, out _));
    }

    /// <summary>"No network in the service": none of the elevated side's assemblies may reference networking.</summary>
    [Fact]
    public void Elevated_side_has_no_networking_dependencies()
    {
        string[] elevated = ["PcHeatMonitor.Service", "Monitor.Sensors", "Monitor.Ipc", "Monitor.Core", "LibreHardwareMonitorLib"];
        string[] forbidden = ["System.Net.Http", "System.Net.Sockets", "System.Net.Requests", "System.Net.WebClient", "System.Net.HttpListener", "System.Net.WebSockets",
            // Task 11: the internet monitor lives in the tray app only. Its pings and adapter reads must never reach here.
            "System.Net.Ping", "System.Net.NetworkInformation"];
        var dir = AppContext.BaseDirectory;
        foreach (var name in elevated)
        {
            // LibreHardwareMonitorLib ships per architecture (runtimes\win-x64\lib\…): use the x64 build we publish.
            var path = File.Exists(Path.Combine(dir, name + ".dll")) ? Path.Combine(dir, name + ".dll")
                : Directory.EnumerateFiles(dir, name + ".dll", SearchOption.AllDirectories).FirstOrDefault(p => p.Contains("win-x64")) ?? "";
            Assert.True(File.Exists(path), $"{name}.dll not found next to the tests");
            var refs = AssemblyName.GetAssemblyName(path) is var an
                ? Assembly.LoadFrom(path).GetReferencedAssemblies().Select(r => r.Name!).ToList() : [];
            foreach (var f in forbidden)
            {
                // LibreHardwareMonitorLib has its own network-counter sensors (read-only interface statistics, nothing sent).
                // We switch them off (IsNetworkEnabled = false); our own elevated assemblies may not reference it at all.
                if (name == "LibreHardwareMonitorLib" && f == "System.Net.NetworkInformation") continue;
                Assert.DoesNotContain(f, refs);
            }
        }
    }
}

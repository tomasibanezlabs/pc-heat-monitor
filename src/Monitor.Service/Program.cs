using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;
using PcHeatMonitor.Core;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Ipc;
using PcHeatMonitor.Sensors;
using PcHeatMonitor.Service;

// Usage:
//   as a Windows service (installed by the installer / tools\install-service.ps1): no arguments
//   development (console, current user may connect, data in %LOCALAPPDATA%\PcHeatMonitor\dev-service):
//     PcHeatMonitor.Service --synthetic ThrottlingGpu | --replay file.jsonl | (nothing = real sensors)
//   install-time commands (called by the installer): see Setup/InstallCommands.cs
if (PcHeatMonitor.Service.Setup.InstallCommands.TryRun(args) is { } exitCode) return exitCode;

var mode = RunMode.From(args, WindowsServiceHelpers.IsWindowsService());
var config = ServiceConfig.Load(ServiceConfig.DefaultPath);
var allowed = config.AllowedSids().ToList();
if (mode.Dev)
{
    using var me = WindowsIdentity.GetCurrent();
    if (me.User is { } self && !allowed.Contains(self)) allowed.Add(self);
}

var provider = ProviderFactory.Create(args);
var info = new ServiceInfo(AppInfo.Version, provider.Name, DateTimeOffset.UtcNow, LibreHardwareMonitorProvider.IsElevated, [], config.HistoryRetentionDays);
var history = new HistoryStore(Path.Combine(mode.DataFolder, "history.db"), config.HistoryOptions());

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddWindowsService(o => o.ServiceName = AppInfo.ServiceName);
var fileLog = new FileLoggerProvider(Path.Combine(mode.DataFolder, "logs"));
builder.Logging.AddProvider(fileLog);
// Last-chance logging (task 07): an unhandled error is written to service.log before the process ends, so a
// stopped service always leaves a reason behind (Windows restarts it per the recovery settings).
AppDomain.CurrentDomain.UnhandledException += (_, e) => fileLog.Write(LogLevel.Critical, "Unhandled", "Unhandled exception", e.ExceptionObject as Exception);
TaskScheduler.UnobservedTaskException += (_, e) =>
{
    e.SetObserved();
    fileLog.Write(LogLevel.Error, "Unobserved", "Unobserved task exception", e.Exception);
};
builder.Services.AddSingleton(provider);
builder.Services.AddSingleton(new MonitorState(history, info));
builder.Services.AddSingleton(config.Overrides());
builder.Services.AddHostedService(sp => new SamplingWorker(provider, sp.GetRequiredService<MonitorState>(),
    config.Overrides(), info.Elevated, sp.GetRequiredService<ILogger<SamplingWorker>>(),
    sp.GetRequiredService<ILogger<PcHeatMonitor.Service.Processes.ProcessMonitor>>()));
// --dev-pipe (console development runs only): listen on the fixed dev name, next to an installed service.
var pipeName = !mode.AsWindowsService && args.Contains("--dev-pipe") ? PipeProtocol.DevPipeName : PipeProtocol.PipeName;
builder.Services.AddHostedService(sp => new PipeHost(sp.GetRequiredService<MonitorState>(), allowed,
    sp.GetRequiredService<ILogger<PipeServer>>(), pipeName));

var host = builder.Build();
host.Services.GetRequiredService<ILogger<Program>>().LogInformation(
    "{Name} sensor service {Version} starting ({Mode}), data in {Folder}",
    AppInfo.Name, AppInfo.Version, mode.Dev ? "development" : "Windows service", mode.DataFolder);
host.Run();
return 0;

internal static class ProviderFactory
{
    public static ISensorProvider Create(string[] args)
    {
        var i = Array.IndexOf(args, "--synthetic");
        if (i >= 0 && i + 1 < args.Length && Enum.TryParse<SyntheticScenario>(args[i + 1], true, out var scenario))
            return new SyntheticProvider(scenario);
        i = Array.IndexOf(args, "--replay");
        if (i >= 0 && i + 1 < args.Length)
            return new ReplayProvider(args[i + 1]);
        return new LibreHardwareMonitorProvider();
    }
}

public partial class Program;

using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Tests;

/// <summary>
/// The headline and the empty tips text must not claim "all good" about parts that can't be read (task 07: on the
/// test PC, before PawnIO, the dashboard said "Everything's running cool" while the CPU had no reading).
/// </summary>
[Collection("Localization")]   // switches the shared language
public class PartialSensorTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static (IReadOnlyList<ComponentStatus> Statuses, Dictionary<string, ComponentSnapshot> ById) Evaluate(params ComponentSnapshot[] parts)
    {
        var snap = new Snapshot(T0, parts);
        return (new StatusEvaluator().Evaluate(snap), parts.ToDictionary(p => p.Id));
    }

    private static ComponentSnapshot CpuNoDriver() => new("/cpu/0", "Ryzen", ComponentKind.Cpu,
    [
        new SensorReading("/cpu/0/temperature/0", "Core (Tctl/Tdie)", SensorKind.Temperature, null, SensorRole.CpuPackageTemp),
        new SensorReading("/cpu/0/load/0", "CPU Total", SensorKind.Load, 8, SensorRole.CpuTotalLoad),
    ]);

    private static ComponentSnapshot Nvme(double? t) => new("/nvme/0", "NVMe", ComponentKind.Storage,
        [new SensorReading("/nvme/0/temperature/0", "Temperature", SensorKind.Temperature, t, SensorRole.StorageTemp)]);

    private static ComponentSnapshot Gpu(double vramMb) => new("/gpu/0", "Radeon", ComponentKind.Gpu,
    [
        new SensorReading("/gpu/0/temperature/0", "GPU Core", SensorKind.Temperature, null, SensorRole.GpuCoreTemp),
        new SensorReading("/gpu/0/load/0", "D3D 3D", SensorKind.Load, 3, SensorRole.GpuLoad),
        new SensorReading("/gpu/0/smalldata/0", "GPU Memory Total", SensorKind.SmallData, vramMb, SensorRole.GpuVramTotal),
    ]);

    [Fact]
    public void Cpu_without_its_driver_counts_as_missing()
    {
        var (st, byId) = Evaluate(CpuNoDriver(), Nvme(38));
        Assert.Equal([ComponentKind.Cpu], DashboardViewModel.MissingTemperatures(st, byId.GetValueOrDefault));
    }

    [Fact]
    public void Integrated_graphics_without_a_sensor_is_not_missing_but_a_dedicated_card_is()
    {
        var (st, byId) = Evaluate(Gpu(512), Nvme(38));
        Assert.Empty(DashboardViewModel.MissingTemperatures(st, byId.GetValueOrDefault));
        (st, byId) = Evaluate(Gpu(8192), Nvme(38));
        Assert.Equal([ComponentKind.Gpu], DashboardViewModel.MissingTemperatures(st, byId.GetValueOrDefault));
    }

    [Fact]
    public void Everything_readable_means_nothing_missing()
    {
        var (st, byId) = Evaluate(Nvme(38));
        Assert.Empty(DashboardViewModel.MissingTemperatures(st, byId.GetValueOrDefault));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    public void Texts_name_the_missing_part_and_never_say_all_fine(string lang)
    {
        var before = Loc.Instance.Language;
        try
        {
            Loc.Instance.SetLanguage(lang);
            var list = DashboardViewModel.MissingList([ComponentKind.Cpu]);
            var headline = Loc.T("Summary.Partial", list);
            var tips = Loc.T("Tips.EmptyPartial", list);
            Assert.Contains("CPU", headline);
            Assert.Contains("CPU", tips);
            Assert.NotEqual(Loc.T("Summary.AllFine"), headline);
            Assert.NotEqual(Loc.T("Tips.Empty"), tips);
        }
        finally { Loc.Instance.SetLanguage(before); }
    }
}

/// <summary>Task 07, bug 8: the tray tooltip must not look "all fine" while the CPU can't be read.</summary>
[Collection("Localization")]
public class TrayMissingTests
{
    [Fact]
    public void Tray_tooltip_names_the_part_without_a_reading()
    {
        var before = Loc.Instance.Language;
        try
        {
            Loc.Instance.SetLanguage("en");
            var t0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
            var cpu = new ComponentSnapshot("/cpu/0", "Ryzen", ComponentKind.Cpu,
            [
                new SensorReading("/cpu/0/temperature/0", "Core (Tctl/Tdie)", SensorKind.Temperature, null, SensorRole.CpuPackageTemp),
                new SensorReading("/cpu/0/load/0", "CPU Total", SensorKind.Load, 8, SensorRole.CpuTotalLoad),
            ]);
            var disk = new ComponentSnapshot("/nvme/0", "NVMe", ComponentKind.Storage,
                [new SensorReading("/nvme/0/temperature/0", "Temperature", SensorKind.Temperature, 38, SensorRole.StorageTemp)]);
            PcHeatMonitor.Ipc.SnapshotPayload Payload(params ComponentSnapshot[] parts)
            {
                var snap = new Snapshot(t0, parts);
                return new(snap, new StatusEvaluator().Evaluate(snap), [], new PcHeatMonitor.Ipc.ServiceInfo("x", "test", t0, true, []), []);
            }
            Assert.Equal("CPU · No reading", PcHeatMonitor.App.Tray.TrayController.TrayMissingLine(Payload(cpu, disk)));
            Assert.Null(PcHeatMonitor.App.Tray.TrayController.TrayMissingLine(Payload(disk)));
        }
        finally { Loc.Instance.SetLanguage(before); }
    }
}

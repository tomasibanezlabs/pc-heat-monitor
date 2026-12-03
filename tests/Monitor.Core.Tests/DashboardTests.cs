using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Tests;

/// <summary>Which components get a dashboard card. Cases seen on the test PC through the real provider (unelevated).</summary>
public class DashboardTests
{
    private static ComponentSnapshot C(string id, ComponentKind kind, params SensorReading[] sensors) => new(id, id, kind, sensors);

    [Fact]
    public void Motherboard_without_any_reading_is_hidden()
    {
        Assert.False(DashboardViewModel.ShowAsCard(C("/motherboard", ComponentKind.Motherboard)));
        Assert.False(DashboardViewModel.ShowAsCard(C("/lpc/nct6798d", ComponentKind.Motherboard,
            new SensorReading("/lpc/0/temperature/0", "System", SensorKind.Temperature, null, SensorRole.BoardTemp))));
    }

    [Fact]
    public void Page_file_is_not_a_second_memory_card()
    {
        Assert.False(DashboardViewModel.ShowAsCard(C("/vram", ComponentKind.Memory,
            new SensorReading("/vram/load/1", "Memory", SensorKind.Load, 63.7, SensorRole.VirtualMemoryLoad))));
        Assert.True(DashboardViewModel.ShowAsCard(C("/ram", ComponentKind.Memory,
            new SensorReading("/ram/load/0", "Memory", SensorKind.Load, 56.9, SensorRole.MemoryLoad))));
    }

    [Fact]
    public void Cpu_with_load_but_no_temperature_still_shows()
    {
        Assert.True(DashboardViewModel.ShowAsCard(C("/amdcpu/0", ComponentKind.Cpu,
            new SensorReading("/amdcpu/0/temperature/2", "Core (Tctl/Tdie)", SensorKind.Temperature, null, SensorRole.CpuPackageTemp),
            new SensorReading("/amdcpu/0/load/0", "CPU Total", SensorKind.Load, 3.9, SensorRole.CpuTotalLoad))));
        Assert.False(DashboardViewModel.ShowAsCard(null));
    }
}

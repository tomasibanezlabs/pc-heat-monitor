using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Sensors;

namespace PcHeatMonitor.Tests;

/// <summary>Sensor names as LibreHardwareMonitorLib 0.9.6 reports them (seen on the AMD test PC and in the LHM source).</summary>
public class RoleMappingTests
{
    [Theory]
    // AMD Ryzen (test PC: Ryzen 5 5600GT)
    [InlineData(ComponentKind.Cpu, SensorKind.Temperature, "Core (Tctl/Tdie)", SensorRole.CpuPackageTemp)]
    [InlineData(ComponentKind.Cpu, SensorKind.Temperature, "CCD1 (Tdie)", SensorRole.CpuCcdTemp)]
    [InlineData(ComponentKind.Cpu, SensorKind.Load, "CPU Total", SensorRole.CpuTotalLoad)]
    [InlineData(ComponentKind.Cpu, SensorKind.Load, "CPU Core #3", SensorRole.CpuCoreLoad)]
    [InlineData(ComponentKind.Cpu, SensorKind.Clock, "Core #3", SensorRole.CpuCoreClock)]
    [InlineData(ComponentKind.Cpu, SensorKind.Clock, "Core #3 (Effective)", SensorRole.None)]
    [InlineData(ComponentKind.Cpu, SensorKind.Power, "Package", SensorRole.CpuPackagePower)]
    [InlineData(ComponentKind.Cpu, SensorKind.Power, "Core #1 (SMU)", SensorRole.None)]
    // Intel
    [InlineData(ComponentKind.Cpu, SensorKind.Temperature, "CPU Package", SensorRole.CpuPackageTemp)]
    [InlineData(ComponentKind.Cpu, SensorKind.Temperature, "CPU Core #2", SensorRole.CpuCoreTemp)]
    [InlineData(ComponentKind.Cpu, SensorKind.Temperature, "CPU Core #2 Distance to TjMax", SensorRole.None)]
    // GPUs
    [InlineData(ComponentKind.Gpu, SensorKind.Temperature, "GPU Core", SensorRole.GpuCoreTemp)]
    [InlineData(ComponentKind.Gpu, SensorKind.Temperature, "GPU Hot Spot", SensorRole.GpuHotspotTemp)]
    [InlineData(ComponentKind.Gpu, SensorKind.Temperature, "GPU Memory", SensorRole.GpuMemoryTemp)]
    [InlineData(ComponentKind.Gpu, SensorKind.Load, "GPU Core", SensorRole.GpuLoad)]
    [InlineData(ComponentKind.Gpu, SensorKind.Load, "D3D 3D", SensorRole.None)]
    [InlineData(ComponentKind.Gpu, SensorKind.SmallData, "GPU Memory Used", SensorRole.GpuVramUsed)]
    [InlineData(ComponentKind.Gpu, SensorKind.SmallData, "GPU Memory Total", SensorRole.GpuVramTotal)]
    [InlineData(ComponentKind.Gpu, SensorKind.SmallData, "D3D Shared Memory Used", SensorRole.None)]
    // Storage, memory
    [InlineData(ComponentKind.Storage, SensorKind.Temperature, "Composite Temperature", SensorRole.StorageTemp)]
    [InlineData(ComponentKind.Storage, SensorKind.Temperature, "Warning Composite Temperature", SensorRole.None)]
    [InlineData(ComponentKind.Memory, SensorKind.Load, "Memory", SensorRole.MemoryLoad)]
    public void Maps_vendor_names_to_roles(ComponentKind kind, SensorKind sk, string name, SensorRole expected) =>
        Assert.Equal(expected, RoleMapping.Role(kind, sk, name));

    [Fact]
    public void Virtual_memory_is_not_mistaken_for_ram()
    {
        Assert.Equal(SensorRole.VirtualMemoryLoad, RoleMapping.Role(ComponentKind.Memory, SensorKind.Load, "Memory", "/vram"));
        Assert.Equal(SensorRole.None, RoleMapping.Role(ComponentKind.Memory, SensorKind.Data, "Memory Used", "/vram"));
        Assert.Equal(SensorRole.MemoryLoad, RoleMapping.Role(ComponentKind.Memory, SensorKind.Load, "Memory", "/ram"));
    }

    [Fact]
    public void Hardware_tjmax_wins_over_the_default()
    {
        Assert.Equal(new SensorLimit(100, null, LimitSource.Hardware), RoleMapping.Limit(SensorRole.CpuPackageTemp, 100));
        Assert.Equal(LimitSource.Default, RoleMapping.Limit(SensorRole.CpuPackageTemp, null)!.Source);
        Assert.Null(RoleMapping.Limit(SensorRole.CpuTotalLoad, null));
    }
}

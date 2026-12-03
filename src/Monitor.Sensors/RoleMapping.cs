using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Sensors;

/// <summary>
/// Maps LibreHardwareMonitor sensor names to <see cref="SensorRole"/>s and assigns temperature limits.
/// Names come from LibreHardwareMonitorLib 0.9.6 (verify again when upgrading the library).
/// </summary>
internal static class RoleMapping
{
    public static SensorRole Role(ComponentKind kind, SensorKind sk, string name, string hardwareId = "")
    {
        bool Has(string x) => name.Contains(x, StringComparison.OrdinalIgnoreCase);

        // LHM 0.9.6 reports the page file as a separate "Virtual Memory" item (/vram) whose sensors are
        // also called "Memory": keep it apart from physical RAM.
        if (kind == ComponentKind.Memory && hardwareId.StartsWith("/vram", StringComparison.OrdinalIgnoreCase))
            return sk == SensorKind.Load ? SensorRole.VirtualMemoryLoad : SensorRole.None;

        return (kind, sk) switch
        {
            // CPU. AMD Ryzen: "Core (Tctl/Tdie)" (package), "CCD1 (Tdie)"; Intel: "CPU Package", "CPU Core #1".
            (ComponentKind.Cpu, SensorKind.Temperature) when Has("Tctl") || Has("Package") => SensorRole.CpuPackageTemp,
            (ComponentKind.Cpu, SensorKind.Temperature) when Has("CCD") => SensorRole.CpuCcdTemp,
            (ComponentKind.Cpu, SensorKind.Temperature) when Has("Core #") && !Has("Distance") => SensorRole.CpuCoreTemp,
            (ComponentKind.Cpu, SensorKind.Load) when Has("Total") => SensorRole.CpuTotalLoad,
            (ComponentKind.Cpu, SensorKind.Load) when Has("Core #") => SensorRole.CpuCoreLoad,
            (ComponentKind.Cpu, SensorKind.Clock) when Has("Core #") && !Has("Effective") => SensorRole.CpuCoreClock,
            (ComponentKind.Cpu, SensorKind.Power) when Has("Package") => SensorRole.CpuPackagePower,

            // GPU. AMD: "GPU Hot Spot" (junction), NVIDIA: "GPU Hot Spot"; both "GPU Core", "GPU Memory".
            (ComponentKind.Gpu, SensorKind.Temperature) when Has("Hot Spot") || Has("Hotspot") || Has("Junction") => SensorRole.GpuHotspotTemp,
            (ComponentKind.Gpu, SensorKind.Temperature) when Has("Memory") => SensorRole.GpuMemoryTemp,
            (ComponentKind.Gpu, SensorKind.Temperature) when Has("Core") || name.Equals("GPU", StringComparison.OrdinalIgnoreCase) => SensorRole.GpuCoreTemp,
            (ComponentKind.Gpu, SensorKind.Load) when Has("GPU Core") => SensorRole.GpuLoad,
            (ComponentKind.Gpu, SensorKind.Clock) when Has("Core") => SensorRole.GpuCoreClock,
            (ComponentKind.Gpu, SensorKind.Clock) when Has("Memory") => SensorRole.GpuMemoryClock,
            (ComponentKind.Gpu, SensorKind.Power) when Has("Package") || Has("GPU Core") || Has("GPU Power") => SensorRole.GpuPower,
            (ComponentKind.Gpu, SensorKind.Fan) => SensorRole.GpuFan,
            (ComponentKind.Gpu, SensorKind.SmallData) when Has("Memory Used") && !Has("Shared") => SensorRole.GpuVramUsed,
            (ComponentKind.Gpu, SensorKind.SmallData) when Has("Memory Total") && !Has("Shared") => SensorRole.GpuVramTotal,

            // Storage. NVMe: "Composite Temperature" / "Temperature"; SATA: "Temperature".
            (ComponentKind.Storage, SensorKind.Temperature) when !Has("Warning") && !Has("Critical") => SensorRole.StorageTemp,
            (ComponentKind.Storage, SensorKind.Load) when Has("Total Activity") => SensorRole.StorageActivity,

            // Memory.
            (ComponentKind.Memory, SensorKind.Load) when !Has("Virtual") => SensorRole.MemoryLoad,
            (ComponentKind.Memory, SensorKind.Data) when Has("Memory Used") && !Has("Virtual") => SensorRole.MemoryUsed,
            (ComponentKind.Memory, SensorKind.Data) when Has("Memory Available") && !Has("Virtual") => SensorRole.MemoryAvailable,

            // Motherboard / Super I/O.
            (ComponentKind.Motherboard, SensorKind.Temperature) => SensorRole.BoardTemp,
            (ComponentKind.Motherboard, SensorKind.Fan) => SensorRole.CaseFan,

            _ => SensorRole.None,
        };
    }

    /// <summary>
    /// Limits: the hardware's own value when the library exposes it, otherwise a documented default
    /// (marked <see cref="LimitSource.Default"/>; task 02 makes defaults configurable).
    /// </summary>
    public static SensorLimit? Limit(SensorRole role, double? tjMaxFromHardware) => role switch
    {
        // Intel exposes TjMax. AMD Ryzen doesn't through LHM: 95 °C is AMD's published Tjmax for
        // Ryzen 5000G / 7000 / 9000 desktop parts (some 5000X parts are 90 °C). Source: amd.com product specs.
        SensorRole.CpuPackageTemp or SensorRole.CpuCoreTemp or SensorRole.CpuCcdTemp =>
            tjMaxFromHardware is { } tj ? new SensorLimit(tj, null, LimitSource.Hardware) : new SensorLimit(95, null, LimitSource.Default),
        // GPU edge/core: typical slowdown ~90 °C (NVIDIA reports it via NVAPI; LHM doesn't expose it yet).
        SensorRole.GpuCoreTemp => new SensorLimit(90, 95, LimitSource.Default),
        // AMD junction / hotspot max is 110 °C (AMD statement for RX 5700 and later).
        SensorRole.GpuHotspotTemp => new SensorLimit(110, null, LimitSource.Default),
        // GDDR6 rated around 95–105 °C depending on vendor.
        SensorRole.GpuMemoryTemp => new SensorLimit(100, null, LimitSource.Default),
        // NVMe typical warning/critical composite temperature (SMART WCTEMP/CCTEMP); real values in task 02.
        SensorRole.StorageTemp => new SensorLimit(70, 80, LimitSource.Default),
        _ => null,
    };
}

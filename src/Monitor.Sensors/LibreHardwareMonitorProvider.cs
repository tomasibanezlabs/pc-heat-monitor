using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;

namespace PcHeatMonitor.Sensors;

/// <summary>
/// Real sensors through LibreHardwareMonitorLib. Needs administrator rights (and the PawnIO driver
/// installed) for CPU temperatures; GPU and some storage sensors work without them.
/// Strictly read-only: only <c>IHardware.Update()</c> and sensor reads are used, nothing is ever set.
/// </summary>
public sealed class LibreHardwareMonitorProvider : ISensorProvider
{
    private readonly Computer _computer;
    private readonly object _lock = new();

    public LibreHardwareMonitorProvider()
    {
        _computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
            IsStorageEnabled = true,
            // Not needed for a heat monitor; fewer devices probed = cheaper and fewer surprises.
            IsControllerEnabled = false,
            IsNetworkEnabled = false,
            IsPsuEnabled = false,
            IsBatteryEnabled = false,
        };
        _computer.Open();
    }

    public string Name => "LibreHardwareMonitor";

    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>The raw library objects, for the diagnostic spike tool only.</summary>
    public IList<IHardware> RawHardware => _computer.Hardware;

    public Snapshot Sample()
    {
        lock (_lock)
        {
            var components = new List<ComponentSnapshot>();
            foreach (var hw in _computer.Hardware)
            {
                hw.Update();
                foreach (var sub in hw.SubHardware) sub.Update();

                var kind = MapKind(hw.HardwareType);
                var sensors = new List<SensorReading>();
                var hwId = hw.Identifier.ToString();
                foreach (var s in hw.Sensors) sensors.Add(Map(s, kind, hwId));
                foreach (var sub in hw.SubHardware)
                    foreach (var s in sub.Sensors) sensors.Add(Map(s, kind, hwId));

                components.Add(new ComponentSnapshot(hw.Identifier.ToString(), hw.Name, kind, sensors));
            }
            return new Snapshot(DateTimeOffset.UtcNow, components);
        }
    }

    public void Dispose()
    {
        lock (_lock) _computer.Close();
    }

    // ---------- mapping (the one place that knows vendor sensor names) ----------

    internal static ComponentKind MapKind(HardwareType t) => t switch
    {
        HardwareType.Cpu => ComponentKind.Cpu,
        HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel => ComponentKind.Gpu,
        HardwareType.Storage => ComponentKind.Storage,
        HardwareType.Memory => ComponentKind.Memory,
        HardwareType.Motherboard or HardwareType.SuperIO or HardwareType.EmbeddedController => ComponentKind.Motherboard,
        _ => ComponentKind.Other,
    };

    internal static SensorKind MapSensorKind(SensorType t) => t switch
    {
        SensorType.Temperature => SensorKind.Temperature,
        SensorType.Load => SensorKind.Load,
        SensorType.Clock => SensorKind.Clock,
        SensorType.Power => SensorKind.Power,
        SensorType.Fan => SensorKind.Fan,
        SensorType.Voltage => SensorKind.Voltage,
        SensorType.Data => SensorKind.Data,          // GB
        SensorType.SmallData => SensorKind.SmallData, // MB
        SensorType.Throughput => SensorKind.Throughput,
        SensorType.Control => SensorKind.Control,
        _ => SensorKind.Other,
    };

    private static SensorReading Map(ISensor s, ComponentKind kind, string hardwareId)
    {
        var sk = MapSensorKind(s.SensorType);
        var value = s.Value is { } v && float.IsFinite(v) ? Math.Round((double)v, 2) : (double?)null;
        // Without the driver (not elevated / PawnIO missing) LHM reports CPU temperature and power as 0.
        // No real component sits at 0 °C or 0 W while the PC runs, so treat it as "no reading".
        if (value is <= 0 && sk is SensorKind.Temperature || value is <= 0 && sk is SensorKind.Power && kind == ComponentKind.Cpu)
            value = null;
        var role = RoleMapping.Role(kind, sk, s.Name, hardwareId);
        var limit = RoleMapping.Limit(role, TjMaxParameter(s));
        return new SensorReading(s.Identifier.ToString(), s.Name, sk, value, role, limit);
    }

    /// <summary>Intel CPUs expose TjMax as a sensor parameter; AMD CPUs don't (see RoleMapping).</summary>
    private static double? TjMaxParameter(ISensor s)
    {
        foreach (var p in s.Parameters)
            if (p.Name.Contains("TjMax", StringComparison.OrdinalIgnoreCase) && p.Value > 0) return p.Value;
        return null;
    }
}

using System.Runtime.InteropServices;
using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.App.Assistant;

/// <summary>
/// Desktop or laptop, from whether Windows reports a system battery (task 13: upgrade advice said "most laptops can't
/// take one" on desktops). One local call, read once; nothing is changed or sent.
/// </summary>
public static class FormFactorProbe
{
    private static readonly Lazy<FormFactor> Value = new(Read);

    public static FormFactor Current => Value.Value;

    /// <summary>SYSTEM_POWER_STATUS.BatteryFlag: 128 = no system battery, 255 = unknown.</summary>
    internal static FormFactor FromBatteryFlag(byte flag) => flag switch
    {
        255 => FormFactor.Unknown,
        _ when (flag & 128) != 0 => FormFactor.Desktop,
        _ => FormFactor.Laptop,
    };

    private static FormFactor Read()
    {
        try { return GetSystemPowerStatus(out var s) ? FromBatteryFlag(s.BatteryFlag) : FormFactor.Unknown; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return FormFactor.Unknown; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}

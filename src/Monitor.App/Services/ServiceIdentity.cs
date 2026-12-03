using System.Runtime.InteropServices;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.App.Services;

/// <summary>
/// Is the process answering on the pipe really our service? Asks the Service Control Manager for the process id
/// of the service named "PcHeatMonitor" (only an administrator can register a service under that name) and
/// compares it with the pipe owner. A normal user may query service status, so this works without elevation.
/// </summary>
public static class ServiceIdentity
{
    public static bool IsOurService(int pid) => ServicePid() is { } p && p == pid;

    public static int? ServicePid()
    {
        var scm = OpenSCManager(null, null, SC_MANAGER_CONNECT);
        if (scm == IntPtr.Zero) return null;
        try
        {
            var svc = OpenService(scm, AppInfo.ServiceName, SERVICE_QUERY_STATUS);
            if (svc == IntPtr.Zero) return null;
            try
            {
                var buf = new byte[Marshal.SizeOf<SERVICE_STATUS_PROCESS>()];
                if (!QueryServiceStatusEx(svc, SC_STATUS_PROCESS_INFO, buf, buf.Length, out _)) return null;
                var status = MemoryMarshal.Read<SERVICE_STATUS_PROCESS>(buf);
                return status.dwProcessId == 0 ? null : (int)status.dwProcessId;
            }
            finally { CloseServiceHandle(svc); }
        }
        finally { CloseServiceHandle(scm); }
    }

    private const uint SC_MANAGER_CONNECT = 0x0001;
    private const uint SERVICE_QUERY_STATUS = 0x0004;
    private const int SC_STATUS_PROCESS_INFO = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct SERVICE_STATUS_PROCESS
    {
        public uint dwServiceType, dwCurrentState, dwControlsAccepted, dwWin32ExitCode, dwServiceSpecificExitCode,
            dwCheckPoint, dwWaitHint, dwProcessId, dwServiceFlags;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenService(IntPtr scm, string name, uint access);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool QueryServiceStatusEx(IntPtr service, int infoLevel, byte[] buffer, int size, out int needed);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr handle);
}

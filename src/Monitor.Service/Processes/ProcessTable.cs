using System.Runtime.InteropServices;

namespace PcHeatMonitor.Service.Processes;

/// <summary>One process as Windows reports it: id, parent, exe name, start time, total CPU time and private memory
/// ("private working set", what Task Manager's Memory column shows).</summary>
public readonly record struct ProcessInfo(int Pid, int ParentPid, string Name, long CreateTime, long CpuTime100ns, long PrivateBytes = 0);

/// <summary>
/// Reads every process in one call (NtQuerySystemInformation / SystemProcessInformation): no handle per process,
/// works for system processes too, cheap enough to run every 2 s. Read-only.
/// </summary>
public static class ProcessTable
{
    private const int SystemProcessInformation = 5;
    private const uint StatusInfoLengthMismatch = 0xC0000004;
    private static byte[] _buffer = new byte[1024 * 1024];

    public static List<ProcessInfo> Read()
    {
        while (true)
        {
            var status = NtQuerySystemInformation(SystemProcessInformation, _buffer, _buffer.Length, out var needed);
            if (status == StatusInfoLengthMismatch)
            {
                _buffer = new byte[Math.Max(needed + 64 * 1024, _buffer.Length * 2)];
                continue;
            }
            if (status != 0) throw new InvalidOperationException($"NtQuerySystemInformation failed: 0x{status:X8}");
            return Parse(_buffer);
        }
    }

    /// <summary>
    /// SYSTEM_PROCESS_INFORMATION (x64 layout): NextEntryOffset @0, WorkingSetPrivateSize @0x08, CreateTime @0x20, UserTime @0x28,
    /// KernelTime @0x30, ImageName (UNICODE_STRING: Length @0x38, Buffer @0x40), UniqueProcessId @0x50,
    /// InheritedFromUniqueProcessId @0x58.
    /// </summary>
    private static List<ProcessInfo> Parse(byte[] buf)
    {
        var list = new List<ProcessInfo>(400);
        var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
        try
        {
            var basePtr = handle.AddrOfPinnedObject();
            var offset = 0;
            while (true)
            {
                var p = basePtr + offset;
                var next = Marshal.ReadInt32(p);
                var privateBytes = Marshal.ReadInt64(p, 0x08);
                var create = Marshal.ReadInt64(p, 0x20);
                var user = Marshal.ReadInt64(p, 0x28);
                var kernel = Marshal.ReadInt64(p, 0x30);
                var nameLen = Marshal.ReadInt16(p, 0x38);
                var namePtr = Marshal.ReadIntPtr(p, 0x40);
                var pid = (int)Marshal.ReadIntPtr(p, 0x50);
                var parent = (int)Marshal.ReadIntPtr(p, 0x58);
                var name = namePtr == IntPtr.Zero ? (pid == 0 ? "Idle" : "System") : Marshal.PtrToStringUni(namePtr, nameLen / 2);
                list.Add(new ProcessInfo(pid, parent, name, create, user + kernel, Math.Max(0, privateBytes)));
                if (next == 0) break;
                offset += next;
            }
        }
        finally { handle.Free(); }
        return list;
    }

    [DllImport("ntdll.dll")]
    private static extern uint NtQuerySystemInformation(int infoClass, byte[] info, int length, out int returnLength);
}

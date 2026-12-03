using System.Diagnostics;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace PcHeatMonitor.App.Services;

/// <summary>
/// A tray app should be small in the background (target &lt; 100 MB with the service). After the dashboard
/// closes or a tray-only start, collect garbage (compacting the large-object heap) and let Windows page out
/// what isn't in use. Runs a few seconds later, once, so it never competes with the UI.
/// </summary>
public static class MemoryTrim
{
    private static DispatcherTimer? _pending;

    public static void Soon(Dispatcher dispatcher)
    {
        _pending?.Stop();
        _pending = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.ApplicationIdle, (_, _) =>
        {
            _pending?.Stop();
            _pending = null;
            Now();
        }, dispatcher);
        _pending.Start();
    }

    public static void Now()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        using var me = Process.GetCurrentProcess();
        var before = me.WorkingSet64;   // read now: Process caches the value on first access
        // -1, -1: "trim the working set"; pages come back on demand if they're needed again.
        SetProcessWorkingSetSize(me.Handle, -1, -1);
        me.Refresh();
        Log.Info($"Memory trimmed: working set {before / 1048576} MB → {me.WorkingSet64 / 1048576} MB, managed heap {GC.GetTotalMemory(false) / 1048576} MB");
    }

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, nint min, nint max);
}

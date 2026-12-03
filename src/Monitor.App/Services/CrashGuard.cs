using System.Windows;
using System.Windows.Threading;

namespace PcHeatMonitor.App.Services;

/// <summary>
/// Unhandled exceptions: logged (scrubbed of personal data by <see cref="Log"/>), and the user sees a calm
/// "Something went wrong · Open logs folder" once per session. UI-thread errors are survived; errors on other
/// threads are logged before the process ends.
/// </summary>
public static class CrashGuard
{
    private static int _shown;

    public static void Install(Application app)
    {
        app.DispatcherUnhandledException += (_, e) =>
        {
            e.Handled = true;
            Report("UI", e.Exception);
            ShowOnce(app.Dispatcher);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Report("fatal", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            e.SetObserved();
            Report("task", e.Exception);
        };
    }

    internal static string Describe(string where, Exception? ex) =>
        $"Unhandled ({where}): {ex?.GetType().FullName}: {ex?.Message}{Environment.NewLine}{ex?.StackTrace}";

    private static void Report(string where, Exception? ex) => Log.Warn(Describe(where, ex));

    private static void ShowOnce(Dispatcher dispatcher)
    {
        if (Interlocked.Exchange(ref _shown, 1) == 1) return;
        dispatcher.BeginInvoke(() =>
        {
            try { new CrashWindow().Show(); }
            catch (Exception ex) { Log.Warn($"Crash window failed: {ex.GetType().Name}"); }
        });
    }
}

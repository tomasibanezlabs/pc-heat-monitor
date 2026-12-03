using Microsoft.Toolkit.Uwp.Notifications;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core.Alerts;

namespace PcHeatMonitor.App.Alerts;

/// <summary>
/// Windows toast notifications (Community Toolkit compat API: works for unpackaged desktop apps; Windows
/// registers the app's notification identity under HKCU on first use). Windows itself applies Focus assist /
/// Do not disturb: toasts then go silently to the notification centre.
/// Buttons: "Show me" (opens the dashboard on that part) and "Snooze 1 h" (pauses non-critical alerts).
/// </summary>
public sealed class ToastNotifier
{
    public event Action<Guid, string?>? ShowRequested;
    public event Action<Guid>? SnoozeRequested;

    public ToastNotifier()
    {
        // Raised on a background thread, also when Windows started us because a toast was clicked.
        ToastNotificationManagerCompat.OnActivated += e =>
        {
            var args = ToastArguments.Parse(e.Argument);
            Guid.TryParse(args.TryGetValue("alert", out var idText) ? idText : "", out var id);
            var action = args.TryGetValue("action", out var a) ? a : "show";
            var component = args.TryGetValue("component", out var c) ? c : null;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (action == "snooze") SnoozeRequested?.Invoke(id);
                else ShowRequested?.Invoke(id, component);
            });
        };
    }

    public static bool StartedFromToast => ToastNotificationManagerCompat.WasCurrentProcessToastActivated();

    private static (DateTimeOffset At, bool Off)? _blockedCache;

    /// <summary>Set by <c>--dev-notifications-on</c> (screenshots only).</summary>
    public static bool AssumeNotificationsOn { get; set; }

    /// <summary>
    /// True when Windows won't show our toasts: "Get notifications from apps" off, this app turned off in
    /// Windows Settings, or blocked by policy. Then alerts only appear in the dashboard, and the UI says so.
    /// Cached for 30 s.
    /// </summary>
    public static bool NotificationsBlocked
    {
        get
        {
            // Public screenshots show the app as most people see it, not this PC's notification setting.
            if (AssumeNotificationsOn) return false;
            if (_blockedCache is { } c && DateTimeOffset.Now - c.At < TimeSpan.FromSeconds(30)) return c.Off;
            bool off;
            try
            {
                off = ToastNotificationManagerCompat.CreateToastNotifier().Setting != Windows.UI.Notifications.NotificationSetting.Enabled;
            }
            catch (Exception)
            {
                // Fallback: the global switch in Settings → System → Notifications.
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\PushNotifications");
                off = key?.GetValue("ToastEnabled") is int v && v == 0;
            }
            _blockedCache = (DateTimeOffset.Now, off);
            return off;
        }
    }

    public static void OpenWindowsNotificationSettings() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:notifications") { UseShellExecute = true });

    public void Show(Alert alert, bool sound)
    {
        try
        {
            var component = alert.Items.Select(i => i.ComponentId).FirstOrDefault(c => c.Length > 0) ?? "";
            var builder = new ToastContentBuilder()
                .AddArgument("alert", alert.Id.ToString())
                .AddArgument("action", "show")
                .AddArgument("component", component)
                .AddText(AlertText.Title(alert));
            // Toasts show up to 3 text lines: title + 2 lines of evidence.
            foreach (var line in AlertText.Evidence(alert).Take(2)) builder.AddText(line);
            builder
                .AddButton(new ToastButton().SetContent(Loc.T("Toast.ShowMe"))
                    .AddArgument("alert", alert.Id.ToString()).AddArgument("action", "show").AddArgument("component", component))
                .AddButton(new ToastButton().SetContent(Loc.T("Toast.Snooze"))
                    .AddArgument("alert", alert.Id.ToString()).AddArgument("action", "snooze").SetBackgroundActivation())
                .AddAudio(new ToastAudio { Silent = !sound })
                .Show(t =>
                {
                    t.Tag = alert.Id.ToString("N")[..16];
                    t.Group = "alerts";
                    t.ExpirationTime = DateTimeOffset.Now.AddHours(6);   // stale heat news isn't useful
                });
            Log.Info($"Toast {(NotificationsBlocked ? "sent but Windows notifications are off" : "shown")}: " +
                     $"{AlertText.Title(alert)} | {string.Join(" | ", AlertText.Evidence(alert))}");
        }
        catch (Exception ex)
        {
            // Notifications can be disabled by policy or fail on old builds; the alert is still in the history.
            Log.Warn($"Toast failed: {ex.Message}");
        }
    }
}

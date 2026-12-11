using System.Diagnostics;
using System.IO;
using System.Windows;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.App.Tray;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.App;

/// <summary>
/// Tray app. One instance per user: a second launch just opens the dashboard of the running one.
/// Arguments: --tray (start hidden, used at login), --lang en|es (override, used by screenshots).
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\PcHeatMonitor.App";
    private const string ShowEventName = @"Local\PcHeatMonitor.App.Show";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private MonitorConnection? _connection;
    private TrayController? _tray;
    private MainWindow? _dashboard;

    internal AppSettings Settings { get; private set; } = new();
    internal MonitorConnection Connection => _connection!;
    internal Alerts.AlertCoordinator AlertCenter { get; private set; } = null!;
    internal Tips.TipsCoordinator TipsCenter { get; private set; } = null!;
    internal Network.NetworkCoordinator NetworkCenter { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Elevated helper, from the installer or the dashboard's [Install driver]: download the pinned PawnIO setup,
        // check its SHA-256, run it silently. The exit code tells the caller what happened (PawnIOSetup.Exit*).
        if (e.Args.Contains("--install-pawnio"))
        {
            var code = Drivers.PawnIOSetup.IsElevated()
                ? Task.Run(() => Drivers.PawnIOSetup.CreateDefault().InstallAsync()).GetAwaiter().GetResult()
                : Drivers.PawnIOSetup.ExitNotElevated;
            // The sensor service opened its sensors without the driver: restart it so it can use it now.
            if (code == Drivers.PawnIOSetup.ExitOk) Drivers.PawnIOSetup.RestartSensorService();
            Shutdown(code);
            return;
        }

        // Called by the uninstaller: remove our notification registration and start-with-Windows entry, then exit.
        if (e.Args.Contains("--uninstall-cleanup"))
        {
            try { Microsoft.Toolkit.Uwp.Notifications.ToastNotificationManagerCompat.Uninstall(); } catch (Exception ex) { Log.Warn($"Toast cleanup: {ex.Message}"); }
            StartupRegistration.Remove();
            Shutdown();
            return;
        }

        // Screenshot/preview runs are short-lived development copies: they may run next to an installed app,
        // so they skip the single-instance lock and never touch the "start with Windows" entry.
        var devRender = e.Args.Any(a => a is "--dev-screenshot" or "--dev-tray-preview" or "--dev-toast-preview");
        if (!devRender)
        {
            _mutex = new Mutex(true, MutexName, out var first);
            if (!first)
            {
                // Already running: ask it to show the dashboard, then leave.
                _mutex.Dispose();
                _mutex = null;
                try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch (WaitHandleCannotBeOpenedException) { }
                Shutdown();
                return;
            }
        }

        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        CrashGuard.Install(this);

        Settings = AppSettings.Load();
        var i = Array.IndexOf(e.Args, "--lang");
        Loc.Instance.SetLanguage(i >= 0 && i + 1 < e.Args.Length ? e.Args[i + 1] : Settings.Language);
        Ui.Format.Fahrenheit = Settings.Fahrenheit || e.Args.Contains("--fahrenheit");
        if (!devRender) StartupRegistration.Apply(Settings.StartWithWindows);
        Log.Info($"{AppInfo.Name} {AppInfo.Version} started ({Environment.ProcessPath})");

        // Render runs of a dev build may read a dev service on its fixed second pipe (synthetic screenshots, task 09).
        _connection = new MonitorConnection(devRender && e.Args.Contains("--dev-pipe") && !StartupRegistration.IsInstalledCopy
            ? Ipc.PipeProtocol.DevPipeName : null);
        var toasts = new Alerts.ToastNotifier();
        // Synthetic render runs (--dev-pipe) start from empty alert and tip histories in a throw-away folder, so screenshots
        // never show this PC's past alerts or the program names in its tips.
        var scratch = devRender && e.Args.Contains("--dev-pipe")
            ? Path.Combine(Path.GetTempPath(), "PcHeatMonitor-render-" + Guid.NewGuid().ToString("N")) : null;
        // Renders never show this PC's real crashes (task 13): a made-up System log instead.
        if (devRender) Assistant.CrashLogReader.Override = () => Assistant.CrashLogReader.Synthetic(DateTimeOffset.Now);
        if (scratch is not null)
        {
            // The assistant's chat and key in render runs: a throw-away folder (never the user's chat or key).
            Directory.CreateDirectory(scratch);
            Assistant.AssistantPaths.Folder = scratch;
        }
        else if (devRender && e.Args.Contains("--dev-ask"))
        {
            // A render against the real service still never touches the user's chat or key.
            var temp = Path.Combine(Path.GetTempPath(), "PcHeatMonitor-ask-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temp);
            var real = Assistant.AssistantPaths.Folder;
            Assistant.AssistantPaths.Folder = temp;
            // --dev-ask-real (task 15): the real check the user asked for. Sends the questions to the provider whose key
            // the user stored (read in place, never copied or shown); Smarter answers is turned on in memory only, with
            // program names off, and nothing is saved. The chat itself stays in the throw-away folder.
            if (e.Args.Contains("--dev-ask-real"))
            {
                Assistant.AssistantPaths.KeyFolder = real;
                var kind = Core.Assistant.AiProviders.All.FirstOrDefault(p => p.NeedsKey && Assistant.KeyStore.For(p.Kind).HasKey)?.Kind;
                if (kind is { } k)
                {
                    Settings.Assistant.SmarterAnswers = true;
                    Settings.Assistant.Provider = k;
                    Settings.Assistant.FirstSendConfirmed = true;
                    Settings.Assistant.IncludeProgramNames = false;
                    Settings.Assistant.WebSearch = false;
                    Log.Info($"Real check: asking {k} with the stored key (settings changed in memory only).");
                }
            }
        }
        AlertCenter = new Alerts.AlertCoordinator(_connection, Settings,
            new Alerts.AlertHistory(scratch is null ? null : Path.Combine(scratch, "alerts.json")), toasts);
        TipsCenter = new Tips.TipsCoordinator(_connection, Settings, new Tips.TipsHistory(scratch is null ? null : Path.Combine(scratch, "tips.json")));
        // Internet monitor (task 11): real Windows data; a render run may use a synthetic connection instead
        // (--dev-network Good|WeakWifi|InternetDown|Flapping|Ethernet|Offline) so screenshots never show this PC's network.
        var netAt = Array.IndexOf(e.Args, "--dev-network");
        // A render never reads the real connection (its Wi-Fi name is private): Good unless a scenario is given.
        var scenario = Core.Network.NetworkScenario.Good;
        if (netAt >= 0 && netAt + 1 < e.Args.Length) Enum.TryParse(e.Args[netAt + 1], true, out scenario);
        // The real check (--dev-ask-real, task 15) is about this PC, so it reads the real connection; the Wi-Fi name
        // is still never sent (the anonymiser removes it) and the screenshot stays on this PC.
        var realNetwork = devRender && e.Args.Contains("--dev-ask-real");
        Core.Network.INetworkProvider? netProvider = devRender && !realNetwork
            ? new Core.Network.SyntheticNetworkProvider(scenario, DateTimeOffset.UtcNow, Settings.Network) : null;
        if (devRender && e.Args.Contains("--dev-internet-check")) Settings.Network = Settings.Network with { CheckInternet = true };
        if (netProvider is Core.Network.SyntheticNetworkProvider syn) syn.Settings = Settings.Network;
        NetworkCenter = new Network.NetworkCoordinator(Settings, netProvider,
            devRender ? ":memory:" : null);   // a render writes no history
        NetworkCenter.Suspended = devRender && !realNetwork;
        AlertCenter.Network = NetworkCenter;
        // Screenshot/preview runs are separate short-lived copies of the app: they must not alert.
        AlertCenter.Suspended = devRender;
        Alerts.ToastNotifier.AssumeNotificationsOn = e.Args.Contains("--dev-notifications-on");
        toasts.ShowRequested += (_, component) => ShowDashboard(component);
        _tray = new TrayController(_connection, Settings);
        _tray.OpenRequested += ShowDashboard;
        _tray.AskRequested += () => { ShowDashboard(null); _dashboard?.OpenAssistant(); };
        _tray.SettingsRequested += () => ShowDialog(new SettingsWindow());
        _tray.AboutRequested += () => ShowDialog(new AboutWindow());
        _tray.QuitRequested += Quit;
        _connection.Start();
        NetworkCenter.Start();

        if (!devRender)   // a render run must never answer the installed app's "show the dashboard" signal
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            var listener = new Thread(() =>
            {
                while (_showEvent.WaitOne()) Dispatcher.BeginInvoke(() => ShowDashboard(null));
            }) { IsBackground = true, Name = "ShowListener" };
            listener.Start();
        }

        // Development: render the tray icon + tooltip to a PNG after a few seconds of data, then quit.
        var preview = Array.IndexOf(e.Args, "--dev-tray-preview");
        if (preview >= 0 && preview + 1 < e.Args.Length)
        {
            var path = e.Args[preview + 1];
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try { _tray.RenderPreview(path); }
                catch (Exception ex) { Log.Warn($"Tray preview failed: {ex}"); }
                finally { Quit(); }
            };
            timer.Start();
            return;
        }

        // Development: render a toast preview (--dev-toast-preview file.png) or send a real sample toast and
        // report whether Windows delivered it (--dev-send-test-toast), then quit.
        var toastPreview = Array.IndexOf(e.Args, "--dev-toast-preview");
        if (toastPreview >= 0 && toastPreview + 1 < e.Args.Length)
        {
            try { Alerts.DevToasts.RenderPreview(Alerts.DevToasts.Sample(), e.Args[toastPreview + 1]); }
            catch (Exception ex) { Log.Warn($"Toast preview failed: {ex}"); }
            Quit();
            return;
        }
        if (e.Args.Contains("--dev-send-test-toast"))
        {
            var before = Alerts.DevToasts.DeliveredCount();
            var sample = Alerts.DevToasts.Sample();
            AlertCenter.History.Add(sample);
            toasts.Show(sample, Settings.Alerts.Sound);
            var check = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            check.Tick += (_, _) =>
            {
                check.Stop();
                Log.Info($"Test toast: notification centre had {before}, now {Alerts.DevToasts.DeliveredCount()}");
                Quit();
            };
            check.Start();
            return;
        }

        // Development: render the dashboard off-screen (never activated, never reading the screen) to a PNG, then quit.
        var shot = Array.IndexOf(e.Args, "--dev-screenshot");
        if (shot >= 0 && shot + 1 < e.Args.Length)
        {
            var path = e.Args[shot + 1];
            // --dev-window settings|about renders that window instead of the dashboard.
            var which = Array.IndexOf(e.Args, "--dev-window") is var wi and >= 0 && wi + 1 < e.Args.Length ? e.Args[wi + 1] : "dashboard";
            // --dev-size WxH: pretend the screen's work area is that size (WPF units); --dev-scale 1.5: render at 150 %.
            var sizeAt = Array.IndexOf(e.Args, "--dev-size");
            Size? devSize = null;
            if (sizeAt >= 0 && sizeAt + 1 < e.Args.Length && e.Args[sizeAt + 1].Split('x') is [var sw, var sh]
                && double.TryParse(sw, System.Globalization.CultureInfo.InvariantCulture, out var dw)
                && double.TryParse(sh, System.Globalization.CultureInfo.InvariantCulture, out var dh))
                Ui.ScreenFit.Override = devSize = new Size(dw, dh);
            var scaleAt = Array.IndexOf(e.Args, "--dev-scale");
            var scale = scaleAt >= 0 && scaleAt + 1 < e.Args.Length && double.TryParse(e.Args[scaleAt + 1], System.Globalization.CultureInfo.InvariantCulture, out var sc) ? sc : 1;
            // --dev-detailed: render the Detailed view (in memory only; settings are not saved).
            if (e.Args.Contains("--dev-detailed")) Settings.DetailedView = true;
            // --dev-window connect --dev-connect Page,Provider[,status] [--dev-connect-advanced]: the setup at one step (task 14),
            // e.g. "Paste,Groq,invalid" or "Ollama,Ollama,missing". Nothing is ever called; a "Connected" render uses a
            // placeholder key in the throw-away folder and in-memory settings only.
            ConnectWindow.Page connectPage = ConnectWindow.Page.Choose;
            var connectKind = Core.Assistant.AiProvider.Groq;
            string? connectStatus = null;
            if (which == "connect" && Array.IndexOf(e.Args, "--dev-connect") is var ci and >= 0 && ci + 1 < e.Args.Length
                && e.Args[ci + 1].Split(',') is [var pg, var pv, ..] parts
                && Enum.TryParse(pg, out connectPage) && Enum.TryParse(pv, out connectKind))
            {
                connectStatus = parts.Length > 2 ? parts[2] : null;
                if (connectPage == ConnectWindow.Page.Connected && Assistant.AssistantPaths.Folder != AppInfo.UserDataFolder)
                {
                    Settings.Assistant.Provider = connectKind;
                    Settings.Assistant.SmarterAnswers = true;
                    if (Core.Assistant.AiProviders.Get(connectKind).NeedsKey) Assistant.KeyStore.For(connectKind).Save("render-placeholder-not-a-key-7f3a");
                }
            }
            Window target = which switch
            {
                "settings" => new SettingsWindow(),
                "connect" => new ConnectWindow(),
                "about" => new AboutWindow(),
                "welcome" => new WelcomeWindow(),
                "crash" => new CrashWindow(),
                _ => _dashboard = devSize is { } ds
                    ? new MainWindow(_connection, AlertCenter.History, TipsCenter, NetworkCenter) { Width = ds.Width, Height = ds.Height }
                    : new MainWindow(_connection, AlertCenter.History, TipsCenter, NetworkCenter) { Height = 1500 },
            };
            target.ShowActivated = false;
            target.ShowInTaskbar = false;
            target.WindowStartupLocation = WindowStartupLocation.Manual;
            target.Left = -20000;
            target.Top = 0;
            target.Show();
            // --dev-wait N: give the tips engine N seconds of samples before rendering (it needs ~1 min of data).
            var waitAt = Array.IndexOf(e.Args, "--dev-wait");
            var wait = waitAt >= 0 && waitAt + 1 < e.Args.Length && int.TryParse(e.Args[waitAt + 1], out var w) ? w : 6;
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(wait) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (target is ConnectWindow cw && connectPage != ConnectWindow.Page.Connected)
                    cw.ShowForRender(connectPage, connectKind, connectStatus, e.Args.Contains("--dev-connect-advanced"));
                else if (target is ConnectWindow cwa && e.Args.Contains("--dev-connect-advanced"))
                    cwa.ShowForRender(ConnectWindow.Page.Connected, connectKind, null, true);
                if (e.Args.Contains("--dev-scroll-end") && target is MainWindow mw) mw.ScrollToEnd();
                if (e.Args.Contains("--dev-scroll-tips") && target is MainWindow mt) mt.ScrollToTips();
                void Save()
                {
                    try { Ui.WindowRenderer.SavePng(target, path, scale); }
                    catch (Exception ex) { Log.Warn($"Screenshot failed: {ex}"); }
                    // --dev-stay: keep running after the screenshot (own-cost measurements, task 12); the caller ends it.
                    finally { if (!e.Args.Contains("--dev-stay")) Quit(); }
                }
                // --dev-details cpu|gpu|storage|memory|motherboard|network [--dev-details-advanced]: render the pop-up open
                // (task 12), after a moment for its last-hour chart to load.
                // --dev-ask ["question"] [--dev-ask-preview]: render with the assistant panel open (task 12); a question
                // is answered offline ("q1|q2" asks both; --dev-ask-more opens the last answer's "More"). --dev-ask-preview turns Smarter answers on in memory with a placeholder key (in the
                // throw-away folder) and shows "What will be sent" for the question instead. Nothing is ever sent.
                var askAt = Array.IndexOf(e.Args, "--dev-ask");
                if (askAt >= 0 && target is SettingsWindow sw)
                {
                    sw.ScrollToAssistant();
                    Save();
                    return;
                }
                if (askAt >= 0 && target is MainWindow ma)
                {
                    var q = askAt + 1 < e.Args.Length && !e.Args[askAt + 1].StartsWith("--", StringComparison.Ordinal) ? e.Args[askAt + 1] : null;
                    var preview = e.Args.Contains("--dev-ask-preview");
                    if (preview && Assistant.AssistantPaths.Folder != AppInfo.UserDataFolder)
                    {
                        Settings.Assistant.SmarterAnswers = true;
                        new Assistant.KeyStore().Save("sk-ant-render-placeholder-0000");
                        Assistant.AssistantEvents.Raise();
                    }
                    var asking = ma.OpenAssistantForRender(q, preview, e.Args.Contains("--dev-ask-more"));
                    if (e.Args.Contains("--dev-ask-real"))
                    {
                        // Real answers take seconds each: the screenshot waits for the last one.
                        asking.ContinueWith(_ => Dispatcher.BeginInvoke(() => { ma.ScrollChatToEnd(); Save(); }), TaskScheduler.FromCurrentSynchronizationContext());
                        return;
                    }
                    var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                    // --dev-ask-select: the last answer selected, as after Ctrl+A (task 14).
                    later.Tick += (_, _) => { later.Stop(); if (e.Args.Contains("--dev-ask-select")) ma.SelectLastAnswerForRender(); Save(); };
                    later.Start();
                    return;
                }
                var detailsAt = Array.IndexOf(e.Args, "--dev-details");
                if (detailsAt >= 0 && detailsAt + 1 < e.Args.Length && target is MainWindow md)
                {
                    md.OpenDetailsForRender(e.Args[detailsAt + 1], e.Args.Contains("--dev-details-advanced"));
                    var later = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                    later.Tick += (_, _) => { later.Stop(); Save(); };
                    later.Start();
                }
                else Save();
            };
            timer.Start();
            return;
        }

        // Started by Windows because a toast was clicked: the activation handler opens what's needed.
        if (!e.Args.Contains("--tray") && !Alerts.ToastNotifier.StartedFromToast) ShowDashboard();
        else MemoryTrim.Soon(Dispatcher);   // tray only: give start-up memory back
    }

    /// <summary>Opens the dashboard; with a component id (from a toast's "Show me"), selects that part.</summary>
    public void ShowDashboard() => ShowDashboard(null);

    public void ShowDashboard(string? componentId)
    {
        if (!Settings.WelcomeSeen)
        {
            Settings.WelcomeSeen = true;
            Settings.Save();
            new WelcomeWindow().ShowDialog();
        }
        if (_dashboard is null)
        {
            _dashboard = new MainWindow(_connection!, AlertCenter.History, TipsCenter, NetworkCenter);
            _dashboard.Closed += (_, _) =>
            {
                _dashboard = null;
                MemoryTrim.Soon(Dispatcher);
            };
        }
        _dashboard.Show();
        if (_dashboard.WindowState == WindowState.Minimized) _dashboard.WindowState = WindowState.Normal;
        _dashboard.Activate();
        if (!string.IsNullOrEmpty(componentId)) _dashboard.Select(componentId);
    }

    private void ShowDialog(Window w)
    {
        if (_dashboard is { IsVisible: true }) w.Owner = _dashboard;
        w.ShowDialog();
    }

    public static void OpenLogsFolder()
    {
        Directory.CreateDirectory(Log.Folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Log.Folder}\"") { UseShellExecute = true });
    }

    private void Quit()
    {
        Log.Info("Quit from tray");
        _tray?.Dispose();
        _connection?.Dispose();
        NetworkCenter?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

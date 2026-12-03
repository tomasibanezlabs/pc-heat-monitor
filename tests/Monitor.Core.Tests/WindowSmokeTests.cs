using System.Windows;
using PcHeatMonitor.App.Alerts;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.App.Tips;

namespace PcHeatMonitor.Tests;

/// <summary>
/// Regression: a missing theme resource ("CriticalColor") made the dashboard crash on open; unit tests never
/// created a window, and the installed-app test caught it. This loads App.xaml's resources and builds the main
/// windows (XAML parse + every StaticResource lookup), on a UI thread.
/// </summary>
public class WindowSmokeTests
{
    [Fact]
    public void App_resources_load_and_every_main_window_builds()
    {
        Exception? error = null;
        var built = new List<string>();
        var t = new Thread(() =>
        {
            try
            {
                var app = new PcHeatMonitor.App.App();
                app.InitializeComponent();   // App.xaml resources (theme)
                var dir = Directory.CreateTempSubdirectory("phm-ui-").FullName;
                var connection = new MonitorConnection($"PcHeatMonitor.NoSuchPipe.{Guid.NewGuid():N}");
                var tips = new TipsCoordinator(connection, new AppSettings(), new TipsHistory(Path.Combine(dir, "tips.json")));
                foreach (var w in new Window[]
                {
                    new PcHeatMonitor.App.MainWindow(connection, new AlertHistory(Path.Combine(dir, "alerts.json")), tips),
                    new PcHeatMonitor.App.AboutWindow(),
                    new PcHeatMonitor.App.WelcomeWindow(),
                })
                {
                    built.Add(w.GetType().Name);
                    w.Close();
                }
                app.Shutdown();
            }
            catch (Exception ex) { error = ex; }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);
        Assert.Equal(["MainWindow", "AboutWindow", "WelcomeWindow"], built);
    }
}

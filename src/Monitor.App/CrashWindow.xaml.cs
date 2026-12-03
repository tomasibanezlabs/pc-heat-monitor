using System.Windows;

namespace PcHeatMonitor.App;

/// <summary>"Something went wrong · Open logs folder": shown once per session after an unexpected error the app survived.</summary>
public partial class CrashWindow : Window
{
    public CrashWindow()
    {
        InitializeComponent();
        Ui.ScreenFit.Apply(this);
        DarkTitleBar.Apply(this);
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => App.OpenLogsFolder();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

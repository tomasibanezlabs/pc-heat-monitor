using System.Diagnostics;
using System.IO;
using System.Windows;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.App;

/// <summary>About: version, privacy, read-only promise, licence, opt-in update check, third-party licences, logs.</summary>
public partial class AboutWindow : Window
{
    private string? _releaseUrl;

    public AboutWindow()
    {
        InitializeComponent();
        Ui.ScreenFit.Apply(this);
        DarkTitleBar.Apply(this);
        ProductName.Text = AppInfo.Name;
        VersionText.Text = Loc.T("App.VersionLabel", AppInfo.Version);
        Licences.Text = ThirdPartyText();
        ProjectButton.IsEnabled = UpdateChecker.Repository() is not null;
    }

    /// <summary>THIRD_PARTY.md is embedded in the app, so the list is always the one this build shipped with.</summary>
    private static string ThirdPartyText()
    {
        using var s = typeof(AboutWindow).Assembly.GetManifestResourceStream("THIRD_PARTY.md");
        return s is null ? "" : new StreamReader(s).ReadToEnd();
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        UpdateButton.IsEnabled = false;
        UpdateOpenButton.Visibility = Visibility.Collapsed;
        UpdateStatus.Text = Loc.T("About.UpdateChecking");
        var r = await UpdateChecker.CheckAsync();
        UpdateStatus.Text = !r.Ok ? Loc.T("About.UpdateFailed")
            : r.UpdateAvailable ? Loc.T("About.UpdateAvailable", r.LatestVersion ?? "?")
            : Loc.T("About.UpToDate");
        _releaseUrl = r.UpdateAvailable ? r.ReleaseUrl : null;
        UpdateOpenButton.Visibility = _releaseUrl is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateButton.IsEnabled = true;
    }

    private void OpenRelease_Click(object sender, RoutedEventArgs e)
    {
        if (_releaseUrl is not null) Process.Start(new ProcessStartInfo(_releaseUrl) { UseShellExecute = true });
    }

    private void Website_Click(object sender, RoutedEventArgs e) => Ui.WebLinks.Open(Ui.WebLink.Website);

    private void Faq_Click(object sender, RoutedEventArgs e) => Ui.WebLinks.Open(Ui.WebLink.Faq);

    private void Project_Click(object sender, RoutedEventArgs e)
    {
        if (UpdateChecker.Repository() is not null) Process.Start(new ProcessStartInfo(AppInfo.RepositoryUrl) { UseShellExecute = true });
    }

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => App.OpenLogsFolder();

    private void ServiceLogs_Click(object sender, RoutedEventArgs e)
    {
        var dir = Path.Combine(AppInfo.ServiceDataFolder, "logs");
        if (Directory.Exists(dir)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
        else App.OpenLogsFolder();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

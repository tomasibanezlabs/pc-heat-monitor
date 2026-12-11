using System.Windows;
using System.Windows.Controls;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.Alerts;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.App;

/// <summary>Settings: language, start with Windows, alerts. Every change is saved and applied immediately.</summary>
public partial class SettingsWindow : Window
{
    private static App CurrentApp => (App)Application.Current;
    private static AppSettings Settings => CurrentApp.Settings;
    private bool _loading;

    public SettingsWindow()
    {
        InitializeComponent();
        Ui.ScreenFit.Apply(this);
        DarkTitleBar.Apply(this);
        foreach (var lang in Loc.Languages)
            LanguageBox.Items.Add(new ComboBoxItem { Tag = lang, Content = Loc.Instance[$"Language.{lang}"] });
        LanguageBox.SelectedIndex = Array.IndexOf(Loc.Languages, Loc.Instance.Language);

        StartupBox.IsChecked = Settings.StartWithWindows;
        StartupBox.IsEnabled = StartupRegistration.IsInstalledCopy;
        StartupNote.Visibility = StartupRegistration.IsInstalledCopy ? Visibility.Collapsed : Visibility.Visible;

        LoadAlerts(Settings.Alerts);
        LoadTipThresholds();
        LoadUnitsAndRetention();
        LoadNetwork();
        LoadAssistant();
    }

    // ---------------- assistant (task 12; task 14: the setup window does the connecting) ----------------

    private void LoadAssistant()
    {
        var a = Settings.Assistant;
        var on = Assistant.SmartConnection.IsOn(a);
        var info = Core.Assistant.AiProviders.Get(a.Provider);
        AiStatus.Text = on ? Loc.T("Settings.Assistant.Status.On", info.Name, info.Kind == Core.Assistant.AiProvider.Ollama ? a.ModelFor(info.Kind) : info.Model(a.ModelFor(info.Kind)).Label)
                           : Loc.T("Settings.Assistant.Status.Off");
        AiDot.Fill = (System.Windows.Media.Brush)FindResource(on ? "Accent" : "Fine");
        AiConnect.Content = Loc.T(on ? "Settings.Assistant.Manage" : "Settings.Assistant.Connect");
    }

    private void AiConnect_Click(object sender, RoutedEventArgs e)
    {
        new ConnectWindow { Owner = this }.ShowDialog();
        LoadAssistant();
    }

    /// <summary>Development renders: bring Settings → Assistant to the top.</summary>
    public void ScrollToAssistant()
    {
        UpdateLayout();
        AssistantSection.BringIntoView(new Rect(0, 0, 1, 700));
        UpdateLayout();
    }

    // ---------------- internet (task 11) ----------------

    private void LoadNetwork()
    {
        _loading = true;
        var n = Settings.Network;
        NetEnabled.IsChecked = n.Enabled;
        NetCheckInternet.IsChecked = n.CheckInternet;
        NetHost.Text = NetworkSettings.SafeHost(n.InternetHost);
        NetHost.IsEnabled = n.CheckInternet;
        NetAlertLost.IsChecked = n.AlertConnectionLost;
        NetAlertWeak.IsChecked = n.AlertWeakWifi;
        NetAlertPoor.IsChecked = n.AlertPoorConnection;
        NetAlertDrops.IsChecked = n.AlertRepeatedDrops;
        NetOptions.IsEnabled = n.Enabled;
        _loading = false;
    }

    private void Net_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        Settings.Network = Settings.Network with
        {
            Enabled = NetEnabled.IsChecked == true,
            CheckInternet = NetCheckInternet.IsChecked == true,
            AlertConnectionLost = NetAlertLost.IsChecked == true,
            AlertWeakWifi = NetAlertWeak.IsChecked == true,
            AlertPoorConnection = NetAlertPoor.IsChecked == true,
            AlertRepeatedDrops = NetAlertDrops.IsChecked == true,
        };
        NetOptions.IsEnabled = Settings.Network.Enabled;
        NetHost.IsEnabled = Settings.Network.CheckInternet;
        SaveNetwork();
    }

    private void NetHost_LostFocus(object sender, RoutedEventArgs e)
    {
        // Only a plain address or host name is accepted; anything else goes back to the default.
        var host = NetworkSettings.SafeHost(NetHost.Text);
        NetHost.Text = host;
        if (host == Settings.Network.InternetHost) return;
        Settings.Network = Settings.Network with { InternetHost = host };
        SaveNetwork();
    }

    private static void SaveNetwork()
    {
        Settings.Save();
        CurrentApp.NetworkCenter.ApplySettings();
        var n = Settings.Network;
        Log.Info($"Internet settings: monitor {(n.Enabled ? "on" : "off")}, internet check {(n.CheckInternet ? "on" : "off")}");
    }

    // ---------------- units, retention, report ----------------

    private static readonly int[] RetentionChoices = [7, 30, 90, 365];

    private void LoadUnitsAndRetention()
    {
        _loading = true;
        UnitsBox.Items.Clear();
        UnitsBox.Items.Add(new ComboBoxItem { Tag = false, Content = Loc.T("Units.C") });
        UnitsBox.Items.Add(new ComboBoxItem { Tag = true, Content = Loc.T("Units.F") });
        UnitsBox.SelectedIndex = Settings.Fahrenheit ? 1 : 0;

        // The history belongs to the service: show its current value; changing it needs admin (UAC) once.
        var current = CurrentApp.Connection.Latest?.Service.RetentionDays;
        RetentionBox.Items.Clear();
        foreach (var d in current is { } cur && !RetentionChoices.Contains(cur) ? [.. RetentionChoices, cur] : RetentionChoices)
            RetentionBox.Items.Add(new ComboBoxItem { Tag = d, Content = Loc.T("Duration.Days", d) });
        RetentionBox.SelectedIndex = current is { } c ? RetentionBox.Items.Cast<ComboBoxItem>().ToList().FindIndex(i => (int)i.Tag == c) : -1;
        var canChange = current is not null && StartupRegistration.IsInstalledCopy;
        RetentionBox.IsEnabled = canChange;
        RetentionNote.Text = canChange ? Loc.T("Settings.Retention.Note") : Loc.T("Settings.Retention.Unavailable");
        _loading = false;
    }

    private void UnitsBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || UnitsBox.SelectedItem is not ComboBoxItem { Tag: bool f }) return;
        Settings.Fahrenheit = f;
        Format.Fahrenheit = f;
        Settings.Save();
        Loc.Instance.Refresh();          // every bound text re-renders in the new unit
        LoadAlerts(Settings.Alerts);     // the threshold choices show degrees too
    }

    private async void RetentionBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || RetentionBox.SelectedItem is not ComboBoxItem { Tag: int days }) return;
        if (days == CurrentApp.Connection.Latest?.Service.RetentionDays) return;
        var ok = await ServiceControl.TrySetRetentionAsync(days);
        RetentionNote.Text = ok ? Loc.T("Settings.Retention.Note") : Loc.T("Settings.Retention.Failed");
        if (!ok) LoadUnitsAndRetention();
    }

    private void ExportReport_Click(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.Now;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = $"pc-heat-monitor-report-{now:yyyyMMdd-HHmm}.json",
            Filter = "JSON (*.json)|*.json",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(this) != true) return;
        var app = CurrentApp;
        var json = ReportExporter.Build(app.Connection.Latest, app.TipsCenter.Episodes, app.TipsCenter.Current,
            app.AlertCenter.History.Recent(100), Settings, now);
        System.IO.File.WriteAllText(dialog.FileName, json);
        ReportStatus.Text = Loc.T("Settings.Report.Saved", dialog.FileName);
        Log.Info("Report exported");
    }

    // ---------------- tip thresholds ----------------

    /// <summary>One editable row per threshold in <see cref="TipSettings"/> (new thresholds appear automatically).</summary>
    private void LoadTipThresholds()
    {
        TipThresholds.Children.Clear();
        var c = Loc.Instance.Culture;
        foreach (var p in typeof(TipSettings).GetProperties().Where(p => p.PropertyType == typeof(double) && p.CanWrite))
        {
            var box = new TextBox
            {
                Width = 80, Text = ((double)p.GetValue(Settings.Tips)!).ToString("0.##", c), Tag = p,
                HorizontalContentAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            };
            System.Windows.Automation.AutomationProperties.SetName(box, Loc.T($"TipSetting.{p.Name}"));
            box.LostFocus += TipThreshold_LostFocus;
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 0) };
            DockPanel.SetDock(box, Dock.Right);
            row.Children.Add(box);
            row.Children.Add(new TextBlock { Text = Loc.T($"TipSetting.{p.Name}"), TextWrapping = TextWrapping.Wrap, FontSize = 13,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            TipThresholds.Children.Add(row);
        }
    }

    private void TipThreshold_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { Tag: System.Reflection.PropertyInfo p } box) return;
        var c = Loc.Instance.Culture;
        var current = (double)p.GetValue(Settings.Tips)!;
        if (!double.TryParse(box.Text, System.Globalization.NumberStyles.Float, c, out var v) || v < 0 || v > 10000)
        {
            box.Text = current.ToString("0.##", c);   // invalid: put the old value back
            return;
        }
        if (v == current) return;
        var clone = Settings.Tips with { };
        p.SetValue(clone, v);   // init-only setters are settable through reflection on a fresh copy
        Settings.Tips = clone;
        Settings.Save();
        CurrentApp.TipsCenter.ApplySettings();
        Log.Info($"Tip threshold {p.Name} = {v}");
    }

    private void ResetTips_Click(object sender, RoutedEventArgs e)
    {
        Settings.Tips = TipSettings.Recommended;
        Settings.Save();
        CurrentApp.TipsCenter.ApplySettings();
        LoadTipThresholds();
    }

    // ---------------- alerts ----------------

    private void LoadAlerts(AlertSettings a)
    {
        _loading = true;
        var c = Loc.Instance.Culture;
        Fill(HotHeadroomBox, [3, 5, 8, 10, 15], v => Format.Delta(v), a.HotHeadroom);
        Fill(SustainBox, [30, 60, 120, 300], v => Format.Duration(TimeSpan.FromSeconds(v)), a.HotSustainSeconds);
        Fill(CooldownBox, [5, 15, 30, 60], v => Format.Duration(TimeSpan.FromMinutes(v)), a.CooldownMinutes);
        Fill(MaxPerHourBox, [2, 4, 6, 10], v => v.ToString(c), a.MaxPerHour);
        AlertsEnabled.IsChecked = a.Enabled;
        AlertCpu.IsChecked = a.Cpu;
        AlertGpu.IsChecked = a.Gpu;
        AlertStorage.IsChecked = a.Storage;
        AlertFullscreen.IsChecked = a.OnlyCriticalWhenFullscreen;
        AlertSound.IsChecked = a.Sound;
        AlertOptions.IsEnabled = a.Enabled;
        NotificationsOffNote.Visibility = Alerts.ToastNotifier.NotificationsBlocked ? Visibility.Visible : Visibility.Collapsed;
        _loading = false;
    }

    /// <summary>Fills a combo with choices; a custom value from the settings file is kept as an extra choice.</summary>
    private static void Fill(ComboBox box, double[] values, Func<double, string> label, double current)
    {
        box.Items.Clear();
        var all = values.Contains(current) ? values : values.Append(current).Order().ToArray();
        foreach (var v in all) box.Items.Add(new ComboBoxItem { Tag = v, Content = label(v) });
        box.SelectedIndex = Array.IndexOf(all, current);
    }

    private static double Selected(ComboBox box, double fallback) => box.SelectedItem is ComboBoxItem { Tag: double v } ? v : fallback;

    private void OpenNotificationSettings_Click(object sender, RoutedEventArgs e) => Alerts.ToastNotifier.OpenWindowsNotificationSettings();

    private void Alerts_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        var a = Settings.Alerts;
        Settings.Alerts = a with
        {
            Enabled = AlertsEnabled.IsChecked == true,
            Cpu = AlertCpu.IsChecked == true,
            Gpu = AlertGpu.IsChecked == true,
            Storage = AlertStorage.IsChecked == true,
            HotHeadroom = Selected(HotHeadroomBox, a.HotHeadroom),
            HotSustainSeconds = (int)Selected(SustainBox, a.HotSustainSeconds),
            CooldownMinutes = (int)Selected(CooldownBox, a.CooldownMinutes),
            MaxPerHour = (int)Selected(MaxPerHourBox, a.MaxPerHour),
            OnlyCriticalWhenFullscreen = AlertFullscreen.IsChecked == true,
            Sound = AlertSound.IsChecked == true,
        };
        AlertOptions.IsEnabled = Settings.Alerts.Enabled;
        SaveAndApply();
    }

    private void ResetAlerts_Click(object sender, RoutedEventArgs e)
    {
        Settings.Alerts = AlertSettings.Recommended;
        LoadAlerts(Settings.Alerts);
        SaveAndApply();
    }

    private static void SaveAndApply()
    {
        Settings.Save();
        CurrentApp.AlertCenter.ApplySettings();
        Log.Info($"Alert settings changed: {Settings.Alerts}");
    }

    // ---------------- general ----------------

    private void LanguageBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageBox.SelectedItem is not ComboBoxItem { Tag: string lang } || lang == Settings.Language && lang == Loc.Instance.Language) return;
        Loc.Instance.SetLanguage(lang);
        Settings.Language = lang;
        Settings.Save();
        LoadAlerts(Settings.Alerts);   // re-label durations in the new language
        LoadTipThresholds();
    }

    private void StartupBox_Click(object sender, RoutedEventArgs e)
    {
        Settings.StartWithWindows = StartupBox.IsChecked == true;
        Settings.Save();
        StartupRegistration.Apply(Settings.StartWithWindows);
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}

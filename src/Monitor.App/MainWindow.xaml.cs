using System.ComponentModel;
using System.Windows;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.App;

/// <summary>The dashboard. Closing it closes the window; the app keeps running in the tray.</summary>
public partial class MainWindow : Window
{
    private readonly DashboardViewModel _vm;

    public MainWindow(MonitorConnection connection, Alerts.AlertHistory alerts, Tips.TipsCoordinator tips, Network.NetworkCoordinator? network = null)
    {
        InitializeComponent();
        Ui.ScreenFit.Apply(this);
        DarkTitleBar.Apply(this);
        Title = AppInfo.Name;
        ProductName.Text = AppInfo.Name;
        DataContext = _vm = new DashboardViewModel(connection, alerts, tips, network);
        Loc.Instance.PropertyChanged += OnLanguageChanged;
        RefreshCodeStrings();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => RefreshCodeStrings();

    private void RefreshCodeStrings() => VersionText.Text = Loc.T("App.VersionLabel", AppInfo.Version);

    private void Card_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ComponentCardViewModel card }) _vm.Selected = card;
        // Simple: a card opens Detailed with that part's history (task 09); Detailed: it just selects the history.
        if (_vm.IsSimple) { _vm.IsDetailed = true; MainScroll.ScrollToTop(); }
    }

    /// <summary>The Internet card: in Simple it opens Detailed (its numbers are there), like a part card.</summary>
    private void InternetCard_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.IsSimple) { _vm.IsDetailed = true; MainScroll.ScrollToTop(); }
    }

    private void SpeedTest_Click(object sender, RoutedEventArgs e) => DashboardViewModel.OpenSpeedTest();

    /// <summary>Scrolls the dashboard to the bottom (alert history); used by screenshots.</summary>
    public void ScrollToEnd()
    {
        MainScroll.ScrollToEnd();
        UpdateLayout();
    }

    /// <summary>Scrolls so the tips are at the top; used by screenshots.</summary>
    public void ScrollToTips()
    {
        UpdateLayout();
        var offset = TipsSection.TransformToAncestor(MainScroll).Transform(new Point(0, 0)).Y;
        MainScroll.ScrollToVerticalOffset(MainScroll.VerticalOffset + offset);
        UpdateLayout();
    }

    /// <summary>Selects a component's card (history below) and brings the alert list into view.</summary>
    public void Select(string componentId)
    {
        if (_vm.Cards.FirstOrDefault(c => c.Id == componentId) is { } card) _vm.Selected = card;
        _vm.ShowDetailed(remember: false);   // an alert was clicked: show its part and the alert list, keep the user's default view
        UpdateLayout();
        AlertsSection.BringIntoView();
    }

    /// <summary>Simple view: "See details" switches to Detailed (remembered, like the switch at the top).</summary>
    private void SeeDetails_Click(object sender, RoutedEventArgs e)
    {
        _vm.IsDetailed = true;
        MainScroll.ScrollToTop();
    }

    private void OpenTaskManager_Click(object sender, RoutedEventArgs e) => DashboardViewModel.OpenTaskManager();

    private void TipUseful_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TipRowViewModel row }) _vm.SetTipFeedback(row, Tips.TipFeedback.Useful);
    }

    private void TipNotRight_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TipRowViewModel row }) _vm.SetTipFeedback(row, Tips.TipFeedback.NotRight);
    }

    private void Useful_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AlertRowViewModel row }) _vm.SetFeedback(row, Alerts.AlertFeedback.Useful);
    }

    private void NotUseful_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AlertRowViewModel row }) _vm.SetFeedback(row, Alerts.AlertFeedback.NotUseful);
    }

    private void OpenNotificationSettings_Click(object sender, RoutedEventArgs e) => Alerts.ToastNotifier.OpenWindowsNotificationSettings();

    private void HideNotificationsBanner_Click(object sender, RoutedEventArgs e) => _vm.HideNotificationsBanner();

    private async void Repair_Click(object sender, RoutedEventArgs e) => await _vm.RepairAsync();

    private async void InstallDriver_Click(object sender, RoutedEventArgs e) => await _vm.InstallDriverAsync();

    private void OpenLogs_Click(object sender, RoutedEventArgs e) => App.OpenLogsFolder();

    private void HelpFaq_Click(object sender, RoutedEventArgs e) => Ui.WebLinks.Open(Ui.WebLink.Faq);

    private void DriverFaq_Click(object sender, RoutedEventArgs e) => Ui.WebLinks.Open(Ui.WebLink.DriverFaq);

    /// <summary>
    /// Closing really closes the window (the app keeps running in the tray): a hidden WPF window keeps its
    /// whole visual tree in memory (~50 MB measured). The app creates a new one when it's opened again.
    /// </summary>
    protected override void OnClosed(EventArgs e)
    {
        _vm.Detach();
        Loc.Instance.PropertyChanged -= OnLanguageChanged;
        DataContext = null;
        base.OnClosed(e);
    }
}

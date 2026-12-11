using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
        _vm.PropertyChanged += OnViewModelChanged;
        Loc.Instance.PropertyChanged += OnLanguageChanged;
        RefreshCodeStrings();
        // Re-opened from the tray with the chat left open earlier in this session: show it as it was.
        if (_vm.AssistantOpen) Loaded += (_, _) => OpenAssistant();
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e) => RefreshCodeStrings();

    private void RefreshCodeStrings() => VersionText.Text = Loc.T("App.VersionLabel", AppInfo.Version);

    // ---------------- Details pop-up (task 12) ----------------

    private IInputElement? _returnFocus;

    /// <summary>A card, or its "Details ›" button: opens that part's pop-up (in Simple and Detailed alike).</summary>
    private void Card_Click(object sender, RoutedEventArgs e) => OpenDetails(sender as FrameworkElement);
    private void Details_Click(object sender, RoutedEventArgs e) => OpenDetails(sender as FrameworkElement);

    private void OpenDetails(FrameworkElement? from)
    {
        if (from?.Tag is not { } item) return;
        _returnFocus = from;
        _vm.OpenDetails(item);
    }

    /// <summary>Development renders: open the pop-up for the first part of a kind ("cpu", "gpu"…, or "network").</summary>
    public void OpenDetailsForRender(string kind, bool advanced)
    {
        object? item = kind.Equals("network", StringComparison.OrdinalIgnoreCase) ? _vm.Internet
            : _vm.Cards.FirstOrDefault(c => c.Kind.ToString().Equals(kind, StringComparison.OrdinalIgnoreCase));
        if (item is null) return;
        _vm.OpenDetails(item);
        _vm.Details.ShowAdvanced = advanced;
        if (advanced) Dispatcher.BeginInvoke(() => { UpdateLayout(); DetailsScroll.ScrollToEnd(); }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DashboardViewModel.DetailsOpen)) return;
        if (_vm.DetailsOpen) ShowDetailsLayer(); else HideDetailsLayer();
    }

    /// <summary>Short fade and scale (160 ms in, 110 ms out); none when Windows' animations are turned off.</summary>
    private static bool Animate => SystemParameters.ClientAreaAnimation;

    private void ShowDetailsLayer()
    {
        DetailsLayer.Visibility = Visibility.Visible;
        // The page behind stays visible but out of reach of the keyboard and screen readers.
        Page.IsEnabled = false;
        if (Animate)
        {
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            var d = TimeSpan.FromMilliseconds(160);
            DetailsLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, d) { EasingFunction = ease });
            DetailsScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = ease });
            DetailsScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.96, 1, d) { EasingFunction = ease });
        }
        else DetailsLayer.Opacity = 1;
        DetailsScroll.ScrollToTop();
        Dispatcher.BeginInvoke(() => DetailsDialog.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void HideDetailsLayer()
    {
        Page.IsEnabled = true;
        void Done()
        {
            DetailsLayer.Visibility = Visibility.Collapsed;
            if (_returnFocus is UIElement { IsVisible: true } el) el.Focus();
            _returnFocus = null;
        }
        if (!Animate) { Done(); return; }
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(110)) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
        fade.Completed += (_, _) => { if (!_vm.DetailsOpen) Done(); };
        DetailsLayer.BeginAnimation(OpacityProperty, fade);
    }

    private void DetailsClose_Click(object sender, RoutedEventArgs e) => _vm.CloseDetails();

    private void DetailsScrim_MouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => _vm.CloseDetails();

    protected override void OnPreviewKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape && _vm.DetailsOpen)
        {
            _vm.CloseDetails();
            e.Handled = true;
            return;
        }
        if (e.Key == System.Windows.Input.Key.Escape && AssistantHandlesEscape())
        {
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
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
        if (_askHooked) _vm.Assistant.Messages.CollectionChanged -= OnAskMessages;
        _vm.Detach();
        Loc.Instance.PropertyChanged -= OnLanguageChanged;
        DataContext = null;
        base.OnClosed(e);
    }
}

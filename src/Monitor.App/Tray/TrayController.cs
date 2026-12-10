using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using H.NotifyIcon;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.App.Tray;

/// <summary>
/// The tray icon: the hottest component's temperature as a number on its status colour, a tooltip with the
/// top 3 components, left click = dashboard, right click = menu.
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly TaskbarIcon _icon;
    private readonly MonitorConnection _connection;
    private readonly AppSettings _settings;
    private readonly MenuItem _pauseItem;
    private string? _iconKey;

    public event Action? OpenRequested, AskRequested, SettingsRequested, AboutRequested, QuitRequested;

    public TrayController(MonitorConnection connection, AppSettings settings)
    {
        _connection = connection;
        _settings = settings;
        _pauseItem = new MenuItem();
        _pauseItem.Click += (_, _) => TogglePause();

        var menu = new ContextMenu();
        menu.Items.Add(Item("Tray.Open", () => OpenRequested?.Invoke(), bold: true));
        menu.Items.Add(Item("Tray.Ask", () => AskRequested?.Invoke()));
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Tray.Settings", () => SettingsRequested?.Invoke()));
        menu.Items.Add(Item("Tray.About", () => AboutRequested?.Invoke()));
        menu.Items.Add(Item("Link.HelpFaq", () => WebLinks.Open(WebLink.Faq)));
        menu.Items.Add(Item("Link.Website", () => WebLinks.Open(WebLink.Website)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Tray.Quit", () => QuitRequested?.Invoke()));
        menu.Opened += (_, _) => RefreshPauseItem();

        _icon = new TaskbarIcon
        {
            ContextMenu = menu,
            NoLeftClickDelay = true,
            ToolTipText = AppInfo.Name,
        };
        _icon.TrayLeftMouseUp += (_, _) => OpenRequested?.Invoke();
        UpdateIcon("…", HeatStatus.Unknown);
        _icon.ForceCreate();

        connection.Updated += Refresh;
        Loc.Instance.PropertyChanged += (_, _) => Refresh();
    }

    private static MenuItem Item(string key, Action onClick, bool bold = false)
    {
        var mi = new MenuItem { FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal };
        mi.SetBinding(HeaderedItemsControl.HeaderProperty, new Binding($"[{key}]") { Source = Loc.Instance });
        mi.Click += (_, _) => onClick();
        return mi;
    }

    private void RefreshPauseItem()
    {
        var paused = _settings.AlertsPausedUntil is { } until && until > DateTimeOffset.Now;
        _pauseItem.Header = paused ? Loc.T("Tray.Resume") : Loc.T("Tray.Pause");
        _pauseItem.ToolTip = paused ? Loc.T("Tray.Paused", Format.Time(_settings.AlertsPausedUntil!.Value)) : null;
    }

    private void TogglePause()
    {
        var paused = _settings.AlertsPausedUntil is { } until && until > DateTimeOffset.Now;
        _settings.AlertsPausedUntil = paused ? null : DateTimeOffset.Now.AddHours(1);
        _settings.Save();
        Log.Info(paused ? "Alerts resumed" : "Alerts paused for 1 hour");
        Refresh();
    }

    public void Refresh()
    {
        var lines = new List<string> { AppInfo.Name };
        switch (_connection.State)
        {
            case ConnectionState.Connected:
                var hottest = _connection.Hottest();
                if (hottest is null)
                {
                    UpdateIcon("–", HeatStatus.Unknown);
                    lines.Add(Loc.T("Tray.NoReadings"));
                }
                else
                {
                    UpdateIcon(Math.Round(Format.ToDisplay(hottest.Temperature!.Value)).ToString("0"), hottest.Status);
                    var top = _connection.Latest!.Statuses
                        .Where(s => s.Temperature is not null && s.Status != HeatStatus.Unknown)
                        .OrderByDescending(s => s.Status).ThenByDescending(s => s.Temperature).Take(3);
                    lines.AddRange(top.Select(s => $"{Format.KindWord(s.Kind)} {Format.Temp(s.Temperature)} · {Format.StatusWord(s.Status)}"));
                }
                // Same honesty as the dashboard headline: say which key part can't be read (e.g. CPU without PawnIO).
                if (TrayMissingLine(_connection.Latest!) is { } missing) lines.Add(missing);
                break;
            case ConnectionState.Connecting:
                UpdateIcon("…", HeatStatus.Unknown);
                lines.Add(Loc.T("Service.Connecting"));
                break;
            default:
                UpdateIcon("!", HeatStatus.Unknown);
                lines.Add(Loc.T("Tray.ServiceDown"));
                break;
        }
        if (_settings.AlertsPausedUntil is { } until && until > DateTimeOffset.Now)
            lines.Add(Loc.T("Tray.Paused", Format.Time(until)));
        var text = string.Join("\n", lines);
        _icon.ToolTipText = text.Length > 127 ? text[..127] : text;   // Windows tooltip limit
    }

    /// <summary>"CPU · No reading" when a key part shown on the dashboard has no temperature; null otherwise.</summary>
    internal static string? TrayMissingLine(PcHeatMonitor.Ipc.SnapshotPayload payload)
    {
        var byId = payload.Snapshot.Components.ToDictionary(c => c.Id);
        var shown = payload.Statuses.Where(s => ViewModels.DashboardViewModel.ShowAsCard(byId.GetValueOrDefault(s.ComponentId)));
        var missing = ViewModels.DashboardViewModel.MissingTemperatures(shown, id => byId.GetValueOrDefault(id));
        return missing.Count == 0 ? null : $"{ViewModels.DashboardViewModel.MissingList(missing)} · {Format.StatusWord(HeatStatus.Unknown)}";
    }

    private System.Drawing.Icon? _currentIcon;

    /// <summary>Redraws the icon only when the text or colour changes (cheap, no flicker).</summary>
    private void UpdateIcon(string text, HeatStatus status)
    {
        var key = $"{text}|{status}";
        if (key == _iconKey) return;
        _iconKey = key;
        // 16/24/32 px drawn separately (crisp digits at 100–200 % scaling), plus 64 px for previews.
        var icon = IconFactory.ToIcon([.. new[] { 16, 24, 32, 64 }.Select(size => CreateIconSource(text, status, size))]);
        _icon.Icon = icon;
        _currentIcon?.Dispose();
        _currentIcon = icon;
        _previewSource = CreateIconSource(text, status, 64);
    }

    private System.Windows.Media.ImageSource? _previewSource;

    /// <summary>
    /// Draws the tray icon ourselves (a frozen plain bitmap). H.NotifyIcon's GeneratedIconSource throws
    /// NotImplementedException when WPF's weak-event cleanup or pixel copying touches it (2.4.1), so we
    /// don't use it anywhere.
    /// </summary>
    public static System.Windows.Media.Imaging.BitmapSource CreateIconSource(string text, HeatStatus status, int size = 64)
    {
        var background = Format.StatusBrush(status);
        // Dark digits on every status colour (contrast ≥ 7:1 on green, yellow, orange, red and grey): readable at 16 px.
        var foreground = new SolidColorBrush(Color.FromRgb(0x0B, 0x0D, 0x10));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(background, null, new Rect(0, 0, size, size), size * 0.19, size * 0.19);
            var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Condensed),
                size * (text.Length >= 3 ? 0.50 : 0.70), foreground, 1.0);
            dc.DrawText(ft, new Point((size - ft.Width) / 2, (size - ft.Height) / 2));
        }
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>
    /// Development only (--dev-tray-preview): renders the current icon at tray size and enlarged, plus the
    /// tooltip text, to a PNG. Windows doesn't let scripts screenshot a tray icon reliably (on Windows 10 new
    /// icons start hidden in the overflow area), so screenshots use this rendering of the real icon source.
    /// </summary>
    public void RenderPreview(string path)
    {
        var copy = _previewSource;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16) };
        foreach (var size in new[] { 16, 32, 64 })
            panel.Children.Add(new System.Windows.Controls.Image
            {
                Source = copy, Width = size, Height = size, Margin = new Thickness(0, 0, 16, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        panel.Children.Add(new Border
        {
            Background = Brushes.White, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = _icon.ToolTipText, Foreground = Brushes.Black, FontFamily = new FontFamily("Segoe UI"), FontSize = 12 },
        });
        var root = new Border { Background = new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)), Child = panel };
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        root.Arrange(new Rect(root.DesiredSize));
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = System.IO.File.Create(path);
        enc.Save(fs);
    }

    public void Dispose()
    {
        _connection.Updated -= Refresh;
        _icon.Dispose();
        _currentIcon?.Dispose();
    }
}

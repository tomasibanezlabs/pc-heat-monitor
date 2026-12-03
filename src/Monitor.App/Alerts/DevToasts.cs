using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Toolkit.Uwp.Notifications;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.Core.Alerts;
using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.App.Alerts;

/// <summary>
/// Development helpers for notifications. Toasts are drawn by Windows, so screenshots use a rendered
/// preview of the same text (never a screen capture), and a real test toast is verified through
/// Windows' notification history API.
/// </summary>
public static class DevToasts
{
    /// <summary>A realistic sample: the throttling GPU from the synthetic scenario.</summary>
    public static Alert Sample() => new(Guid.NewGuid(), DateTimeOffset.Now,
        [new AlertItem(AlertType.Throttling, "/synthetic/gpu/0", "Synthetic GPU 16 GB", ComponentKind.Gpu, 90, 90,
            TimeSpan.FromMinutes(3), HotspotGap: 21, ClockDropPercent: 20)]);

    /// <summary>Number of this app's toasts currently in the Windows notification centre.</summary>
    public static int DeliveredCount() => ToastNotificationManagerCompat.History.GetHistory().Count;

    /// <summary>Renders a toast-like card with the exact title, evidence and buttons a real toast would show.</summary>
    public static void RenderPreview(Alert alert, string path)
    {
        var text = new SolidColorBrush(Color.FromRgb(0xF2, 0xF2, 0xF2));
        var muted = new SolidColorBrush(Color.FromRgb(0xC8, 0xC8, 0xC8));
        var lines = new StackPanel { Margin = new Thickness(16, 14, 16, 12), Width = 364 };
        lines.Children.Add(new TextBlock { Text = Core.AppInfo.Name, Foreground = muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) });
        lines.Children.Add(new TextBlock { Text = AlertText.Title(alert), Foreground = text, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        foreach (var l in AlertText.Evidence(alert).Take(2))
            lines.Children.Add(new TextBlock { Text = l, Foreground = muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var buttons = new UniformGrid { Columns = 2, Margin = new Thickness(0, 12, 0, 0) };
        foreach (var key in new[] { "Toast.ShowMe", "Toast.Snooze" })
            buttons.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)), Margin = new Thickness(key == "Toast.ShowMe" ? 0 : 4, 0, key == "Toast.ShowMe" ? 4 : 0, 0),
                Padding = new Thickness(0, 6, 0, 6),
                Child = new TextBlock { Text = Loc.T(key), Foreground = text, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center },
            });
        lines.Children.Add(buttons);
        var root = new Border { Background = new SolidColorBrush(Color.FromRgb(0x1F, 0x1F, 0x1F)), Child = lines };
        TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
        root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        root.Arrange(new Rect(root.DesiredSize));
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bmp.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}

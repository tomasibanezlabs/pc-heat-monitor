using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PcHeatMonitor.App;

/// <summary>Asks Windows 10 (20H1+) / 11 to draw the window's title bar dark, matching the app theme.</summary>
internal static class DarkTitleBar
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(Window window) =>
        window.SourceInitialized += (_, _) =>
        {
            var on = 1;
            // Ignored on older Windows builds; the title bar then simply stays light.
            _ = DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        };
}

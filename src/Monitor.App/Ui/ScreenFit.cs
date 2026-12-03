using System.Windows;

namespace PcHeatMonitor.App.Ui;

/// <summary>
/// Keeps every window inside the screen's work area (task 07: the footer was clipped on small screens and at
/// 150 % scaling). Sizes are in WPF units, so 800×600 at 150 % is a 533×400 area minus the taskbar.
/// </summary>
public static class ScreenFit
{
    /// <summary>Development only (--dev-size): pretend the work area is this size, to render small-screen screenshots.</summary>
    public static Size? Override { get; set; }

    public static Size WorkArea => Override ?? new Size(SystemParameters.WorkArea.Width, SystemParameters.WorkArea.Height);

    public static void Apply(Window w)
    {
        var a = WorkArea;
        w.MaxWidth = Math.Min(w.MaxWidth, a.Width);
        w.MaxHeight = Math.Min(w.MaxHeight, a.Height);
        w.MinWidth = Clamp(w.MinWidth, a.Width);
        w.MinHeight = Clamp(w.MinHeight, a.Height);
        if (!double.IsNaN(w.Width)) w.Width = Clamp(w.Width, a.Width);
        if (!double.IsNaN(w.Height)) w.Height = Clamp(w.Height, a.Height);
    }

    /// <summary>A size never larger than the space available.</summary>
    internal static double Clamp(double wanted, double available) => Math.Min(wanted, available);
}

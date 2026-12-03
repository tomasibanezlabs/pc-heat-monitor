using PcHeatMonitor.App.Tray;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Tests;

/// <summary>
/// Regression: H.NotifyIcon rejected our RenderTargetBitmap icon ("ImageSource type … is not supported"), so
/// the tray showed no number. The tray now gets a real multi-size .ico through TaskbarIcon.Icon.
/// </summary>
public class TrayIconTests
{
    private static T OnSta<T>(Func<T> f)
    {
        T result = default!;
        Exception? error = null;
        var t = new Thread(() => { try { result = f(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);   // WPF drawing needs an STA thread
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
        return result;
    }

    [Theory]
    [InlineData("72", HeatStatus.Fine)]
    [InlineData("90", HeatStatus.Throttling)]
    [InlineData("101", HeatStatus.Critical)]
    [InlineData("!", HeatStatus.Unknown)]
    public void Tray_icon_is_a_real_windows_icon_at_every_size(string text, HeatStatus status)
    {
        var sizes = OnSta(() =>
        {
            using var icon = IconFactory.ToIcon([.. new[] { 16, 24, 32, 64 }.Select(s => TrayController.CreateIconSource(text, status, s))]);
            return new[] { 16, 24, 32, 64 }.Select(s =>
            {
                using var sized = new System.Drawing.Icon(icon, s, s);
                using var bmp = sized.ToBitmap();
                // The centre has digits or background: never fully transparent.
                return (s, bmp.Width, Alpha: bmp.GetPixel(s / 2, s / 2).A);
            }).ToList();
        });
        Assert.All(sizes, x => Assert.Equal(x.s, x.Width));
        Assert.All(sizes, x => Assert.True(x.Alpha > 0));
    }
}

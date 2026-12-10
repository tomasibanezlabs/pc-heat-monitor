using System.Diagnostics;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.App.Ui;

/// <summary>The only web pages the app links to (task 08). Opened in the default browser; the app itself never makes the request.</summary>
public enum WebLink { Website, Faq, DriverFaq, SpeedTest, AnthropicKeys }

/// <summary>
/// The app's hard-coded list of website links, built from <see cref="AppInfo.WebsiteUrl"/> and, for the speed test,
/// <see cref="AppInfo.SpeedTestUrl"/> (both in Directory.Build.props).
/// No URL comes from settings, files or the pipe: callers pick an enum value, never a string (see SECURITY.md).
/// </summary>
public static class WebLinks
{
    /// <summary>The URL for a link, in the given UI language (the site switches to Spanish with ?lang=es).</summary>
    public static string Url(WebLink link, string language)
    {
        // The speed test is the one page off our site (task 11): its address also comes from Directory.Build.props.
        if (link == WebLink.SpeedTest) return AppInfo.SpeedTestUrl;
        // Task 12: where a user creates their own key for Smarter answers (hard-coded, like every link here).
        if (link == WebLink.AnthropicKeys) return "https://platform.claude.com/settings/keys";
        var query = language == "es" ? "?lang=es" : "";
        var anchor = link switch
        {
            WebLink.Faq => "#faq",
            WebLink.DriverFaq => "#faq-driver",
            _ => "",
        };
        return AppInfo.WebsiteUrl.TrimEnd('/') + "/" + query + anchor;
    }

    /// <summary>Opens the link in the default browser. Failures (no browser) are logged, never shown as a crash.</summary>
    public static void Open(WebLink link)
    {
        var url = Url(link, Loc.Instance.Language);
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Services.Log.Warn($"Couldn't open {url}: {ex.Message}"); }
    }
}

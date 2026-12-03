using System.Net;
using System.Net.Http;
using System.Text.Json;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.App.Services;

public sealed record UpdateResult(bool Ok, string? LatestVersion, bool UpdateAvailable, string? ReleaseUrl);

/// <summary>
/// Opt-in "Check for updates": only when the user presses the button, one GET to the GitHub Releases API for this
/// project. Hardening: HTTPS only, fixed host (api.github.com), no automatic redirects, 10 s timeout, generic
/// User-Agent (nothing about the user or PC), and the release page we offer to open must be on
/// github.com/{owner}/{repo}/releases/ — so a tampered response can't send the user elsewhere.
/// </summary>
public static class UpdateChecker
{
    public static (string Owner, string Repo)? Repository(string? url = null)
    {
        if (!Uri.TryCreate(url ?? AppInfo.RepositoryUrl, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host != "github.com") return null;
        var parts = u.AbsolutePath.Trim('/').Split('/');
        if (parts.Length != 2 || parts[0] == "OWNER") return null;   // placeholder until the repository exists
        return (parts[0], parts[1]);
    }

    public static async Task<UpdateResult> CheckAsync(HttpMessageHandler? handler = null, (string Owner, string Repo)? repository = null)
    {
        if ((repository ?? Repository()) is not var (owner, repo)) return new(false, null, false, null);
        try
        {
            using var http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("PcHeatMonitor-update-check");
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await http.GetAsync($"https://api.github.com/repos/{owner}/{repo}/releases/latest");
            if (resp.StatusCode != HttpStatusCode.OK) return new(false, null, false, null);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            var url = doc.RootElement.TryGetProperty("html_url", out var h) ? h.GetString() : null;
            var expectedPrefix = $"https://github.com/{owner}/{repo}/releases/";
            if (url is null || !url.StartsWith(expectedPrefix, StringComparison.Ordinal)) url = null;
            var latest = tag.TrimStart('v', 'V');
            var newer = IsNewer(latest, AppInfo.Version);
            Log.Info($"Update check: latest {latest}, current {AppInfo.Version}");
            return new(true, latest, newer, url);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            Log.Warn($"Update check failed: {ex.Message}");
            return new(false, null, false, null);
        }
    }

    /// <summary>
    /// Semantic versions: 0.2.0 is newer than 0.2.0-beta.1 (a final release beats its pre-releases), and a
    /// pre-release is never offered over the same or a later final (the "latest" release is never a beta anyway).
    /// </summary>
    internal static bool IsNewer(string latest, string current)
    {
        static (Version? Number, bool Pre) Parse(string v)
        {
            var dash = v.IndexOf('-');
            return (Version.TryParse(dash < 0 ? v : v[..dash], out var n) ? n : null, dash >= 0);
        }
        var (l, lPre) = Parse(latest);
        var (c, cPre) = Parse(current);
        if (l is null || c is null) return false;
        return l > c || (l == c && cPre && !lPre);
    }
}

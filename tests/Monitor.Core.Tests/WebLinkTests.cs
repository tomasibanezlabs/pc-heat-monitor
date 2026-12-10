using System.Text.RegularExpressions;
using System.Xml.Linq;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.Tests;

/// <summary>Task 08 part 3: website links come from one place (Directory.Build.props) and a hard-coded list.</summary>
public class WebLinkTests
{
    private static string Prop(string name) =>
        XDocument.Load(Path.Combine(Repo.Root, "Directory.Build.props")).Root!.Descendants(name).Single().Value.Trim();

    [Fact]
    public void Website_url_comes_from_Directory_Build_props() =>
        Assert.Equal(Prop("WebsiteUrl"), AppInfo.WebsiteUrl);

    [Theory]
    [InlineData(WebLink.Website, "en", "/")]
    [InlineData(WebLink.Faq, "en", "/#faq")]
    [InlineData(WebLink.DriverFaq, "en", "/#faq-driver")]
    [InlineData(WebLink.Faq, "es", "/?lang=es#faq")]
    [InlineData(WebLink.Website, "es", "/?lang=es")]
    public void Every_link_is_built_on_the_website_url(WebLink link, string lang, string tail) =>
        Assert.Equal(AppInfo.WebsiteUrl + tail, WebLinks.Url(link, lang));

    [Fact]
    public void Every_link_is_https_on_the_website() =>
        Assert.All(Enum.GetValues<WebLink>().Where(l => l is not WebLink.SpeedTest and not WebLink.AnthropicKeys),
            l => Assert.StartsWith("https://pcheatmonitor.netlify.app/", WebLinks.Url(l, "en")));

    /// <summary>Task 12: "Get a key from Anthropic" in Settings → Assistant opens Anthropic's own key page (HTTPS).</summary>
    [Fact]
    public void The_key_link_opens_anthropics_own_key_page() =>
        Assert.Equal("https://platform.claude.com/settings/keys", WebLinks.Url(WebLink.AnthropicKeys, "es"));

    [Fact]
    public void The_speed_test_link_comes_from_Directory_Build_props_and_is_https()
    {
        Assert.Equal(Prop("SpeedTestUrl"), WebLinks.Url(WebLink.SpeedTest, "en"));
        Assert.StartsWith("https://", WebLinks.Url(WebLink.SpeedTest, "es"));
        var offenders = Directory.EnumerateFiles(Path.Combine(Repo.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f).Contains("speed.cloudflare.com")).ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void The_app_has_no_other_hard_coded_website_url()
    {
        // The site's address may appear only in Directory.Build.props; app code goes through AppInfo / WebLinks.
        var offenders = Directory.EnumerateFiles(Path.Combine(Repo.Root, "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => (f.EndsWith(".cs") || f.EndsWith(".xaml") || f.EndsWith(".json"))
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"netlify\.app"))
            .ToList();
        Assert.Empty(offenders);
    }

    [Fact]
    public void The_site_has_the_anchors_the_app_links_to()
    {
        var html = File.ReadAllText(Path.Combine(Repo.Root, "site", "index.html"));
        Assert.Contains("id=\"faq\"", html);
        Assert.Contains("id=\"faq-driver\"", html);
        Assert.Contains("lang=", File.ReadAllText(Path.Combine(Repo.Root, "site", "main.js")));
    }
}

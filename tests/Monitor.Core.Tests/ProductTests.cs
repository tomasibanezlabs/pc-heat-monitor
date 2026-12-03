using System.Net;
using System.Net.Http;
using PcHeatMonitor.App.Alerts;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.Alerts;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;
using PcHeatMonitor.Ipc;
using PcHeatMonitor.Service;

namespace PcHeatMonitor.Tests;

public class ReportExporterTests
{
    [Fact]
    public void Report_is_anonymised_but_keeps_the_numbers()
    {
        var p = new SyntheticProvider(SyntheticScenario.ThrottlingGpu);
        var snap = p.At(400) with
        {
            Components = p.At(400).Components.Select(c => c with { Name = c.Kind == ComponentKind.Gpu ? "Alex's RTX 4090 Founders" : c.Name }).ToList(),
        };
        var statuses = new StatusEvaluator().Evaluate(snap);
        var payload = new SnapshotPayload(snap, statuses, [], new ServiceInfo("0.1.0", "LibreHardwareMonitor", DateTimeOffset.UnixEpoch, true, ["NotElevated"]),
            [new ProgramUsage("Secret Project.exe", ["secret.exe"], 50)]);
        var episode = new HeatEpisode(snap.Components[1].Id, "Alex's RTX 4090 Founders", ComponentKind.Gpu, snap.Timestamp.AddMinutes(-5), snap.Timestamp, 90,
            HeatStatus.Throttling, 120, 0, TopPrograms: [new ProgramUsage("Secret Project", ["secret.exe"], 80)]);
        var tip = new Finding("WhoHeatedItUp", snap.Components[1].Id, ComponentKind.Gpu, TipSeverity.Info, TipSafety.SafeForAnyone, episode.Start, episode.End,
            [new EvidenceItem("ProgramShare", [EvidenceArg.T("Secret Project"), EvidenceArg.Pct(80), EvidenceArg.T("secret.exe")])], [EvidenceArg.T("Alex's RTX 4090 Founders")]);
        var alert = new AlertRecord(new Alert(Guid.NewGuid(), snap.Timestamp, [new AlertItem(AlertType.Throttling, snap.Components[1].Id, "Alex's RTX 4090 Founders", ComponentKind.Gpu, 90, 90)]));

        var json = ReportExporter.Build(payload, [episode], [tip], [alert], new AppSettings(), snap.Timestamp);

        Assert.DoesNotContain("Alex", json);
        Assert.DoesNotContain("RTX", json);
        Assert.DoesNotContain("Secret", json);
        Assert.DoesNotContain("secret.exe", json);
        Assert.DoesNotContain(Environment.UserName, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.MachineName, json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"Gpu 1\"", json);
        Assert.Contains("\"throttledSeconds\": 120", json);
        Assert.Contains("80", json);   // numbers kept
    }
}

[Collection("Localization")]   // switches the shared °C/°F setting
public class FormatUnitsTests
{
    [Fact]
    public void Fahrenheit_converts_temperatures_and_differences_differently()
    {
        try
        {
            Format.Fahrenheit = false;
            Assert.Equal("90 °C", Format.Temp(90));
            Format.Fahrenheit = true;
            Assert.Equal("194 °F", Format.Temp(90));     // 90 × 9/5 + 32
            Assert.Equal("18 °F", Format.Delta(10));     // a 10 °C gap is an 18 °F gap (no +32)
            Assert.Equal(32, Format.ToDisplay(0));
        }
        finally { Format.Fahrenheit = false; }
    }
}

public class ServiceConfigTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(30, 30)]
    [InlineData(1000, 365)]
    public void Retention_is_clamped(int configured, int used)
    {
        var o = new ServiceConfig { HistoryRetentionDays = configured }.HistoryOptions();
        Assert.Equal(TimeSpan.FromDays(used), o.MinuteRetention);
        Assert.Equal(TimeSpan.FromDays(used), o.EpisodeRetention);
    }

    [Fact]
    public void Only_real_account_sids_are_allowed_on_the_pipe()
    {
        var c = new ServiceConfig { AllowedUserSids = ["S-1-1-0", "S-1-5-32-545", "S-1-5-11", "not a sid", "S-1-5-21-1-2-3-1001"] };
        Assert.Equal(["S-1-5-21-1-2-3-1001"], c.AllowedSids().Select(s => s.Value));
    }
}

public class UpdateCheckerTests
{
    private sealed class FakeHandler(HttpStatusCode code, string body) : HttpMessageHandler
    {
        public Uri? Requested;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requested = request.RequestUri;
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task Newer_release_is_offered_with_its_page()
    {
        var h = new FakeHandler(HttpStatusCode.OK, """{"tag_name":"v9.9.9","html_url":"https://github.com/someone/pc-heat-monitor/releases/tag/v9.9.9"}""");
        var r = await UpdateChecker.CheckAsync(h, ("someone", "pc-heat-monitor"));
        Assert.True(r.Ok);
        Assert.True(r.UpdateAvailable);
        Assert.Equal("9.9.9", r.LatestVersion);
        Assert.Equal("https://github.com/someone/pc-heat-monitor/releases/tag/v9.9.9", r.ReleaseUrl);
        Assert.Equal("https://api.github.com/repos/someone/pc-heat-monitor/releases/latest", h.Requested!.ToString());
    }

    [Fact]
    public async Task A_release_link_outside_the_project_is_never_offered()
    {
        var h = new FakeHandler(HttpStatusCode.OK, """{"tag_name":"v9.9.9","html_url":"https://evil.example/download.exe"}""");
        var r = await UpdateChecker.CheckAsync(h, ("someone", "pc-heat-monitor"));
        Assert.True(r.UpdateAvailable);
        Assert.Null(r.ReleaseUrl);
    }

    [Fact]
    public async Task Same_version_or_a_redirect_is_not_an_update()
    {
        var same = await UpdateChecker.CheckAsync(new FakeHandler(HttpStatusCode.OK, $$"""{"tag_name":"v{{PcHeatMonitor.Core.AppInfo.Version}}","html_url":"https://github.com/someone/pc-heat-monitor/releases/tag/x"}"""), ("someone", "pc-heat-monitor"));
        Assert.True(same.Ok);
        Assert.False(same.UpdateAvailable);
        var redirect = await UpdateChecker.CheckAsync(new FakeHandler(HttpStatusCode.MovedPermanently, ""), ("someone", "pc-heat-monitor"));
        Assert.False(redirect.Ok);
    }

    [Theory]
    [InlineData("0.2.0", "0.2.0-beta.1", true)]    // the final release beats its beta
    [InlineData("0.1.0", "0.2.0-beta.1", false)]   // a beta user isn't sent back to 0.1.0
    [InlineData("0.2.1", "0.2.0", true)]
    [InlineData("0.2.0", "0.2.0", false)]
    [InlineData("0.3.0-beta.1", "0.2.0", true)]
    [InlineData("nonsense", "0.2.0", false)]
    public void Versions_compare_like_semver(string latest, string current, bool newer) =>
        Assert.Equal(newer, UpdateChecker.IsNewer(latest, current));

    [Fact]
    public void Repository_url_is_parsed_and_placeholder_is_rejected()
    {
        // The placeholder (before the repository existed) and anything not on github.com mean "no update check".
        Assert.Null(UpdateChecker.Repository("https://github.com/OWNER/pc-heat-monitor"));
        Assert.Null(UpdateChecker.Repository("https://example.com/a/b"));
        Assert.Null(UpdateChecker.Repository("http://github.com/a/b"));
        // The real value from Directory.Build.props.
        Assert.Equal(("tomasibanezlabs", "pc-heat-monitor"), UpdateChecker.Repository());
    }
}

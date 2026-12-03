using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using PcHeatMonitor.App.Drivers;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.Tests;

/// <summary>
/// PawnIO from the installer and the app's [Install driver] (task 07). Nothing here touches the network, the
/// registry or runs a real installer: every dependency is a fake.
/// </summary>
[Collection("Localization")]   // switches the shared language
public sealed class PawnIOTests : IDisposable
{
    private static readonly byte[] Setup = "pretend this is PawnIO_setup.exe"u8.ToArray();
    private static readonly string SetupHash = Convert.ToHexStringLower(SHA256.HashData(Setup));
    private readonly string _work = Path.Combine(Path.GetTempPath(), "pawnio-test-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _ran = [];

    public void Dispose()
    {
        if (Directory.Exists(_work)) Directory.Delete(_work, true);
    }

    private sealed class FakeHttp(Func<HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(respond());
        }
    }

    private static FakeHttp Serves(byte[] body) => new(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });

    private PawnIOSetup Setup_(HttpMessageHandler http, bool installed = false, int installerExit = 0, string? hash = null) =>
        new(http, () => installed, path =>
        {
            Assert.Equal(Setup, File.ReadAllBytes(path));   // the checked bytes are what runs
            _ran.Add(path);
            return installerExit;
        }, () => { Directory.CreateDirectory(_work); return _work; })
        { Url = "https://example.test/PawnIO_setup.exe", Sha256 = hash ?? SetupHash };

    [Fact]
    public async Task Missing_driver_is_downloaded_checked_and_installed()
    {
        var code = await Setup_(Serves(Setup)).InstallAsync(TestContext.Current.CancellationToken);
        Assert.Equal(PawnIOSetup.ExitOk, code);
        Assert.Single(_ran);
        Assert.False(Directory.Exists(_work));   // the downloaded copy is removed afterwards
        Assert.Equal(PawnIOState.Installed, PawnIOSetup.StateFor(code));
    }

    [Fact]
    public async Task Already_installed_skips_download_and_install()
    {
        var http = Serves(Setup);
        Assert.Equal(PawnIOSetup.ExitOk, await Setup_(http, installed: true).InstallAsync(TestContext.Current.CancellationToken));
        Assert.Equal(0, http.Calls);
        Assert.Empty(_ran);
    }

    [Fact]
    public async Task Restart_required_is_passed_on()
    {
        var code = await Setup_(Serves(Setup), installerExit: 3010).InstallAsync(TestContext.Current.CancellationToken);
        Assert.Equal(PawnIOSetup.ExitRestartRequired, code);
        Assert.Equal(PawnIOState.RestartPending, PawnIOSetup.StateFor(code));
    }

    [Fact]
    public async Task No_internet_is_a_download_failure_and_nothing_runs()
    {
        var offline = new FakeHttp(() => throw new HttpRequestException("No such host is known"));
        var code = await Setup_(offline).InstallAsync(TestContext.Current.CancellationToken);
        Assert.Equal(PawnIOSetup.ExitDownloadFailed, code);
        Assert.Empty(_ran);
        Assert.Equal(PawnIOState.DownloadFailed, PawnIOSetup.StateFor(code));

        var notFound = new FakeHttp(() => new HttpResponseMessage(HttpStatusCode.NotFound));
        Assert.Equal(PawnIOSetup.ExitDownloadFailed, await Setup_(notFound).InstallAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Hash_mismatch_never_runs_the_file()
    {
        var code = await Setup_(Serves([.. Setup, 0x00])).InstallAsync(TestContext.Current.CancellationToken);
        Assert.Equal(PawnIOSetup.ExitHashMismatch, code);
        Assert.Empty(_ran);
        Assert.Equal(PawnIOState.HashMismatch, PawnIOSetup.StateFor(code));
        // An empty or malformed pin is never "a match".
        Assert.Equal(PawnIOSetup.ExitHashMismatch, await Setup_(Serves(Setup), hash: "").InstallAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Installer_error_is_reported_as_failed()
    {
        var code = await Setup_(Serves(Setup), installerExit: 1603).InstallAsync(TestContext.Current.CancellationToken);
        Assert.Equal(PawnIOSetup.ExitInstallFailed, code);
        Assert.Equal(PawnIOState.InstallFailed, PawnIOSetup.StateFor(code));
    }

    [Fact]
    public void Card_state_follows_the_system()
    {
        Assert.Equal(PawnIOState.Installed, PawnIOSetup.StateFor(cpuTemperatureMissing: false, pawnIOInstalled: false));
        Assert.Equal(PawnIOState.Missing, PawnIOSetup.StateFor(cpuTemperatureMissing: true, pawnIOInstalled: false));
        Assert.Equal(PawnIOState.RestartPending, PawnIOSetup.StateFor(cpuTemperatureMissing: true, pawnIOInstalled: true));
    }

    [Fact]
    public void Card_after_install_attempt()
    {
        Assert.Equal(PawnIOState.Missing, DashboardViewModel.AfterInstall(null));                       // UAC declined
        Assert.Equal(PawnIOState.RestartPending, DashboardViewModel.AfterInstall(PawnIOState.Installed));
        Assert.Equal(PawnIOState.DownloadFailed, DashboardViewModel.AfterInstall(PawnIOState.DownloadFailed));
        // A failure stays visible until the system says otherwise; once the CPU reads, the card goes away.
        Assert.Equal(PawnIOState.HashMismatch, DashboardViewModel.Resolve(PawnIOState.Missing, PawnIOState.HashMismatch));
        Assert.Equal(PawnIOState.Installed, DashboardViewModel.Resolve(PawnIOState.Installed, PawnIOState.HashMismatch));
        Assert.Equal(PawnIOState.Missing, DashboardViewModel.Resolve(PawnIOState.Missing, null));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    public void Every_card_state_has_its_own_text(string lang)
    {
        var before = Loc.Instance.Language;
        try
        {
            Loc.Instance.SetLanguage(lang);
            var states = new[] { PawnIOState.Missing, PawnIOState.Installing, PawnIOState.RestartPending, PawnIOState.DownloadFailed, PawnIOState.HashMismatch, PawnIOState.InstallFailed };
            var texts = states.Select(DashboardViewModel.DriverTextFor).ToList();
            Assert.Equal(texts.Count, texts.Distinct().Count());
            Assert.All(texts, t => Assert.DoesNotContain("Driver.", t));   // no missing key
        }
        finally { Loc.Instance.SetLanguage(before); }
    }

    [Fact]
    public void Pinned_download_is_the_official_release_with_a_full_sha256()
    {
        var (version, url, sha) = AppInfo.PawnIO;
        Assert.Equal($"https://github.com/namazso/PawnIO.Setup/releases/download/{version}/PawnIO_setup.exe", url);
        Assert.Matches("^[0-9a-f]{64}$", sha);
    }
}

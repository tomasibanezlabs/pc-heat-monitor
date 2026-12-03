using PcHeatMonitor.App.Alerts;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.Core.Alerts;
using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Tests;

[Collection("Localization")]   // switches the shared language: don't run in parallel with other language tests
public class AlertTextTests
{
    private static readonly DateTimeOffset T0 = new(2026, 2, 1, 20, 0, 0, TimeSpan.Zero);

    public static TheoryData<string, AlertType> Cases()
    {
        var d = new TheoryData<string, AlertType>();
        foreach (var lang in Loc.Languages)
            foreach (var t in Enum.GetValues<AlertType>()) d.Add(lang, t);
        return d;
    }

    private static AlertItem Item(AlertType t) => new(t, "/gpu/0", "GPU", ComponentKind.Gpu, 87, 90, TimeSpan.FromMinutes(3),
        HotspotGap: 25, ClockDropPercent: 20, Rise: 28);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_alert_type_has_a_title_and_evidence_with_numbers_in_both_languages(string lang, AlertType type)
    {
        try
        {
            Loc.Instance.SetLanguage(lang);
            var a = new Alert(Guid.NewGuid(), T0, [Item(type)]);
            var title = AlertText.Title(a);
            var evidence = string.Join(" ", AlertText.Evidence(a));
            Assert.DoesNotContain("⟦", title + evidence);
            Assert.False(string.IsNullOrWhiteSpace(title));
            Assert.Matches(@"\d", evidence);   // evidence first: never a notification without a number
        }
        finally { Loc.Instance.SetLanguage("en"); }
    }

    [Fact]
    public void Gpu_hot_evidence_reads_like_the_spec()
    {
        Loc.Instance.SetLanguage("en");
        var line = AlertText.Line(Item(AlertType.Hot) with { ClockDropPercent = null });
        Assert.Equal("87 °C for 3 min · limit 90 °C · hotspot 25 °C above core", line);
        Assert.Equal("Your GPU is hot", AlertText.Title(new Alert(Guid.NewGuid(), T0, [Item(AlertType.Hot)])));
    }

    [Fact]
    public void Merged_and_held_alerts_name_every_part()
    {
        Loc.Instance.SetLanguage("en");
        var items = new[] { Item(AlertType.Hot), Item(AlertType.Hot) with { ComponentId = "/cpu/0", Kind = ComponentKind.Cpu } };
        Assert.Equal("Several parts are hot: GPU, CPU", AlertText.Title(new Alert(Guid.NewGuid(), T0, items)));
        Assert.StartsWith("While you were in fullscreen", AlertText.Title(new Alert(Guid.NewGuid(), T0, items, HeldSummary: true)));
        Assert.Equal(2, AlertText.Evidence(new Alert(Guid.NewGuid(), T0, items)).Count());
    }
}

public sealed class AlertHistoryTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("phm-alerts-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Alerts_feedback_and_snooze_survive_a_reload()
    {
        var path = Path.Combine(_dir, "alerts.json");
        var h = new AlertHistory(path);
        var a = new Alert(Guid.NewGuid(), DateTimeOffset.Now, [new AlertItem(AlertType.Throttling, "/gpu/0", "GPU", ComponentKind.Gpu, 90, 90, TimeSpan.FromMinutes(2), ClockDropPercent: 20)]);
        h.Add(a);
        h.SetFeedback(a.Id, AlertFeedback.Useful);
        h.MarkSnoozed(a.Id);

        var reloaded = Assert.Single(new AlertHistory(path).Recent());
        Assert.Equal(AlertFeedback.Useful, reloaded.Feedback);
        Assert.True(reloaded.Snoozed);
        Assert.Equal(20, Assert.Single(reloaded.Alert.Items).ClockDropPercent);
    }

    [Fact]
    public void Choosing_the_same_feedback_again_clears_it()
    {
        var h = new AlertHistory(Path.Combine(_dir, "a.json"));
        var a = new Alert(Guid.NewGuid(), DateTimeOffset.Now, [new AlertItem(AlertType.Hot, "/gpu/0", "GPU", ComponentKind.Gpu, 87, 90)]);
        h.Add(a);
        h.SetFeedback(a.Id, AlertFeedback.NotUseful);
        h.SetFeedback(a.Id, AlertFeedback.NotUseful);
        Assert.Equal(AlertFeedback.None, h.Recent()[0].Feedback);
    }

    [Fact]
    public void A_corrupt_file_starts_empty_instead_of_crashing()
    {
        var path = Path.Combine(_dir, "bad.json");
        File.WriteAllText(path, "{ nope");
        Assert.Empty(new AlertHistory(path).Recent());
    }
}

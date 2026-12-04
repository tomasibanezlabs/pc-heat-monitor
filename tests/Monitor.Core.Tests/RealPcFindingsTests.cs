using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.Tests;

/// <summary>Task 07, Part B findings on the real PC (beta.1): fixed in 0.2.0-beta.2.</summary>
[Collection("Localization")]   // switches the shared language
public class RealPcFindingsTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static ComponentSnapshot Board(params double[] fans) => new("/lpc/0", "ASUS PRIME A520M-K", ComponentKind.Motherboard,
    [
        new SensorReading("/lpc/0/temperature/1", "Temperature #1", SensorKind.Temperature, 37, SensorRole.BoardTemp),
        .. fans.Select((rpm, i) => new SensorReading($"/lpc/0/fan/{i}", $"Fan #{i + 1}", SensorKind.Fan, rpm, SensorRole.CaseFan)),
    ]);

    private static ComponentStatus Evaluate(ComponentSnapshot c) => new StatusEvaluator().Evaluate(new Snapshot(T0, [c])).Single();

    [Fact]
    public void Board_card_shows_the_spinning_fan_not_the_first_empty_header()
    {
        // This PC: Fan #1 is an empty header (0 RPM), Fan #2 spins at ~1620 RPM.
        Assert.Equal(1620, Evaluate(Board(0, 1620, 0, 0)).Fan);
        Assert.Equal(0, Evaluate(Board(0, 0)).Fan);
        Assert.Null(Evaluate(Board()).Fan);
    }

    [Fact]
    public void A_temperature_without_a_limit_gets_no_no_reading_badge()
    {
        var board = Board(1620);
        var card = new ComponentCardViewModel(board.Id);
        card.Update(Evaluate(board), board);
        Assert.Equal(HeatStatus.Unknown, card.Status);
        Assert.Equal("", card.StatusWord);
        Assert.NotEqual("—", card.Temperature);

        // A part with no temperature at all still says "No reading".
        var cpu = new ComponentSnapshot("/cpu/0", "Ryzen", ComponentKind.Cpu,
            [new SensorReading("/cpu/0/temperature/0", "Core (Tctl/Tdie)", SensorKind.Temperature, null, SensorRole.CpuPackageTemp)]);
        var cpuCard = new ComponentCardViewModel(cpu.Id);
        cpuCard.Update(Evaluate(cpu), cpu);
        Assert.NotEqual("", cpuCard.StatusWord);
    }

    [Theory]
    [InlineData("en", "warm")]
    [InlineData("es", "tibio")]
    public void Warm_headline_names_the_part_and_never_says_running_cool(string lang, string word)
    {
        var before = Loc.Instance.Language;
        try
        {
            Loc.Instance.SetLanguage(lang);
            var warm = new ComponentStatus("/cpu/0", "Ryzen", ComponentKind.Cpu, HeatStatus.Warm, StatusReason.ApproachingLimit, 78, null, SensorRole.CpuPackageTemp, null, null, null, null, null);
            var text = DashboardViewModel.SummaryFor(warm);
            Assert.NotEqual(Loc.T("Summary.AllFine"), text);
            Assert.Contains("CPU", text);
            Assert.Contains(word, text);
            Assert.Contains("78", text);
            Assert.Equal(Loc.T("Summary.AllFine"), DashboardViewModel.SummaryFor(warm with { Status = HeatStatus.Fine }));
        }
        finally { Loc.Instance.SetLanguage(before); }
    }

    [Fact]
    public void A_short_hot_episode_is_measured_in_seconds_not_rounded_to_zero_minutes()
    {
        var claude = new ProgramUsage("Claude Code", ["dotnet.exe"], 84, 0);
        var ctx = Ctx.Run(SyntheticScenario.HealthyIdle, 60) with
        {
            Episodes = [new HeatEpisode("/cpu/0", "Ryzen 5 5600GT", ComponentKind.Cpu, Ctx.T0.AddSeconds(-25), Ctx.T0, 88, HeatStatus.Hot, 0, 0, TopPrograms: [claude])],
        };
        var f = Ctx.Tips(ctx).Single(x => x.RuleId == "WhoHeatedItUp");
        var duration = f.Evidence.Single(e => e.Key == "Episode").Args[0];
        Assert.Equal(EvidenceUnit.Seconds, duration.Unit);
        Assert.Equal(25, duration.Number);
    }
}

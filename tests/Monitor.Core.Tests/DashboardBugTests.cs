using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.Tests;

/// <summary>Task 07, Part C: dashboard bugs seen on the test PC.</summary>
public class DashboardBugTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    [Fact]
    public void Parts_with_score_zero_are_not_ranked_as_stressed()
    {
        // A cool NVMe and a cool CPU, nothing hot in the window: no "most stressed" list at all.
        var snap = new Snapshot(T0,
        [
            new ComponentSnapshot("/nvme/0", "NVMe", ComponentKind.Storage,
                [new SensorReading("/nvme/0/temperature/0", "Temperature", SensorKind.Temperature, 35, SensorRole.StorageTemp)]),
            new ComponentSnapshot("/cpu/0", "CPU", ComponentKind.Cpu,
                [new SensorReading("/cpu/0/temperature/0", "Core (Tctl/Tdie)", SensorKind.Temperature, 40, SensorRole.CpuPackageTemp)]),
        ]);
        var st = new StatusEvaluator().Evaluate(snap);
        var history = st.ToDictionary(s => s.ComponentId,
            s => (IReadOnlyList<HistoryPoint>)[new HistoryPoint(T0, s.Temperature, s.Temperature, s.Temperature, 5, s.Status)]);
        Assert.Empty(StressScore.Rank(st, history, [], T0.AddHours(-1), 1));
    }

    [Theory]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]    // "Don't show again"
    [InlineData(false, true, false, false)]  // alerts off: nothing to warn about
    [InlineData(true, false, false, false)]  // notifications allowed
    public void Notifications_off_line_shows_only_when_it_matters(bool alerts, bool blocked, bool dismissed, bool shown) =>
        Assert.Equal(shown, DashboardViewModel.ShowNotificationsOff(alerts, blocked, dismissed));
}

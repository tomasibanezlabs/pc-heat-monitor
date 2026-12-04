using System.Globalization;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Tests;

/// <summary>
/// History chart units and line (task 07, bug seen on the test PC: the Memory chart showed "100°, 80°…" for a
/// % metric and drew no line, because history stores temperature and RAM has none).
/// </summary>
[Collection("Localization")]   // switches the shared °C/°F setting
public class ChartTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static ComponentStatus StatusOf(ComponentKind kind, params SensorReading[] sensors)
    {
        var snap = new Snapshot(T0, [new ComponentSnapshot("/x/0", "Part", kind, sensors)]);
        return Assert.Single(new StatusEvaluator().Evaluate(snap));
    }

    private static ComponentCardViewModel Card(ComponentStatus s)
    {
        var card = new ComponentCardViewModel(s.ComponentId);
        card.Update(s, null);
        return card;
    }

    [Fact]
    public void Memory_history_is_plotted_as_percent_with_a_line()
    {
        var memory = StatusOf(ComponentKind.Memory, new SensorReading("/ram/load/0", "Memory", SensorKind.Load, 66, SensorRole.MemoryLoad));
        var card = Card(memory);
        Assert.Equal(ChartMetric.Percent, DashboardViewModel.MetricFor(card));

        // What the service returns for RAM: no temperature, load only.
        var points = Enumerable.Range(0, 5).Select(i => new HistoryPoint(T0.AddSeconds(i), null, null, null, 60 + i, HeatStatus.Fine)).ToList();
        var series = ChartScale.Series(points, ChartMetric.Percent);
        Assert.All(series, p => Assert.NotNull(p.Avg));            // there is a line to draw
        Assert.Equal(64, series[^1].Avg);
        Assert.Equal((0d, 100d, 25d), ChartScale.Axis([60, 64], ChartMetric.Percent));
        Assert.Equal("100%", ChartScale.AxisLabel(100, ChartMetric.Percent, CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Cpu_without_its_driver_shows_load_not_an_empty_temperature_chart()
    {
        var cpu = StatusOf(ComponentKind.Cpu,
            new SensorReading("/cpu/temperature/0", "Core (Tctl/Tdie)", SensorKind.Temperature, null, SensorRole.CpuPackageTemp),
            new SensorReading("/cpu/load/0", "CPU Total", SensorKind.Load, 12, SensorRole.CpuTotalLoad));
        Assert.Equal(ChartMetric.Percent, DashboardViewModel.MetricFor(Card(cpu)));
    }

    [Fact]
    public void Temperature_history_keeps_degrees_and_its_scale()
    {
        var cpu = StatusOf(ComponentKind.Cpu,
            new SensorReading("/cpu/temperature/0", "Core (Tctl/Tdie)", SensorKind.Temperature, 61, SensorRole.CpuPackageTemp));
        Assert.Equal(ChartMetric.Temperature, DashboardViewModel.MetricFor(Card(cpu)));

        var points = new[] { new HistoryPoint(T0, 55, 61, 70, 30, HeatStatus.Fine) };
        var series = ChartScale.Series(points, ChartMetric.Temperature);
        Assert.Equal(61, series[0].Avg);
        // Task 08: the axis names its unit ("80 °C" / "176 °F"), not a bare degree sign.
        Assert.Equal($"80{Format.Nb}{Format.Unit}", ChartScale.AxisLabel(80, ChartMetric.Temperature, CultureInfo.InvariantCulture));
        var (lo, hi, _) = ChartScale.Axis([55, 70, 95], ChartMetric.Temperature);
        Assert.True(lo <= 55 && hi >= 95);
    }

    [Fact]
    public void Temperature_series_converts_to_fahrenheit_when_chosen()
    {
        var before = Format.Fahrenheit;
        try
        {
            Format.Fahrenheit = true;
            var series = ChartScale.Series([new HistoryPoint(T0, 50, 50, 50, null, HeatStatus.Fine)], ChartMetric.Temperature);
            Assert.Equal(122, series[0].Avg!.Value, 3);
            // Percent never converts.
            Assert.Equal(40, ChartScale.Series([new HistoryPoint(T0, null, null, null, 40, HeatStatus.Fine)], ChartMetric.Percent)[0].Avg);
        }
        finally { Format.Fahrenheit = before; }
    }
}

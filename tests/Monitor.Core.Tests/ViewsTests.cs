using System.Xml.Linq;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Tests;

/// <summary>
/// Task 09: Simple and Detailed must be clearly different. Simple: status line, "What's using your PC", small tiles,
/// at most two tips, a link to details. Detailed: the key-number strip, full cards, history, most stressed, episodes,
/// every tip and the alert list.
/// </summary>
[Collection("Localization")]
public class ViewsTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    private static XElement Dashboard() =>
        XDocument.Load(Path.Combine(Repo.Root, "src", "Monitor.App", "MainWindow.xaml")).Root!;

    /// <summary>The panel shown only in one view: Visibility="{Binding IsSimple|IsDetailed, …}".</summary>
    private static XElement ViewPanel(XElement root, string view) =>
        Assert.Single(root.Descendants(X + "StackPanel"), e => (string?)e.Attribute("Visibility") == $"{{Binding {view}, Converter={{StaticResource BoolVis}}}}");

    [Fact]
    public void Detailed_alone_has_history_most_stressed_episodes_and_full_cards()
    {
        var root = Dashboard();
        var simple = ViewPanel(root, "IsSimple").ToString();
        var detailed = ViewPanel(root, "IsDetailed").ToString();
        foreach (var only in new[] { "HistoryChart", "StressRows", "Episodes", "CardTemplate", "TipsSection", "Stress.Explain" })
        {
            Assert.Contains(only, detailed);
            Assert.DoesNotContain(only, simple);
        }
        foreach (var only in new[] { "TileTemplate", "SimpleTips", "SeeDetails_Click" })
        {
            Assert.Contains(only, simple);
            Assert.DoesNotContain(only, detailed);
        }
    }

    [Fact]
    public void Both_views_start_with_whats_using_your_pc_and_only_Detailed_has_the_number_strip()
    {
        var root = Dashboard();
        var live = root.Descendants(X + "StackPanel")
            .Single(e => (string?)e.Attribute("Visibility") == "{Binding ShowCards, Converter={StaticResource BoolVis}}");
        var first = live.Elements().First();
        Assert.Contains("TopAppTemplate", first.ToString());             // the widget comes first, outside both view panels
        var strip = root.Descendants(X + "ItemsControl").Single(e => (string?)e.Attribute("ItemsSource") == "{Binding KeyNumbers}");
        Assert.Equal("{Binding IsDetailed, Converter={StaticResource BoolVis}}", (string?)strip.Attribute("Visibility"));
        var alerts = root.Descendants(X + "Border").Single(e => (string?)e.Attribute(XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml") + "Name") == "AlertsSection");
        Assert.Equal("{Binding IsDetailed, Converter={StaticResource BoolVis}}", (string?)alerts.Attribute("Visibility"));
    }

    private static (ComponentStatus Status, ComponentSnapshot Snapshot) Part(string id, string name, ComponentKind kind, params SensorReading[] sensors)
    {
        var c = new ComponentSnapshot(id, name, kind, sensors);
        return (Assert.Single(new StatusEvaluator().Evaluate(new Snapshot(T0, [c]))), c);
    }

    [Fact]
    public void The_number_strip_shows_cpu_temp_load_clock_power_ssd_ram_and_fan()
    {
        Loc.Instance.SetLanguage("en");
        var parts = new[]
        {
            Part("/cpu/0", "Ryzen", ComponentKind.Cpu,
                new("/cpu/t", "Tctl", SensorKind.Temperature, 61, SensorRole.CpuPackageTemp),
                new("/cpu/l", "Total", SensorKind.Load, 12, SensorRole.CpuTotalLoad),
                new("/cpu/c", "Core 1", SensorKind.Clock, 4070, SensorRole.CpuCoreClock),
                new("/cpu/p", "Package", SensorKind.Power, 45, SensorRole.CpuPackagePower)),
            Part("/nvme/0", "NVMe", ComponentKind.Storage, new SensorReading("/nvme/t", "Temp", SensorKind.Temperature, 39, SensorRole.StorageTemp)),
            Part("/ram", "Memory", ComponentKind.Memory,
                new("/ram/l", "Load", SensorKind.Load, 58, SensorRole.MemoryLoad),
                new("/ram/u", "Used", SensorKind.Data, 9.0, SensorRole.MemoryUsed),
                new("/ram/a", "Available", SensorKind.Data, 6.3, SensorRole.MemoryAvailable)),
            Part("/mb", "Board", ComponentKind.Motherboard, new SensorReading("/mb/f", "Fan #1", SensorKind.Fan, 1718, SensorRole.CaseFan)),
        };
        var strip = DashboardViewModel.KeyNumbersFor([.. parts.Select(p => p.Status)], id => parts.First(p => p.Snapshot.Id == id).Snapshot);
        Assert.Equal(["CPU", "SSD", "RAM", "Fan"], strip.Select(k => k.Label));
        Assert.Contains("61", strip[0].Value);
        Assert.Contains("12", strip[0].Value);
        Assert.Contains("GHz", strip[0].Value);
        Assert.Contains("45", strip[0].Value);
        Assert.Contains("15.3", strip[2].Value);   // used + available = total
        Assert.Contains("1,718", strip[3].Value);
    }

    [Fact]
    public void Integrated_graphics_get_no_tile_in_Simple()
    {
        var (s, c) = Part("/gpu-amd/0", "AMD Radeon(TM) Graphics", ComponentKind.Gpu,
            new SensorReading("/gpu/l", "D3D 3D", SensorKind.Load, 2, SensorRole.GpuLoad),
            new SensorReading("/gpu/v", "GPU Memory Total", SensorKind.SmallData, 512, SensorRole.GpuVramTotal));
        var card = new ComponentCardViewModel(s.ComponentId);
        card.Update(s, c);
        Assert.False(card.ShowTile);
    }
}

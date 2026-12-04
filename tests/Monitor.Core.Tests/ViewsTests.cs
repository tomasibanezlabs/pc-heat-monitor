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
    public void Detailed_alone_has_history_most_stressed_and_episodes()
    {
        var root = Dashboard();
        var detailed = ViewPanel(root, "IsDetailed").ToString();
        foreach (var only in new[] { "HistoryChart", "StressRows", "Episodes", "Stress.Explain" })
            Assert.Contains(only, detailed);
        Assert.DoesNotContain("CardTemplate", detailed);                      // the cards are shared, not Detailed-only
        Assert.DoesNotContain("TileTemplate", root.ToString());               // one card for both views (task 10)
    }

    private static List<XElement> LiveContent(XElement root) =>
        root.Descendants(X + "StackPanel")
            .Single(e => (string?)e.Attribute("Visibility") == "{Binding ShowCards, Converter={StaticResource BoolVis}}")
            .Elements().ToList();

    [Fact]
    public void Parts_come_first_then_tips_then_a_quiet_apps_line_and_no_number_strip()
    {
        var root = Dashboard();
        var live = LiveContent(root);
        Assert.Equal("PartCards", (string?)live[0].Attribute(XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml") + "Name"));
        // Busy program: right under the parts. Quiet: after the tips.
        Assert.Equal("{Binding TopAppsAttention, Converter={StaticResource BoolVis}}", (string?)live[1].Attribute("Visibility"));
        Assert.Equal("{Binding ShowSimpleTips, Converter={StaticResource BoolVis}}", (string?)live[2].Attribute("Visibility"));
        Assert.Equal("{Binding ShowDetailedTips, Converter={StaticResource BoolVis}}", (string?)live[3].Attribute("Visibility"));
        Assert.Equal("{Binding TopAppsQuiet, Converter={StaticResource BoolVis}}", (string?)live[4].Attribute("Visibility"));
        Assert.DoesNotContain("KeyNumbers", root.ToString());                 // the strip repeated the cards
        Assert.DoesNotContain("Initial", root.ToString());                    // no letter avatars
        var alerts = root.Descendants(X + "Border").Single(e => (string?)e.Attribute(XNamespace.Get("http://schemas.microsoft.com/winfx/2006/xaml") + "Name") == "AlertsSection");
        Assert.Equal("{Binding IsDetailed, Converter={StaticResource BoolVis}}", (string?)alerts.Attribute("Visibility"));
    }

    [Theory]
    [InlineData(952, 5, false, 5)]   // 1024×768 window, Simple: five parts in one row
    [InlineData(952, 5, true, 4)]    // Detailed: wider cards, same size everywhere
    [InlineData(1850, 4, true, 4)]   // maximized: never more columns than cards
    [InlineData(300, 5, false, 1)]
    [InlineData(952, 0, false, 1)]
    public void Cards_per_row_fit_the_window(double width, int cards, bool detailed, int expected) =>
        Assert.Equal(expected, PcHeatMonitor.App.Ui.CardColumnsConverter.Columns(width, cards, detailed));

    [Theory]
    [InlineData(0.0, false, false)]
    [InlineData(0.2, false, false)]
    [InlineData(3.0, false, true)]
    [InlineData(0.0, true, true)]
    public void Gpu_share_shows_only_when_used_or_with_a_graphics_card(double gpu, bool dedicated, bool shown) =>
        Assert.Equal(shown, DashboardViewModel.ShowGpu(gpu, dedicated));

    private static (ComponentStatus Status, ComponentSnapshot Snapshot) Part(string id, string name, ComponentKind kind, params SensorReading[] sensors)
    {
        var c = new ComponentSnapshot(id, name, kind, sensors);
        return (Assert.Single(new StatusEvaluator().Evaluate(new Snapshot(T0, [c]))), c);
    }

    [Fact]
    public void Cards_have_a_friendly_title_the_model_as_subtitle_and_one_plain_line()
    {
        Loc.Instance.SetLanguage("en");
        var (s, c) = Part("/nvme/0", "Samsung SSD 980 PRO 1TB with a long model name", ComponentKind.Storage,
            new SensorReading("/nvme/t", "Temperature", SensorKind.Temperature, 39, SensorRole.StorageTemp, new SensorLimit(70, null, LimitSource.Default)),
            new SensorReading("/nvme/l", "Used Space", SensorKind.Load, 41, SensorRole.StorageActivity));
        var card = new ComponentCardViewModel(s.ComponentId);
        card.Update(s, c);
        Assert.Equal("Storage", card.CardTitle);
        Assert.Equal("Samsung SSD 980 PRO 1TB with a long model name", card.Model);   // whole, wrapped in the UI
        Assert.Equal("Plenty of room", card.PlainLine);
        Assert.NotEqual("", card.Headroom);                                   // Detailed's small lines: the limit
    }

    [Fact]
    public void Cards_keep_a_fixed_order_by_kind()
    {
        var kinds = new[] { ComponentKind.Motherboard, ComponentKind.Memory, ComponentKind.Storage, ComponentKind.Gpu, ComponentKind.Cpu };
        Assert.Equal([ComponentKind.Cpu, ComponentKind.Gpu, ComponentKind.Storage, ComponentKind.Memory, ComponentKind.Motherboard],
            kinds.OrderBy(DashboardViewModel.KindOrder));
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
        Assert.True(card.IsIntegrated);
        Assert.Equal(Loc.T("Simple.IntegratedGpu"), card.PlainLine);         // no "No reading" look
        Assert.Equal("", card.Note);
    }
}

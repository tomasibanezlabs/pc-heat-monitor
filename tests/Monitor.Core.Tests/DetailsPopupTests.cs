using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Core.Providers;

namespace PcHeatMonitor.Tests;

/// <summary>Task 12: the Details pop-up groups sensors in plain headings, in natural order, with raw names under Advanced.</summary>
public class DetailsPopupTests
{
    private static ComponentSnapshot Part(ComponentKind kind) =>
        new SyntheticProvider(SyntheticScenario.HealthyIdle).At(120).Components.First(c => c.Kind == kind);

    private static GroupSpec Group(IReadOnlyList<GroupSpec> g, string key, bool advanced = false) =>
        Assert.Single(g, x => x.TitleKey == $"Details.Group.{key}" && x.Advanced == advanced);

    [Fact]
    public void Names_sort_naturally()
    {
        string[] names = ["Core #10", "Core #2", "Core #1", "Core #12", "Core #11", "CPU Total", "Core #3"];
        Assert.Equal(["Core #1", "Core #2", "Core #3", "Core #10", "Core #11", "Core #12", "CPU Total"],
            names.Order(NaturalComparer.Instance));
        Assert.True(NaturalComparer.Instance.Compare("GPU Memory 2", "GPU Memory 10") < 0);
        Assert.Equal(0, NaturalComparer.Instance.Compare("Fan #01", "Fan #1"));
    }

    [Fact]
    public void Cpu_groups_are_temperature_load_clocks_power_limits_with_a_core_grid()
    {
        var g = PartDetailsViewModel.Build(Part(ComponentKind.Cpu));
        Assert.Equal(["Temperature", "Load", "Clocks", "Power", "Limits"],
            g.Where(x => !x.Advanced).Select(x => x.TitleKey["Details.Group.".Length..]));

        var load = Group(g, "Load");
        Assert.Equal("CPU Total", Assert.Single(load.Rows).Name);
        Assert.Equal(Enumerable.Range(1, SyntheticProvider.CoreCount).Select(i => $"#{i}"), load.Cells.Select(c => c.Name));
        Assert.All(load.Cells, c => Assert.InRange(c.Fraction ?? -1, 0, 1));

        var clocks = Group(g, "Clocks");
        Assert.EndsWith("#avgclock", Assert.Single(clocks.Rows).Key);   // keys, not text: other tests switch the language
        Assert.Equal(SyntheticProvider.CoreCount, clocks.Cells.Count);
        Assert.DoesNotContain(clocks.Cells.Concat(clocks.Rows), r => r.Name.Contains("Effective"));

        Assert.Contains("MHz", clocks.Cells[0].Value);
        var limit = Assert.Single(Group(g, "Limits").Rows);
        Assert.Equal("/synthetic/cpu/0/temperature/0#limit", limit.Key);
        Assert.Contains("Core (Tctl/Tdie)", limit.Name);
    }

    [Fact]
    public void Effective_clocks_and_voltages_go_under_Advanced()
    {
        var g = PartDetailsViewModel.Build(Part(ComponentKind.Cpu));
        var effective = Group(g, "Clocks", advanced: true);
        Assert.Equal(SyntheticProvider.CoreCount, effective.Cells.Count);
        Assert.Single(Group(g, "Voltages", advanced: true).Rows);
        Assert.DoesNotContain(g, x => x.TitleKey == "Details.Group.Voltages" && !x.Advanced);
    }

    [Fact]
    public void Gpu_engine_names_are_hidden_under_Advanced()
    {
        var g = PartDetailsViewModel.Build(Part(ComponentKind.Gpu));
        var normal = g.Where(x => !x.Advanced).SelectMany(x => x.Rows.Concat(x.Cells)).Select(r => r.Name).ToList();
        Assert.DoesNotContain(normal, n => n.StartsWith("D3D"));
        Assert.Equal(["D3D 3D", "D3D Copy", "D3D Video Decode"], Group(g, "Load", advanced: true).Rows.Select(r => r.Name));
        Assert.Contains("GPU Core", Group(g, "Load").Rows.Select(r => r.Name));
        Assert.Equal(2, Group(g, "Memory").Rows.Count);   // video memory used / total
        Assert.Single(Group(g, "Fans").Rows);
        Assert.Equal(3, Group(g, "Limits").Rows.Count);
        Assert.Empty(g.SelectMany(x => x.Cells));          // no per-core grid on a GPU
    }

    [Fact]
    public void Memory_is_one_usage_group_and_the_board_shows_fans_and_temperatures()
    {
        var mem = PartDetailsViewModel.Build(Part(ComponentKind.Memory));
        Assert.Equal(3, Group(mem, "Usage").Rows.Count);
        Assert.Single(mem);

        var board = PartDetailsViewModel.Build(Part(ComponentKind.Motherboard));
        Assert.Single(Group(board, "Fans").Rows);
        Assert.Single(Group(board, "Temperature").Rows);

        var ssd = PartDetailsViewModel.Build(Part(ComponentKind.Storage));
        Assert.Single(Group(ssd, "Activity").Rows);
    }

    [Fact]
    public void Live_values_update_the_same_rows_without_rebuilding()
    {
        var vm = new PartDetailsViewModel();
        vm.Open("/synthetic/cpu/0");
        var p = new SyntheticProvider(SyntheticScenario.AiJob);
        vm.Apply(PartDetailsViewModel.Build(p.At(100).Components[0]));
        var groups = vm.Groups;
        var rows = vm.Groups.SelectMany(g => g.Rows.Concat(g.Cells)).ToList();
        var before = rows.Select(r => r.Value).ToList();

        vm.Apply(PartDetailsViewModel.Build(p.At(400).Components[0]));
        Assert.Same(groups, vm.Groups);   // same objects: the list doesn't redraw, scroll position stays
        Assert.NotEqual(before, rows.Select(r => r.Value).ToList());   // …but the values moved
    }

    [Fact]
    public void Internet_details_have_connection_speed_quality_and_drops()
    {
        var tracker = new NetworkTracker();
        var t0 = DateTimeOffset.UnixEpoch.AddDays(20000);
        var provider = new SyntheticNetworkProvider(NetworkScenario.Good, t0);
        NetworkState st = NetworkState.Empty;
        for (var t = 0; t < 70; t++) st = tracker.Update(provider.Read(t0.AddSeconds(t))).State;
        var g = PartDetailsViewModel.BuildInternet(st, "1.1.1.1");
        Assert.Equal(["Connection", "Speed", "Quality", "Drops"], g.Select(x => x.TitleKey["Details.Group.".Length..]));
        Assert.Contains(g[0].Rows, r => r.Key == "net#signal" && r.Fraction is > 0.7);
        Assert.Contains("Mbps", g[1].Rows[0].Value);
        Assert.DoesNotContain(g.SelectMany(x => x.Rows), r => r.Value.Contains(SyntheticNetworkProvider.SyntheticName));
    }
}

using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.Tests;

/// <summary>Task 08: the Simple dashboard's plain words, the history gap label and the tip that ignores our own process.</summary>
[Collection("Localization")]   // reads texts in the shared language
public class FriendlyViewTests
{
    [Fact]
    public void Parts_get_friendly_names_with_ssd_detection()
    {
        Loc.Instance.SetLanguage("en");
        Assert.Equal("Processor (CPU)", Friendly.Title(ComponentKind.Cpu, "/amdcpu/0", "AMD Ryzen 5"));
        Assert.Equal("Memory (RAM)", Friendly.Title(ComponentKind.Memory, "/ram", "Generic Memory"));
        Assert.True(Friendly.IsSsd("/nvme/0", "T-FORCE TM8FFE512G"));
        Assert.True(Friendly.IsSsd("/hdd/1", "Samsung SSD 870"));
        Assert.False(Friendly.IsSsd("/hdd/0", "WDC WD10EZEX"));
    }

    [Fact]
    public void Headroom_bar_is_clamped_and_absent_without_a_limit()
    {
        Assert.Equal(0.5, Friendly.Fraction(45, 90));
        Assert.Equal(1, Friendly.Fraction(120, 95));
        Assert.Equal(0.02, Friendly.Fraction(0, 95));
        Assert.Null(Friendly.Fraction(35, null));
        Assert.Null(Friendly.Fraction(null, 95));
    }

    [Fact]
    public void Stress_score_becomes_words_and_every_level_is_translated()
    {
        try
        {
            foreach (var lang in new[] { "en", "es" })
            {
                Loc.Instance.SetLanguage(lang);
                var words = new[] { Friendly.StressLevel(0), Friendly.StressLevel(10), Friendly.StressLevel(300) };
                Assert.Equal(3, words.Distinct().Count());
                Assert.All(words, w => Assert.DoesNotContain("Stress.Level", w));
                foreach (var s in Enum.GetValues<HeatStatus>()) Assert.DoesNotContain("Plain.", Friendly.Line(s));
            }
        }
        finally { Loc.Instance.SetLanguage("en"); }
    }

    [Fact]
    public void Only_wide_history_gaps_are_labelled()
    {
        var gaps = ChartScale.LabelledGaps([(0, 100), (120, 200), (400, 500)], 90).ToList();
        Assert.Equal([(200d, 400d)], gaps);
        Assert.Empty(ChartScale.LabelledGaps([(0, 100)], 90));
    }

    [Theory]
    [InlineData("PcHeatMonitor.exe", true)]
    [InlineData("PcHeatMonitor.Service.exe", true)]
    [InlineData("PC Heat Monitor", true)]
    [InlineData("Claude Code", false)]
    [InlineData("chrome.exe", false)]
    public void The_monitor_never_blames_itself(string name, bool own) =>
        Assert.Equal(own, WhoHeatedItUpRule.IsOwnProcess(name));
}

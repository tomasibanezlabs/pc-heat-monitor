using System.Text.Json;

namespace PcHeatMonitor.Tests;

/// <summary>Both dictionaries have the same keys and no empty values. (tools/check-strings.ps1 also checks usage.)</summary>
[Collection("Localization")]   // switches the shared language
public class LocalizationTests
{
    private static Dictionary<string, string> Load(string lang) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(Repo.Root, "src", "Monitor.App", "Localization", $"Strings.{lang}.json")))!;

    [Fact]
    public void English_and_Spanish_have_the_same_keys()
    {
        var en = Load("en"); var es = Load("es");
        Assert.Empty(en.Keys.Except(es.Keys));
        Assert.Empty(es.Keys.Except(en.Keys));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("es")]
    public void No_empty_values(string lang) => Assert.All(Load(lang), kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), kv.Key));

    /// <summary>
    /// Regression: MSBuild once treated "Strings.en.json" as an "en" culture resource and moved it into a
    /// satellite assembly, so the app crashed at startup. The dictionaries must be in the main assembly.
    /// </summary>
    [Fact]
    public void Dictionaries_are_embedded_in_the_app_and_switch_live()
    {
        var names = typeof(App.Localization.Loc).Assembly.GetManifestResourceNames();
        Assert.Contains("Strings.en.json", names);
        Assert.Contains("Strings.es.json", names);

        var loc = App.Localization.Loc.Instance;
        var raised = 0;
        loc.PropertyChanged += (_, _) => raised++;
        try
        {
            loc.SetLanguage("es");
            Assert.Equal(Load("es")["App.Tagline"], loc["App.Tagline"]);
            loc.SetLanguage("en");
            Assert.Equal(Load("en")["App.Tagline"], loc["App.Tagline"]);
            Assert.True(raised >= 2);
            Assert.Equal("⟦No.Such.Key⟧", loc["No.Such.Key"]);
        }
        finally { loc.SetLanguage("en"); }
    }

    [Fact]
    public void Format_placeholders_match()
    {
        var en = Load("en"); var es = Load("es");
        foreach (var (key, value) in en)
            Assert.Equal(Placeholders(value), Placeholders(es[key]));

        static string[] Placeholders(string s) =>
            System.Text.RegularExpressions.Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Order().ToArray();
    }
}

using System.Text.RegularExpressions;
using System.Xml.Linq;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.Tests;

/// <summary>Name, version and repo URL live only in Directory.Build.props.</summary>
public class VersionSingleSourceTests
{
    private static XElement Props => XDocument.Load(Path.Combine(Repo.Root, "Directory.Build.props")).Root!;
    private static string Prop(string name) => Props.Descendants(name).Single().Value.Trim();

    [Fact]
    public void AppInfo_matches_Directory_Build_props()
    {
        Assert.Equal(Prop("Product"), AppInfo.Name);
        Assert.Equal(Prop("Version"), AppInfo.Version);
        Assert.Equal(Prop("RepositoryUrl"), AppInfo.RepositoryUrl);
    }

    [Fact]
    public void Version_is_semver() => Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?$", AppInfo.Version);

    [Fact]
    public void No_project_file_overrides_the_version()
    {
        var offenders = Directory.EnumerateFiles(Repo.Root, "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), @"<(Version|AssemblyVersion|FileVersion|InformationalVersion|Product)>"))
            .ToList();
        Assert.Empty(offenders);
    }
}

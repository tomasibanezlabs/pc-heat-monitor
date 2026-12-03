namespace PcHeatMonitor.Tests;

/// <summary>A clock the test controls.</summary>
internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

/// <summary>Points the app's log at a temp folder for the whole test run (never the user's real log).</summary>
internal static class TestLog
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Redirect() =>
        App.Services.Log.Folder = Directory.CreateTempSubdirectory("phm-test-logs-").FullName;
}

internal static class Repo
{
    /// <summary>The repository root (the folder holding global.json).</summary>
    public static string Root { get; } = Find();

    private static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "global.json"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found");
    }
}

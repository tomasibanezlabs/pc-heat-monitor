using PcHeatMonitor.App.Services;

namespace PcHeatMonitor.Tests;

/// <summary>Task 07, Part D: unhandled errors are logged without personal data.</summary>
public class CrashSafetyTests
{
    [Fact]
    public void Crash_log_has_no_user_folder_user_name_or_pc_name()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Exception ex;
        try { throw new IOException($"Could not open {Path.Combine(profile, "AppData", "Local", "x.db")} on {Environment.MachineName} for {Environment.UserName}"); }
        catch (IOException e) { ex = e; }

        var line = Log.Scrub(CrashGuard.Describe("UI", ex));
        Assert.Contains("System.IO.IOException", line);
        Assert.Contains("%USERPROFILE%", line);
        Assert.DoesNotContain(profile, line, StringComparison.OrdinalIgnoreCase);
        if (Environment.UserName.Length >= 3) Assert.DoesNotContain(Environment.UserName, line, StringComparison.OrdinalIgnoreCase);
        if (Environment.MachineName.Length >= 3) Assert.DoesNotContain(Environment.MachineName, line, StringComparison.OrdinalIgnoreCase);
    }
}

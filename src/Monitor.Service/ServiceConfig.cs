using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using PcHeatMonitor.Core;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Service;

/// <summary>
/// %ProgramData%\PcHeatMonitor\service.json, written by the installer (admin) and only writable by admins.
/// It is the only input the elevated service reads besides sensors; the pipe can't change it.
/// </summary>
public sealed record ServiceConfig
{
    /// <summary>SIDs allowed to connect to the pipe (the installing user). SYSTEM is always allowed.</summary>
    public List<string> AllowedUserSids { get; init; } = [];

    /// <summary>Optional replacements for default limits, e.g. { "CpuPackageTemp": 90 }.</summary>
    public Dictionary<SensorRole, double> LimitOverrides { get; init; } = new();

    /// <summary>How long 1-minute history and episodes are kept (1–365 days; 1-second data is always 24 h).</summary>
    public int HistoryRetentionDays { get; init; } = 30;

    public static string DefaultPath => Path.Combine(AppInfo.ServiceDataFolder, "service.json");

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }

    public Core.History.HistoryOptions HistoryOptions()
    {
        var days = Math.Clamp(HistoryRetentionDays, 1, 365);
        return new Core.History.HistoryOptions { MinuteRetention = TimeSpan.FromDays(days), EpisodeRetention = TimeSpan.FromDays(days) };
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        WriteIndented = true,
    };

    public static ServiceConfig Load(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<ServiceConfig>(File.ReadAllText(path), Json) ?? new() : new();

    public IEnumerable<SecurityIdentifier> AllowedSids()
    {
        foreach (var s in AllowedUserSids)
        {
            SecurityIdentifier? sid = null;
            try { sid = new SecurityIdentifier(s); } catch (ArgumentException) { }
            // Only real user accounts (S-1-5-21-…): never Everyone, Users, Network and similar groups.
            if (sid is not null && sid.IsAccountSid()) yield return sid;
        }
    }

    public LimitOverrides Overrides() => new() { Warning = new(LimitOverrides) };
}

/// <summary>How the service was started.</summary>
public sealed record RunMode(bool AsWindowsService, bool Dev, string DataFolder)
{
    public static RunMode From(string[] args, bool isWindowsService)
    {
        var dev = !isWindowsService || args.Contains("--dev");
        var folder = dev ? Path.Combine(AppInfo.UserDataFolder, "dev-service") : AppInfo.ServiceDataFolder;
        return new RunMode(isWindowsService, dev, folder);
    }
}

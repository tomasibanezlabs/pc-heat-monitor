using System.IO;
using System.Text.Json;
using PcHeatMonitor.Core;

namespace PcHeatMonitor.App.Services;

/// <summary>The app's own settings, in %LOCALAPPDATA%\PcHeatMonitor\settings.json. Task 03/05 add more.</summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "en";
    public bool Fahrenheit { get; set; }
    public bool WelcomeSeen { get; set; }
    public bool StartWithWindows { get; set; } = true;
    public DateTimeOffset? AlertsPausedUntil { get; set; }
    /// <summary>"Don't show again" on the dashboard's notifications-off line (Settings → Alerts still says it).</summary>
    public bool HideNotificationsOffBanner { get; set; }
    public Core.Alerts.AlertSettings Alerts { get; set; } = Core.Alerts.AlertSettings.Recommended;
    public Core.Tips.TipSettings Tips { get; set; } = Core.Tips.TipSettings.Recommended;

    public static string FilePath => Path.Combine(AppInfo.UserDataFolder, "settings.json");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new() : new();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Settings unreadable, using defaults: {ex.Message}");
            return new();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Couldn't save settings: {ex.Message}");
        }
    }
}

/// <summary>Minimal local log file (%LOCALAPPDATA%\PcHeatMonitor\logs\app.log), rotated at 1 MB.</summary>
public static class Log
{
    /// <summary>Settable for tests only, so they never write into the user's real log.</summary>
    public static string Folder { get; internal set; } = Path.Combine(AppInfo.UserDataFolder, "logs");
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var path = Path.Combine(Folder, "app.log");
                if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024) File.Move(path, path + ".1", overwrite: true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

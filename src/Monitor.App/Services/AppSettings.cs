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
    /// <summary>Dashboard view: Simple (default, plain language) or Detailed (every number). Task 08.</summary>
    public bool DetailedView { get; set; }
    public Core.Alerts.AlertSettings Alerts { get; set; } = Core.Alerts.AlertSettings.Recommended;
    public Core.Tips.TipSettings Tips { get; set; } = Core.Tips.TipSettings.Recommended;
    /// <summary>Internet monitor (task 11). "Also check the internet itself" is off by default.</summary>
    public Core.Network.NetworkSettings Network { get; set; } = Core.Network.NetworkSettings.Recommended;
    /// <summary>"Ask about your PC" (task 12). The key itself is never here: see Assistant.KeyStore.</summary>
    public Assistant.AssistantSettings Assistant { get; set; } = new();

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

    /// <summary>
    /// Logs never hold personal data: the profile folder, user name and PC name are replaced (exception
    /// messages and stack traces often contain the profile folder's path).
    /// </summary>
    public static string Scrub(string text)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3) text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        if (Environment.UserName.Length >= 3) text = text.Replace(Environment.UserName, "<user>", StringComparison.OrdinalIgnoreCase);
        if (Environment.MachineName.Length >= 3) text = text.Replace(Environment.MachineName, "<pc>", StringComparison.OrdinalIgnoreCase);
        return text;
    }

    private static void Write(string level, string message)
    {
        message = Scrub(message);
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

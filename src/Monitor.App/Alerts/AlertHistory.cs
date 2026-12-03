using System.IO;
using System.Text.Json;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core;
using PcHeatMonitor.Core.Alerts;
using PcHeatMonitor.Core.Providers;

namespace PcHeatMonitor.App.Alerts;

public enum AlertFeedback { None, Useful, NotUseful }

/// <summary>One delivered alert, with what the user did about it. Stored only on this PC.</summary>
public sealed record AlertRecord(Alert Alert, bool Snoozed = false, AlertFeedback Feedback = AlertFeedback.None);

/// <summary>
/// Alert history in %LOCALAPPDATA%\PcHeatMonitor\alerts.json (last 500 alerts / 90 days). The 👍/👎 feedback
/// is kept to tune the thresholds (task 04); it never leaves the PC.
/// </summary>
public sealed class AlertHistory(string? path = null)
{
    private readonly string _path = path ?? Path.Combine(AppInfo.UserDataFolder, "alerts.json");
    private readonly List<AlertRecord> _records = Load(path ?? Path.Combine(AppInfo.UserDataFolder, "alerts.json"));

    public event Action? Changed;

    public IReadOnlyList<AlertRecord> Recent(int count = 20) =>
        _records.OrderByDescending(r => r.Alert.Time).Take(count).ToList();

    public void Add(Alert a)
    {
        _records.Add(new AlertRecord(a));
        var cutoff = DateTimeOffset.Now.AddDays(-90);
        _records.RemoveAll(r => r.Alert.Time < cutoff);
        if (_records.Count > 500) _records.RemoveRange(0, _records.Count - 500);
        Save();
    }

    public void MarkSnoozed(Guid id) => Update(id, r => r with { Snoozed = true });

    public void SetFeedback(Guid id, AlertFeedback f) => Update(id, r => r with { Feedback = r.Feedback == f ? AlertFeedback.None : f });

    private void Update(Guid id, Func<AlertRecord, AlertRecord> change)
    {
        var i = _records.FindIndex(r => r.Alert.Id == id);
        if (i < 0) return;
        _records[i] = change(_records[i]);
        Save();
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_records, SnapshotJson.Options));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Couldn't save alert history: {ex.Message}");
        }
        Changed?.Invoke();
    }

    private static List<AlertRecord> Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<List<AlertRecord>>(File.ReadAllText(path), SnapshotJson.Options) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            Log.Warn($"Alert history unreadable, starting empty: {ex.Message}");
            return [];
        }
    }
}

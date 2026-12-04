using System.IO;
using System.Text.Json;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.App.Tips;

public enum TipFeedback { None, Useful, NotRight }

/// <summary>A tip as seen over time: the latest finding, when it was first/last seen, and the user's feedback.</summary>
public sealed record TipRecord(Finding Latest, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, TipFeedback Feedback = TipFeedback.None);

/// <summary>
/// Tips seen recently, in %LOCALAPPDATA%\PcHeatMonitor\tips.json (30 days / 200 tips), with "Useful / Not right"
/// feedback used to tune thresholds. Local only. Saved when the set of tips changes or every 2 minutes, not every second.
/// </summary>
public sealed class TipsHistory(string? path = null)
{
    private readonly string _path = path ?? Path.Combine(AppInfo.UserDataFolder, "tips.json");
    private Dictionary<string, TipRecord>? _records;
    private DateTimeOffset _lastSave;

    private Dictionary<string, TipRecord> Records => _records ??= Load(_path);

    public event Action? Changed;

    /// <summary>Records what the engine found now; returns true if a new tip appeared.</summary>
    public bool Observe(IReadOnlyList<Finding> findings, DateTimeOffset now)
    {
        var added = false;
        foreach (var f in findings)
        {
            if (Records.TryGetValue(f.Key, out var r)) Records[f.Key] = r with { Latest = f, LastSeen = now };
            else { Records[f.Key] = new TipRecord(f, now, now); added = true; }
        }
        if (added || now - _lastSave > TimeSpan.FromMinutes(2)) Save(now);
        if (added) Changed?.Invoke();
        return added;
    }

    /// <summary>Tips seen in the last day that aren't current any more, newest first. Per-program tips live only next
    /// to their program in "What's using your PC", so they're not listed here.</summary>
    public IReadOnlyList<TipRecord> Recent(IReadOnlyCollection<string> currentKeys, DateTimeOffset now, int max = 10) =>
        Records.Values.Where(r => !currentKeys.Contains(r.Latest.Key) && now - r.LastSeen < TimeSpan.FromDays(1)
                                  && !IsProgramTip(r.Latest))
            .OrderByDescending(r => r.LastSeen).Take(max).ToList();

    public TipFeedback FeedbackFor(string key) => Records.TryGetValue(key, out var r) ? r.Feedback : TipFeedback.None;

    public void SetFeedback(string key, TipFeedback f)
    {
        if (!Records.TryGetValue(key, out var r)) return;
        Records[key] = r with { Feedback = r.Feedback == f ? TipFeedback.None : f };
        // Rule only: a per-program tip's key holds the program name, which never goes into logs.
        Log.Info($"Tip feedback: {(IsProgramTip(r.Latest) ? r.Latest.RuleId : key)} = {Records[key].Feedback}");
        Save(DateTimeOffset.Now);
        Changed?.Invoke();
    }

    /// <summary>A "What's using your PC" tip (task 09): its key holds a program name.</summary>
    public static bool IsProgramTip(Finding f) => f.RuleId.StartsWith("Program.", StringComparison.Ordinal);

    private void Save(DateTimeOffset now)
    {
        _lastSave = now;
        var cutoff = now.AddDays(-30);
        foreach (var k in Records.Where(kv => kv.Value.LastSeen < cutoff).Select(kv => kv.Key).ToList()) Records.Remove(k);
        while (Records.Count > 200) Records.Remove(Records.MinBy(kv => kv.Value.LastSeen).Key);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Records.Values.ToList(), SnapshotJson.Options));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Couldn't save tips: {ex.Message}");
        }
    }

    private static Dictionary<string, TipRecord> Load(string path)
    {
        try
        {
            var list = File.Exists(path) ? JsonSerializer.Deserialize<List<TipRecord>>(File.ReadAllText(path), SnapshotJson.Options) ?? [] : [];
            return list.GroupBy(r => r.Latest.Key).ToDictionary(g => g.Key, g => g.Last());
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            Log.Warn($"Tips history unreadable, starting empty: {ex.Message}");
            return [];
        }
    }
}

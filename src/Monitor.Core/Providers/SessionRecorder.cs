using System.Text.Json;
using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Providers;

/// <summary>
/// Writes snapshots to a JSON Lines file that <see cref="ReplayProvider"/> can play back.
/// Privacy: snapshots hold sensor values, hardware model names and generic sensor ids only; no serial
/// numbers, user names, paths or process names. <see cref="Anonymise"/> can also replace hardware
/// model names with generic ones before a recording is shared or committed.
/// </summary>
public sealed class SessionRecorder : IDisposable
{
    private readonly StreamWriter _writer;
    private readonly bool _anonymise;

    public SessionRecorder(string path, bool anonymise = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _writer = new StreamWriter(path, append: false) { AutoFlush = true };
        _anonymise = anonymise;
        _writer.WriteLine($"# {AppInfo.Name} {AppInfo.Version} recording, one snapshot per line");
    }

    public void Append(Snapshot snapshot) =>
        _writer.WriteLine(JsonSerializer.Serialize(_anonymise ? Anonymise(snapshot) : snapshot, SnapshotJson.Options));

    /// <summary>Replaces component names with "CPU 1", "GPU 1", "Storage 2"… keeping kinds, sensors and values.</summary>
    public static Snapshot Anonymise(Snapshot s)
    {
        var counters = new Dictionary<ComponentKind, int>();
        var comps = s.Components.Select(c =>
        {
            counters[c.Kind] = counters.GetValueOrDefault(c.Kind) + 1;
            return c with { Name = $"{c.Kind} {counters[c.Kind]}" };
        }).ToList();
        return s with { Components = comps };
    }

    public void Dispose() => _writer.Dispose();
}

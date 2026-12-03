using System.Text.Json;
using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Providers;

/// <summary>
/// Plays back a recorded session (JSON Lines, one <see cref="Snapshot"/> per line, written by
/// <see cref="SessionRecorder"/>). Each <see cref="Sample"/> call returns the next recorded snapshot,
/// re-stamped relative to when the replay started, so a bug seen once can be replayed forever.
/// </summary>
public sealed class ReplayProvider : ISensorProvider
{
    private readonly IReadOnlyList<Snapshot> _frames;
    private readonly bool _loop;
    private readonly DateTimeOffset _replayStart;
    private int _index;

    public ReplayProvider(string path, bool loop = true, TimeProvider? time = null)
        : this(Load(path), Path.GetFileName(path), loop, time) { }

    public ReplayProvider(IReadOnlyList<Snapshot> frames, string label, bool loop = true, TimeProvider? time = null)
    {
        if (frames.Count == 0) throw new ArgumentException("A replay needs at least one snapshot.", nameof(frames));
        _frames = frames;
        _loop = loop;
        _replayStart = (time ?? TimeProvider.System).GetUtcNow();
        Name = $"Replay: {label}";
    }

    public string Name { get; }
    public int FrameCount => _frames.Count;

    /// <summary>True once a non-looping replay has returned its last frame (it then keeps returning it).</summary>
    public bool Finished { get; private set; }

    public Snapshot Sample()
    {
        var frame = _frames[_index];
        var offset = frame.Timestamp - _frames[0].Timestamp;
        if (_index + 1 < _frames.Count) _index++;
        else if (_loop) _index = 0;
        else Finished = true;
        return frame with { Timestamp = _replayStart + offset };
    }

    public void Dispose() { }

    /// <summary>Reads a JSON Lines replay file. Blank lines and lines starting with '#' are skipped.</summary>
    public static IReadOnlyList<Snapshot> Load(string path)
    {
        var frames = new List<Snapshot>();
        var lineNo = 0;
        foreach (var line in File.ReadLines(path))
        {
            lineNo++;
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#')) continue;
            try
            {
                frames.Add(JsonSerializer.Deserialize<Snapshot>(line, SnapshotJson.Options)
                           ?? throw new InvalidDataException("null snapshot"));
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException($"{Path.GetFileName(path)} line {lineNo}: {ex.Message}", ex);
            }
        }
        return frames;
    }
}

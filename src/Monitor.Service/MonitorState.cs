using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;
using PcHeatMonitor.Ipc;
using PcHeatMonitor.Service.Processes;

namespace PcHeatMonitor.Service;

/// <summary>
/// The service's state: latest snapshot + statuses, history and episodes (with "who heated it up").
/// Written by the sampling loop, read by pipe requests; one lock keeps it simple (work per call is milliseconds).
/// </summary>
public sealed class MonitorState(HistoryStore history, ServiceInfo info) : IDisposable
{
    private readonly object _lock = new();
    private readonly EpisodeDetector _episodes = new();
    private readonly Dictionary<string, ProgramAccumulator> _episodePrograms = new();
    // "What's using your PC": each program's use averaged over the last 10 samples (20 s) so bars don't jump.
    private readonly Core.Programs.ProgramSmoother _recentPrograms = new(10);
    private SnapshotPayload? _latest;
    private DateTimeOffset _lastMaintenance = DateTimeOffset.MinValue;

    public ServiceInfo Info { get; private set; } = info;

    public void Update(Snapshot snapshot, IReadOnlyList<ComponentStatus> statuses, IReadOnlyList<string> warnings, ProgramSample? programs = null)
    {
        lock (_lock)
        {
            history.Append(snapshot.Timestamp, statuses);

            var closed = _episodes.Update(snapshot.Timestamp, statuses);
            var open = _episodes.OpenEpisodes();
            foreach (var e in open)
                if (!_episodePrograms.ContainsKey(e.ComponentId)) _episodePrograms[e.ComponentId] = new ProgramAccumulator();
            if (programs is not null)
            {
                foreach (var acc in _episodePrograms.Values) acc.Add(programs);
                _recentPrograms.Add(programs.Programs.Select(t => new ProgramUsage(t.Program, t.Processes, t.CpuPercent, t.GpuPercent, t.MemoryMb)).ToList());
            }
            foreach (var e in closed)
            {
                var top = _episodePrograms.Remove(e.ComponentId, out var acc) ? acc.Top() : null;
                history.AddEpisode(e with { TopPrograms = top });
            }

            Info = Info with { Warnings = warnings };
            var openWithPrograms = open.Select(e => e with { TopPrograms = _episodePrograms.GetValueOrDefault(e.ComponentId)?.Top() }).ToList();
            _latest = new SnapshotPayload(snapshot, statuses, openWithPrograms, Info, RecentTopPrograms());
            if (snapshot.Timestamp - _lastMaintenance > TimeSpan.FromHours(1))
            {
                history.Maintain(snapshot.Timestamp);
                _lastMaintenance = snapshot.Timestamp;
            }
        }
    }

    /// <summary>Average use per program over the last ~20 s (dashboard, "hot at idle"); the monitor itself never listed.</summary>
    private IReadOnlyList<ProgramUsage> RecentTopPrograms() => _recentPrograms.Average(10);

    /// <summary>The pipe handler. Read-only: every branch only reads state.</summary>
    public PipeResponse Handle(PipeRequest r)
    {
        lock (_lock)
        {
            var now = _latest?.Snapshot.Timestamp ?? DateTimeOffset.UtcNow;
            return r.Type switch
            {
                RequestType.GetSnapshot when _latest is null => PipeResponse.Fail(r.Id, "starting"),
                RequestType.GetSnapshot => new PipeResponse(PipeProtocol.Version, r.Id, true, Snapshot: _latest),
                RequestType.GetHistory => new PipeResponse(PipeProtocol.Version, r.Id, true,
                    History: history.GetHistory(r.Component!, r.Range!.Value, now)),
                RequestType.GetEvents => new PipeResponse(PipeProtocol.Version, r.Id, true,
                    Events: [.. _latest?.OpenEpisodes ?? [], .. history.GetEpisodes(now.AddDays(-(r.Days ?? 7)), now)]),
                RequestType.GetHardwareInfo => new PipeResponse(PipeProtocol.Version, r.Id, true,
                    Hardware: new HardwareInfo(_latest?.Snapshot.Components.Select(c => new HardwareItem(c.Id, c.Name, c.Kind,
                        c.Sensors.Count, c.Sensors.Count(s => s.Kind == SensorKind.Temperature))).ToList() ?? [])),
                _ => PipeResponse.Fail(r.Id, "unknown request type"),
            };
        }
    }

    public void Dispose()
    {
        lock (_lock) history.Dispose();
    }
}

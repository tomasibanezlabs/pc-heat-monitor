using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Status;

/// <summary>A stretch of time when a component was Hot or worse ("GPU hot 21:14–21:31, peak 88 °C").</summary>
public sealed record HeatEpisode(
    string ComponentId,
    string ComponentName,
    ComponentKind Kind,
    DateTimeOffset Start,
    DateTimeOffset End,
    double PeakTemperature,
    HeatStatus PeakStatus,
    int ThrottledSeconds,
    int CriticalSeconds,
    bool Open = false,
    /// <summary>"Who heated it up": programs (grouped by what launched them) by share of CPU/GPU during the episode.</summary>
    IReadOnlyList<Tips.ProgramUsage>? TopPrograms = null)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>
/// Opens an episode when a component reaches Hot (or worse) and closes it once it has stayed Warm or
/// better for <see cref="CooldownSeconds"/>. Very short blips (&lt; <see cref="MinimumSeconds"/>) are dropped.
/// </summary>
public sealed class EpisodeDetector
{
    public int CooldownSeconds { get; init; } = 30;
    public int MinimumSeconds { get; init; } = 10;

    private readonly Dictionary<string, Building> _open = new();

    /// <summary>Feeds one evaluation; returns episodes that just closed.</summary>
    public IReadOnlyList<HeatEpisode> Update(DateTimeOffset now, IEnumerable<ComponentStatus> statuses)
    {
        var closed = new List<HeatEpisode>();
        foreach (var s in statuses)
        {
            var hot = s.Status >= HeatStatus.Hot;
            if (_open.TryGetValue(s.ComponentId, out var e))
            {
                if (hot)
                {
                    e.LastHot = now;
                    if (s.Temperature is { } t && t > e.Peak) e.Peak = t;
                    if (s.Status > e.PeakStatus) e.PeakStatus = s.Status;
                    if (s.Status == HeatStatus.Throttling) e.Throttled++;
                    if (s.Status == HeatStatus.Critical) e.Critical++;
                }
                else if ((now - e.LastHot).TotalSeconds >= CooldownSeconds)
                {
                    _open.Remove(s.ComponentId);
                    if ((e.LastHot - e.Start).TotalSeconds >= MinimumSeconds) closed.Add(e.ToEpisode(open: false));
                }
            }
            else if (hot)
            {
                _open[s.ComponentId] = new Building(s, now);
            }
        }
        return closed;
    }

    /// <summary>Episodes still in progress (shown live in the dashboard).</summary>
    public IReadOnlyList<HeatEpisode> OpenEpisodes() => _open.Values.Select(e => e.ToEpisode(open: true)).ToList();

    private sealed class Building(ComponentStatus s, DateTimeOffset start)
    {
        public readonly DateTimeOffset Start = start;
        public DateTimeOffset LastHot = start;
        public double Peak = s.Temperature ?? double.MinValue;
        public HeatStatus PeakStatus = s.Status;
        public int Throttled = s.Status == HeatStatus.Throttling ? 1 : 0;
        public int Critical = s.Status == HeatStatus.Critical ? 1 : 0;

        public HeatEpisode ToEpisode(bool open) =>
            new(s.ComponentId, s.Name, s.Kind, Start, LastHot, Math.Round(Peak, 1), PeakStatus, Throttled, Critical, open);
    }
}

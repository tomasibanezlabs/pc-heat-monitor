using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;
using PcHeatMonitor.Core.Status;

namespace PcHeatMonitor.Tests;

public class EpisodeDetectorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static ComponentStatus S(HeatStatus st, double temp) =>
        new("/gpu/0", "GPU", ComponentKind.Gpu, st, StatusReason.None, temp, "GPU Core", SensorRole.GpuCoreTemp,
            new SensorLimit(90, null, LimitSource.Default), 99, 2000, 200, 1500);

    [Fact]
    public void A_90_second_hot_spell_is_one_episode_closed_after_the_cooldown()
    {
        var d = new EpisodeDetector();
        var closed = new List<HeatEpisode>();
        for (var t = 0; t < 300; t++)
        {
            var st = t is >= 60 and < 150 ? (t is >= 100 and < 120 ? HeatStatus.Throttling : HeatStatus.Hot) : HeatStatus.Fine;
            closed.AddRange(d.Update(T0.AddSeconds(t), [S(st, st == HeatStatus.Fine ? 60 : 85 + (t == 110 ? 4 : 0))]));
            if (t == 120) Assert.Single(d.OpenEpisodes());
        }
        var e = Assert.Single(closed);
        Assert.Equal(T0.AddSeconds(60), e.Start);
        Assert.Equal(T0.AddSeconds(149), e.End);
        Assert.Equal(89, e.PeakTemperature);
        Assert.Equal(HeatStatus.Throttling, e.PeakStatus);
        Assert.Equal(20, e.ThrottledSeconds);
        Assert.Empty(d.OpenEpisodes());
    }

    [Fact]
    public void Short_dips_inside_an_episode_and_tiny_blips_dont_create_episodes()
    {
        var d = new EpisodeDetector();
        var closed = new List<HeatEpisode>();
        for (var t = 0; t < 400; t++)
        {
            var hot = t is >= 10 and < 15             // 5 s blip: dropped
                   || (t is >= 100 and < 200 && t is not (>= 140 and < 160));   // 20 s dip inside: same episode
            closed.AddRange(d.Update(T0.AddSeconds(t), [S(hot ? HeatStatus.Hot : HeatStatus.Warm, 80)]));
        }
        var e = Assert.Single(closed);
        Assert.Equal(T0.AddSeconds(100), e.Start);
    }
}

public sealed class HistoryStoreTests : IDisposable
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("phm-hist-").FullName;
    private string DbPath => Path.Combine(_dir, "history.db");

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static void Fill(HistoryStore h, DateTimeOffset start, int seconds, SyntheticScenario sc = SyntheticScenario.ThrottlingGpu)
    {
        var p = new SyntheticProvider(sc);
        var ev = new StatusEvaluator();
        for (var t = 0; t < seconds; t++)
            h.Append(start.AddSeconds(t), ev.Evaluate(p.At(t, start.AddSeconds(t))));
    }

    [Fact]
    public void Seconds_are_kept_and_whole_minutes_are_aggregated()
    {
        using var h = new HistoryStore(DbPath);
        Fill(h, T0, 185);
        var gpu = "/synthetic/gpu/0";

        var hour = h.GetHistory(gpu, HistoryRange.Hour, T0.AddSeconds(185));
        Assert.Equal(185, hour.Count);
        Assert.All(hour, p => Assert.Equal(p.Min, p.Max));

        var day = h.GetHistory(gpu, HistoryRange.Day, T0.AddSeconds(185));
        Assert.Equal(3, day.Count);   // minutes 0, 1, 2 (aggregated when minute 3 began)
        Assert.All(day, p => Assert.True(p.Min <= p.Avg && p.Avg <= p.Max));
        Assert.True(day[2].Worst >= HeatStatus.Hot, "the worst status of the minute is kept");
        Assert.Equal(T0.AddMinutes(1), day[1].Time);
    }

    [Fact]
    public void Week_view_uses_10_minute_buckets()
    {
        using var h = new HistoryStore(DbPath);
        Fill(h, T0, 25 * 60, SyntheticScenario.HealthyIdle);
        var week = h.GetHistory("/synthetic/cpu/0", HistoryRange.Week, T0.AddMinutes(25));
        Assert.Equal(3, week.Count);   // 10:00, 10:10, 10:20
    }

    [Fact]
    public void Partial_last_minute_is_kept_on_dispose_and_data_survives_reopen()
    {
        using (var h = new HistoryStore(DbPath)) Fill(h, T0, 90);
        using var again = new HistoryStore(DbPath);
        Assert.Equal(2, again.GetHistory("/synthetic/cpu/0", HistoryRange.Day, T0.AddMinutes(2)).Count);
        Assert.Equal(90, again.GetHistory("/synthetic/cpu/0", HistoryRange.Hour, T0.AddMinutes(2)).Count);
    }

    [Fact]
    public void Maintenance_drops_old_seconds_minutes_and_episodes()
    {
        using var h = new HistoryStore(DbPath);
        var old = T0.AddDays(-31);
        Fill(h, old, 120);                      // 31 days ago: everything expired
        Fill(h, T0.AddHours(-25), 120);         // 25 h ago: seconds expired, minutes kept
        Fill(h, T0, 60);                        // now
        h.AddEpisode(new HeatEpisode("/synthetic/gpu/0", "GPU", ComponentKind.Gpu, old, old.AddMinutes(5), 88, HeatStatus.Hot, 0, 0));
        h.AddEpisode(new HeatEpisode("/synthetic/gpu/0", "GPU", ComponentKind.Gpu, T0, T0.AddMinutes(1), 90, HeatStatus.Throttling, 30, 0));

        h.Maintain(T0.AddMinutes(1));

        Assert.Equal(60 * 4, h.CountSamples());   // 4 components × 60 s from "now"
        Assert.Empty(h.GetHistory("/synthetic/gpu/0", HistoryRange.Hour, T0.AddHours(-24)));      // 25 h ago: seconds gone
        Assert.Equal(2, h.GetHistory("/synthetic/gpu/0", HistoryRange.Day, T0.AddHours(-23)).Count); // …its minutes kept
        Assert.Empty(h.GetHistory("/synthetic/gpu/0", HistoryRange.Day, old.AddHours(1)));       // 31 days ago: all gone
        var ep = Assert.Single(h.GetEpisodes(T0.AddDays(-40), T0.AddDays(1)));
        Assert.Equal(HeatStatus.Throttling, ep.PeakStatus);
        Assert.Equal(30, ep.ThrottledSeconds);
    }

    [Fact]
    public void Size_cap_is_enforced_oldest_first()
    {
        using var h = new HistoryStore(DbPath, new HistoryOptions { MaxBytes = 300 * 1024 });
        Fill(h, T0, 3 * 3600, SyntheticScenario.HealthyIdle);
        var before = h.SizeBytes;
        Assert.True(before > 300 * 1024, $"test needs more data ({before} bytes)");

        h.Maintain(T0.AddHours(3));

        Assert.True(h.SizeBytes <= 300 * 1024, $"size {h.SizeBytes}");
        var hour = h.GetHistory("/synthetic/cpu/0", HistoryRange.Hour, T0.AddHours(3));
        Assert.NotEmpty(hour);   // newest data survives
        Assert.Equal(T0.AddHours(3).AddSeconds(-1), hour[^1].Time);
    }

    [Fact]
    public void Unknown_component_returns_empty()
    {
        using var h = new HistoryStore(DbPath);
        Assert.Empty(h.GetHistory("/nope", HistoryRange.Hour, T0));
    }
}

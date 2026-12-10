using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Providers;

namespace PcHeatMonitor.Tests;

public sealed class ReplayProviderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("phm-tests-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Record(SyntheticScenario scenario, int frames, bool anonymise = true)
    {
        var path = Path.Combine(_dir, $"{scenario}.jsonl");
        var source = new SyntheticProvider(scenario);
        using var rec = new SessionRecorder(path, anonymise);
        for (var i = 0; i < frames; i++) rec.Append(source.At(i));
        return path;
    }

    [Fact]
    public void Recorded_session_replays_identically()
    {
        var path = Record(SyntheticScenario.ThrottlingGpu, 5, anonymise: false);
        var original = new SyntheticProvider(SyntheticScenario.ThrottlingGpu);
        using var replay = new ReplayProvider(path, loop: false);

        Assert.Equal(5, replay.FrameCount);
        for (var i = 0; i < 5; i++)
        {
            var got = replay.Sample();
            var want = original.At(i);
            Assert.Equal(want.Components.Select(c => c.Name), got.Components.Select(c => c.Name));
            Assert.Equal(
                want.Components.SelectMany(c => c.Sensors),
                got.Components.SelectMany(c => c.Sensors));
        }
    }

    [Fact]
    public void Timestamps_are_restamped_relative_to_replay_start()
    {
        var path = Record(SyntheticScenario.HealthyIdle, 3);
        var clock = new ManualTime(new DateTimeOffset(2030, 5, 5, 0, 0, 0, TimeSpan.Zero));
        using var replay = new ReplayProvider(path, time: clock);
        Assert.Equal(clock.Now, replay.Sample().Timestamp);
        Assert.Equal(clock.Now.AddSeconds(1), replay.Sample().Timestamp);
    }

    [Fact]
    public void Loops_or_holds_the_last_frame()
    {
        var path = Record(SyntheticScenario.HealthyIdle, 2);
        using var looping = new ReplayProvider(path, loop: true);
        var first = looping.Sample(); looping.Sample();
        Assert.Equal(first.Components[0].Sensors, looping.Sample().Components[0].Sensors);

        using var once = new ReplayProvider(path, loop: false);
        once.Sample(); var last = once.Sample(); var again = once.Sample();
        Assert.True(once.Finished);
        Assert.Equal(last.Components[0].Sensors, again.Components[0].Sensors);
    }

    [Fact]
    public void Recordings_are_anonymised_by_default()
    {
        var text = File.ReadAllText(Record(SyntheticScenario.HealthyIdle, 1));
        Assert.DoesNotContain("Synthetic 12-core CPU", text);
        Assert.Contains("\"Cpu 1\"", text);
    }

    [Fact]
    public void A_bad_line_reports_its_line_number()
    {
        var path = Path.Combine(_dir, "bad.jsonl");
        File.WriteAllLines(path, ["# header", "{ not json"]);
        var ex = Assert.Throws<InvalidDataException>(() => ReplayProvider.Load(path));
        Assert.Contains("line 2", ex.Message);
    }

    [Fact]
    public void Empty_replay_is_rejected()
    {
        var path = Path.Combine(_dir, "empty.jsonl");
        File.WriteAllText(path, "# nothing\n");
        Assert.Throws<ArgumentException>(() => new ReplayProvider(path));
    }
}

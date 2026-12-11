using PcHeatMonitor.Core.Assistant;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;
using Xunit;

namespace PcHeatMonitor.Tests;

/// <summary>Task 13: blue screens from Windows' System log, and bundled general advice (labelled "not measured").</summary>
public partial class AssistantTests
{
    private const string Wer = CrashLogBuilder.BugCheckProvider, Power = CrashLogBuilder.KernelPowerProvider;

    private static SystemLogRecord BugCheck(DateTimeOffset at, string code = "0x0000007e (0xffffffffc0000005, 0xfffff803470c2358)") =>
        new(at.AddSeconds(4), CrashLogBuilder.BugCheckId, Wer, code);

    private static SystemLogRecord Power41(DateTimeOffset at) => new(at, CrashLogBuilder.KernelPowerId, Power);

    // ------------------------------------------------------------------ the log

    [Fact]
    public void A_kernel_power_41_next_to_a_bugcheck_is_one_blue_screen()
    {
        var t = Now.AddDays(-1);
        var log = CrashLogBuilder.Build([Power41(t), BugCheck(t), new(t.AddSeconds(3), 6008, "EventLog")]);
        var e = Assert.Single(log.Events);
        Assert.Equal(CrashKind.BlueScreen, e.Kind);
        Assert.Equal("0x0000007E", e.StopCode);
    }

    [Fact]
    public void A_kernel_power_41_alone_is_an_unexpected_restart()
    {
        var log = CrashLogBuilder.Build([Power41(Now.AddDays(-2)), BugCheck(Now.AddDays(-1))]);
        Assert.Equal([CrashKind.BlueScreen, CrashKind.UnexpectedRestart], log.Events.Select(e => e.Kind));
    }

    [Fact]
    public void Other_providers_with_the_same_ids_are_ignored()
    {
        var log = CrashLogBuilder.Build([new(Now, 1001, "Application Error", "0x0000007e"), new(Now, 41, "SomethingElse")]);
        Assert.Empty(log.Events);
    }

    [Theory]
    [InlineData("0x0000007e (0xffffffffc0000005, 0x0)", "0x0000007E")]
    [InlineData("0x124 (0x0, 0x0)", "0x00000124")]
    [InlineData("  0x00000133", "0x00000133")]
    [InlineData("C:\\Windows\\MEMORY.DMP", null)]
    [InlineData(null, null)]
    public void Stop_codes_are_read_from_the_first_field(string? field, string? code) =>
        Assert.Equal(code, CrashLogBuilder.StopCode(field));

    [Fact]
    public void Known_stop_codes_have_their_windows_name() =>
        Assert.Equal("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", CrashLogBuilder.StopCodeName("0x0000007E"));

    // ------------------------------------------------------------------ questions

    [Theory]
    [InlineData("why does my PC crash with a blue screen when I unplug USB?", true)]
    [InlineData("why does my PC crash with a blue screen when I unplug a USB drive?", true)]
    [InlineData("my computer restarts by itself", false)]
    [InlineData("BSOD again", false)]
    [InlineData("the PC freezes when gaming", false)]
    [InlineData("¿por qué me sale pantalla azul cuando desconecto el USB?", true)]
    [InlineData("la PC se reinicia sola", false)]
    [InlineData("se me tilda la compu", false)]
    [InlineData("pantallazo azul con código 0x124", false)]
    public void Crash_questions_are_understood(string question, bool usb)
    {
        var q = QuestionParser.Parse(question, Now);
        Assert.Equal(Intent.Crashes, q.Intent);
        Assert.Equal(usb, q.Usb);
    }

    [Theory]
    [InlineData("is it safe to leave my PC on overnight?", AdviceTopic.LeaveOn)]
    [InlineData("¿puedo dejar prendida la PC toda la noche?", AdviceTopic.LeaveOn)]
    [InlineData("how do I clean the dust inside?", AdviceTopic.CleanInside)]
    [InlineData("¿cómo limpio el polvo de la notebook?", AdviceTopic.CleanInside)]
    [InlineData("should I change the thermal paste on my cpu", AdviceTopic.CleanInside)]
    [InlineData("is it safe to overclock my GPU?", AdviceTopic.Overclock)]
    [InlineData("¿conviene hacer undervolt?", AdviceTopic.Overclock)]
    public void General_topics_are_understood(string question, AdviceTopic topic)
    {
        var q = QuestionParser.Parse(question, Now);
        Assert.Equal(Intent.General, q.Intent);
        Assert.Equal(topic, q.Advice);
    }

    [Theory]
    [InlineData("why is my PC so slow?", Intent.WhatsUsing, AdviceTopic.SlowPc)]
    [InlineData("la compu está muy lenta", Intent.WhatsUsing, AdviceTopic.SlowPc)]
    [InlineData("my fan is really loud", Intent.WhyHot, AdviceTopic.FanNoise)]
    [InlineData("el ventilador hace mucho ruido", Intent.WhyHot, AdviceTopic.FanNoise)]
    [InlineData("my wifi keeps dropping", Intent.WifiSlow, AdviceTopic.WifiDrops)]
    [InlineData("se me corta el wifi", Intent.WifiSlow, AdviceTopic.WifiDrops)]
    public void Measured_answers_get_general_advice_added(string question, Intent intent, AdviceTopic topic)
    {
        var q = QuestionParser.Parse(question, Now);
        Assert.Equal(intent, q.Intent);
        Assert.Equal(topic, q.Advice);
        var r = OfflineAssistant.Answer(q, AllFine());
        Assert.True(r.Understood);
        Assert.Equal([$"Ask.Gen.{topic}.1", $"Ask.Gen.{topic}.2", $"Ask.Gen.{topic}.3"], r.Advice.Select(a => a.Key));
    }

    // ------------------------------------------------------------------ answers

    private static PcFacts WithCrashes(params SystemLogRecord[] records) => AllFine() with { Crashes = CrashLogBuilder.Build(records), Form = FormFactor.Desktop };

    private static AssistantReply AskCrash(PcFacts f, string question = "why does my PC crash?") =>
        OfflineAssistant.Answer(QuestionParser.Parse(question, Now), f);

    [Fact]
    public void Blue_screens_are_counted_with_times_and_stop_codes()
    {
        var f = WithCrashes(Power41(Now.AddHours(-5)), BugCheck(Now.AddHours(-5)), Power41(Now.AddDays(-2)), BugCheck(Now.AddDays(-2)),
            Power41(Now.AddDays(-3)), BugCheck(Now.AddDays(-3), "0x00000124 (0x0)"));
        var r = AskCrash(f);
        Assert.Equal("Ask.Crash.Blue.Many", r.Headline.Key);
        Assert.Equal(3, r.Headline.Args[0].Number);
        Assert.Equal(3, r.Evidence.Count(e => e.Key == "Ask.Crash.Ev.BlueNamed"));
        Assert.Contains(r.Evidence, e => e.Args.Any(a => a.Text?.Replace("\u200B", "") == "WHEA_UNCORRECTABLE_ERROR"));
        Assert.DoesNotContain(r.Evidence, e => e.Key == "Ask.Crash.Ev.SameCode");
        Assert.Equal("Ask.Range.CrashLog", r.Range!.Key);
        Assert.Equal("Ask.Do.Crash", r.Todo!.Key);
        Assert.Equal("Ask.Maker.Desktop", r.Todo.Args[0].Text);
        Assert.Equal(TipSafety.SafeForAnyone, r.Safety);
        Assert.Equal(ReplyAction.ReliabilityMonitor, r.Action);
        Assert.Contains(r.Notes, n => n.Key == "Ask.Crash.Note.Cause");
    }

    [Fact]
    public void The_same_stop_code_each_time_is_pointed_out()
    {
        var f = WithCrashes(BugCheck(Now.AddHours(-5)), BugCheck(Now.AddDays(-2)));
        Assert.Contains(AskCrash(f).Evidence, e => e.Key == "Ask.Crash.Ev.SameCode");
    }

    [Fact]
    public void Usb_questions_are_told_the_log_cant_link_crashes_to_usb()
    {
        var f = WithCrashes(BugCheck(Now.AddHours(-5)));
        var r = AskCrash(f, "why does my PC crash with a blue screen when I unplug USB?");
        Assert.Equal("Ask.Crash.Blue.One", r.Headline.Key);
        Assert.Contains(r.Notes, n => n.Key == "Ask.Crash.Note.Usb");
    }

    [Fact]
    public void Restarts_without_a_blue_screen_are_said_as_such()
    {
        var r = AskCrash(WithCrashes(Power41(Now.AddDays(-1)), Power41(Now.AddDays(-4))));
        Assert.Equal("Ask.Crash.Restart.Many", r.Headline.Key);
        Assert.Equal(2, r.Evidence.Count(e => e.Key == "Ask.Crash.Ev.Restart"));
    }

    [Fact]
    public void No_crashes_this_week_says_so_and_mentions_the_last_one()
    {
        var r = AskCrash(WithCrashes(BugCheck(Now.AddDays(-20))));
        Assert.Equal("Ask.Crash.None", r.Headline.Key);
        Assert.Contains(r.Evidence, e => e.Key == "Ask.Crash.Ev.Last");
        Assert.Equal("Ask.Do.CrashNone", r.Todo!.Key);
        Assert.DoesNotContain(r.Notes, n => n.Key == "Ask.Crash.Note.Cause");
    }

    [Fact]
    public void A_crash_during_a_hot_spell_says_so()
    {
        var at = Now.AddHours(-6);
        var f = WithCrashes(BugCheck(at)) with { Episodes = [Spell(ComponentKind.Gpu, at.AddMinutes(-20), 25, 92)] };
        Assert.Contains(AskCrash(f).Evidence, e => e.Key == "Ask.Crash.Ev.Hot");
        // Not when the spell was hours apart.
        var g = WithCrashes(BugCheck(at)) with { Episodes = [Spell(ComponentKind.Gpu, at.AddHours(-3), 25, 92)] };
        Assert.DoesNotContain(AskCrash(g).Evidence, e => e.Key == "Ask.Crash.Ev.Hot");
    }

    [Fact]
    public void Many_crashes_show_three_and_a_count()
    {
        var f = WithCrashes([.. Enumerable.Range(1, 6).Select(i => BugCheck(Now.AddHours(-10 * i)))]);
        var r = AskCrash(f);
        Assert.Equal(3, r.Evidence.Count(e => e.Key.StartsWith("Ask.Crash.Ev.Blue", StringComparison.Ordinal)));
        Assert.Contains(r.Evidence, e => e.Key == "Ask.Crash.Ev.More" && e.Args[0].Number == 3);
    }

    [Fact]
    public void An_unreadable_log_says_so_instead_of_zero()
    {
        var r = AskCrash(AllFine() with { Crashes = CrashLog.Unreadable });
        Assert.Equal("Ask.Crash.Unreadable", r.Headline.Key);
        Assert.Empty(r.Evidence);
        var notRead = AskCrash(AllFine());
        Assert.Equal("Ask.Crash.Unreadable", notRead.Headline.Key);
    }

    [Fact]
    public void Laptop_crash_advice_names_the_laptop_maker()
    {
        var f = WithCrashes(BugCheck(Now.AddHours(-1))) with { Form = FormFactor.Laptop };
        Assert.Equal("Ask.Maker.Laptop", AskCrash(f).Todo!.Args[0].Text);
    }

    [Theory]
    [InlineData("is it safe to overclock?", TipSafety.ExpertWarrantyRisk, true)]
    [InlineData("how do I clean the dust?", TipSafety.Careful, true)]
    [InlineData("can I leave my pc on overnight", TipSafety.SafeForAnyone, false)]
    public void General_advice_is_labelled_and_grounded_where_it_can_be(string question, TipSafety safety, bool measured)
    {
        var r = OfflineAssistant.Answer(QuestionParser.Parse(question, Now), AllFine());
        Assert.Equal(Intent.General, r.Intent);
        Assert.True(r.Understood);
        Assert.Equal(3, r.Advice.Count);
        Assert.Equal(safety, r.Safety);
        Assert.Equal(measured, r.Evidence.Count > 0);
        Assert.Equal(measured, r.Range is not null);
    }

    [Fact]
    public void Every_advice_and_crash_key_exists_in_both_languages()
    {
        var keys = new List<string> { "Ask.Advice.Label", "Ask.Action.Reliability", "Ask.Action.AssistantSettings", "Ask.Unknown.Smart" };
        foreach (var t in Enum.GetValues<AdviceTopic>())
        {
            keys.AddRange(OfflineAssistant.AdviceLines(t).Select(l => l.Key));
            if (t is AdviceTopic.LeaveOn or AdviceTopic.CleanInside or AdviceTopic.Overclock) keys.Add($"Ask.Gen.{t}.Title");
        }
        foreach (var lang in new[] { "en", "es" })
        {
            var d = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(Repo.Root, "src", "Monitor.App", "Localization", $"Strings.{lang}.json")))!;
            Assert.All(keys, k => Assert.True(d.ContainsKey(k), $"{lang}: {k}"));
        }
    }

    [Fact]
    public void Smarter_payload_has_crash_times_and_codes_but_no_dump_path()
    {
        var f = WithCrashes(Power41(Now.AddHours(-5)), BugCheck(Now.AddHours(-5), "0x0000007e (0x1) C:\\Windows\\MEMORY.DMP"));
        var req = AssistantService.BuildRequest("why does it crash?", f, new SmartOptions(false, false, "en"), [], []);
        Assert.Contains("crashes_last_7_days", req.PreviewText);
        Assert.Contains("0x0000007E", req.PreviewText);
        Assert.Contains("\"form_factor\": \"desktop\"", req.PreviewText);
        Assert.DoesNotContain("MEMORY.DMP", req.PreviewText);
    }
}

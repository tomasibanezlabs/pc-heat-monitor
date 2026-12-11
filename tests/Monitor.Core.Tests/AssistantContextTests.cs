using PcHeatMonitor.Core.Assistant;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Network;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;
using Xunit;

namespace PcHeatMonitor.Tests;

/// <summary>
/// Task 15: follow-ups. With Smarter answers on, every follow-up got the whole status again. The request now carries the
/// conversation, the PC data once in the instructions, rules that put the latest message first, and no internal code
/// names. Offline, "why?", "and the CPU?" and "explain more" build on the previous topic.
/// </summary>
public partial class AssistantTests
{
    private static PcFacts SlowRouter() => AllFine() with
    {
        Network = Net(verdict: NetworkVerdict.Fair, problem: NetworkProblem.RouterSlow),
        Bottleneck = new BottleneckVerdict(BottleneckKind.CpuLimited, 60, 95, 100, "Core #3"),
        Statuses = [Cpu(88, HeatStatus.Throttling), Gpu(45, HeatStatus.Fine), Memory(31)],
    };

    // ------------------------------------------------------------------ the request

    [Fact]
    public void The_latest_question_is_its_own_message_and_the_data_sits_in_the_instructions()
    {
        var history = new List<ChatTurn> { new(ChatRole.User, "Is my Wi-Fi OK?"), new(ChatRole.Assistant, "Yes, 80 % signal."), new(ChatRole.User, "why?") };
        var req = AssistantService.BuildRequest("why?", SlowRouter(), new SmartOptions(), history, []);
        Assert.Equal(["Is my Wi-Fi OK?", "Yes, 80 % signal.", "why?"], req.Messages.Select(m => m.Text));
        Assert.Equal([ChatRole.User, ChatRole.Assistant, ChatRole.User], req.Messages.Select(m => m.Role));
        Assert.All(req.Messages, m => Assert.DoesNotContain("pc_data", m.Text));   // never as if the user wrote it
        var instructions = req.System.IndexOf("How to answer", StringComparison.Ordinal);
        var data = req.System.IndexOf("<pc_data>", StringComparison.Ordinal);
        Assert.InRange(instructions, 0, data);   // after the instructions, before the conversation
        Assert.Contains("LATEST message", req.System);
        Assert.Contains("Don't repeat the full status", req.System);
        Assert.Contains("language of the user's latest message", req.System);
    }

    [Fact]
    public void History_keeps_the_last_turns_within_the_budget_oldest_dropped_first()
    {
        var history = new List<ChatTurn>();
        for (var i = 0; i < 30; i++)
        {
            history.Add(new(ChatRole.User, $"question {i}"));
            history.Add(new(ChatRole.Assistant, $"answer {i} " + new string('x', 1500)));
        }
        var req = AssistantService.BuildRequest("last one", AllFine(), new SmartOptions(), history, []);
        var earlier = req.Messages.Take(req.Messages.Count - 1).ToList();
        Assert.InRange(earlier.Count, 2, AssistantService.HistoryTurns);
        Assert.True(earlier.Sum(t => t.Text.Length) <= AssistantService.HistoryBudgetChars);
        Assert.Equal(ChatRole.User, earlier[0].Role);
        Assert.Contains("answer 29", earlier[^1].Text);   // the newest kept, the oldest dropped
        Assert.DoesNotContain(earlier, t => t.Text.Contains("question 0 ", StringComparison.Ordinal) || t.Text == "question 0");
        Assert.Equal("last one", req.Messages[^1].Text);
    }

    [Fact]
    public void No_internal_code_names_leave_the_pc()
    {
        var f = SlowRouter() with { Tips = [new Finding("CpuBottleneck", "cpu", ComponentKind.Cpu, TipSeverity.Advice, TipSafety.SafeForAnyone, Now, Now, [new EvidenceItem("LoadDuring", [])])] };
        var payload = AssistantService.BuildRequest("Is my Wi-Fi OK?", f, new SmartOptions(), [], [], _ => "The processor holds the graphics card back").PreviewText;
        Assert.NotEmpty(PlainWords.Identifiers);
        Assert.Contains("RouterSlow", PlainWords.Identifiers);
        foreach (var id in PlainWords.Identifiers.Append("CpuBottleneck"))
            Assert.False(System.Text.RegularExpressions.Regex.IsMatch(payload, $@"\b{id}\b"), $"'{id}' is in the payload");
        Assert.Contains("the router is slow to respond", payload);
        Assert.Contains("slowing itself down", payload);
        // Without the app's tip titles, a tip's id goes out in words, not as a code.
        var bare = AssistantService.BuildRequest("x", f, new SmartOptions(), [], []).PreviewText;
        Assert.DoesNotContain("CpuBottleneck", bare);
        Assert.Contains("cpu bottleneck", bare);
    }

    [Fact]
    public void A_code_name_in_an_ai_answer_is_shown_in_words()
    {
        Assert.Equal("Your router: the router is slow to respond.", PlainWords.CleanAnswer("Your router: RouterSlow."));
        var cleaned = PlainWords.CleanAnswer("The data says problem 'RouterSlow' and pattern CpuLimited.");
        Assert.DoesNotContain("RouterSlow", cleaned);
        Assert.DoesNotContain("CpuLimited", cleaned);
        Assert.Contains("the router is slow to respond", cleaned);
        Assert.Equal("Fine and Warm stay words.", PlainWords.CleanAnswer("Fine and Warm stay words."));
    }

    // ------------------------------------------------------------------ offline follow-ups

    [Theory]
    [InlineData("Is my Wi-Fi OK?", "why?", Intent.WifiSlow, null, true)]
    [InlineData("¿Anda bien el Wi-Fi?", "¿por qué?", Intent.WifiSlow, null, true)]
    [InlineData("Is my CPU OK?", "why?", Intent.WhyHot, ComponentKind.Cpu, true)]
    [InlineData("why is my GPU hot?", "and the CPU?", Intent.WhyHot, ComponentKind.Cpu, false)]
    [InlineData("¿por qué calienta la placa de video?", "¿y el procesador?", Intent.WhyHot, ComponentKind.Cpu, false)]
    [InlineData("Is my Wi-Fi OK?", "and the CPU?", Intent.PartOk, ComponentKind.Cpu, false)]
    [InlineData("what's using my PC?", "explain more", Intent.WhatsUsing, null, true)]
    [InlineData("¿qué está usando la PC?", "contame más", Intent.WhatsUsing, null, true)]
    [InlineData("Is my Wi-Fi OK?", "why did you answer the same as before?", Intent.Meta, null, false)]
    [InlineData("Is my Wi-Fi OK?", "why is my GPU hot?", Intent.WhyHot, ComponentKind.Gpu, false)]   // a clear new question stays itself
    public void Follow_ups_use_the_previous_topic(string first, string next, Intent intent, ComponentKind? part, bool followUp)
    {
        var previous = QuestionParser.Parse(first, Now);
        Assert.NotEqual(Intent.Unknown, previous.Intent);
        var q = QuestionParser.Parse(next, Now, previous);
        Assert.Equal(intent, q.Intent);
        Assert.Equal(part, q.Part);
        Assert.Equal(followUp, q.FollowUp);
    }

    [Fact]
    public void Without_a_previous_answer_a_follow_up_is_still_not_guessed()
    {
        Assert.Equal(Intent.Unknown, QuestionParser.Parse("why?", Now, null).Intent);
        Assert.Equal(Intent.Unknown, QuestionParser.Parse("why did you not read my question?", Now, null).Intent);
    }

    [Fact]
    public void Offline_why_answers_something_new_and_a_meta_question_never_gets_the_status()
    {
        var f = SlowRouter();
        var first = QuestionParser.Parse("Is my Wi-Fi OK?", Now);
        var why = QuestionParser.Parse("why?", Now, first);
        var a1 = OfflineAssistant.Answer(first, f);
        var a2 = OfflineAssistant.Answer(why, f);
        Assert.NotEqual(App.ViewModels.ReplyText.Plain(a1), App.ViewModels.ReplyText.Plain(a2));

        var meta = OfflineAssistant.Answer(QuestionParser.Parse("why did you answer the same as before?", Now, first), f);
        Assert.Equal("Ask.Meta.Headline", meta.Headline.Key);
        Assert.Empty(meta.Evidence);
        Assert.NotEqual(App.ViewModels.ReplyText.Plain(a1), App.ViewModels.ReplyText.Plain(meta));
    }

    [Fact]
    public void A_follow_up_shows_every_detail_in_the_bubble()
    {
        var f = SlowRouter() with { Statuses = [Cpu(95, HeatStatus.Throttling), Gpu(45, HeatStatus.Fine), Memory(31)] };
        var q = new ParsedQuestion(Intent.WhyHot, ComponentKind.Cpu);
        var r = OfflineAssistant.Answer(q, f);
        var compact = App.ViewModels.AssistantViewModel.OfflineBubble(r, null, null);
        var full = App.ViewModels.AssistantViewModel.OfflineBubble(r, null, null, allDetails: true);
        Assert.Equal(r.Evidence.Count, full.Bullets.Count);
        Assert.Empty(full.MoreEvidence);
        Assert.True(compact.Bullets.Count <= App.ViewModels.ChatMessageViewModel.VisibleBullets);
    }

    [Fact]
    public void Offline_bubbles_show_no_code_names()
    {
        var f = SlowRouter();
        foreach (var text in new[] { "Is my Wi-Fi OK?", "why is my Wi-Fi slow?", "is my PC OK?", "why is my CPU hot?", "should I upgrade?" })
        {
            var b = App.ViewModels.AssistantViewModel.OfflineBubble(OfflineAssistant.Answer(QuestionParser.Parse(text, Now), f), null, null);
            foreach (var id in PlainWords.Identifiers)
                Assert.False(System.Text.RegularExpressions.Regex.IsMatch(b.CopyText, $@"\b{id}\b"), $"'{id}' shown for '{text}'");
        }
    }

    // ------------------------------------------------------------------ markdown

    [Fact]
    public void The_markdown_subset_is_parsed_and_copies_without_markers()
    {
        var md = "Your Wi-Fi is **fine**: 80 % signal.\nLine two with `ping`.\n\n- **Router**: 3 ms\n* Loss: 0 %\n\n1. Restart the router\n2. Move closer";
        var blocks = ChatMarkdown.Parse(md);
        Assert.Equal([MdBlockKind.Paragraph, MdBlockKind.Bullet, MdBlockKind.Bullet, MdBlockKind.Numbered, MdBlockKind.Numbered], blocks.Select(b => b.Kind));
        Assert.Contains(blocks[0].Spans, s => s is { Text: "fine", Bold: true });
        Assert.Contains(blocks[0].Spans, s => s is { Text: "ping", Code: true });
        Assert.Equal(2, blocks[4].Number);
        var plain = ChatMarkdown.ToPlain(md);
        Assert.Equal("Your Wi-Fi is fine: 80 % signal.\nLine two with ping.\n\n• Router: 3 ms\n• Loss: 0 %\n\n1. Restart the router\n2. Move closer", plain);
        Assert.DoesNotContain("*", plain);
        Assert.DoesNotContain("`", plain);
    }

    [Theory]
    [InlineData("## Summary", "Summary")]
    [InlineData("See [the docs](https://example.com) now", "See the docs (https://example.com) now")]
    [InlineData("![chart](https://example.com/x.png) here", "chart here")]
    [InlineData("<b>bold</b> <script>alert(1)</script>", "bold alert(1)")]
    [InlineData("an **unclosed bold", "an unclosed bold")]
    [InlineData("*italic* words", "italic words")]
    public void Unsupported_markdown_shows_as_plain_text_and_nothing_is_clickable(string md, string plain) =>
        Assert.Equal(plain, ChatMarkdown.ToPlain(md));
}

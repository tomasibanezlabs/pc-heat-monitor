using System.Xml.Linq;
using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.Tests;

/// <summary>
/// Task 13 bug: the chat opened by itself and ✕ didn't close it. The element that showed it bound its Visibility to
/// the dashboard's AssistantOpen while also setting DataContext to the assistant, so the binding looked on the wrong
/// object, failed, and left it visible. These read MainWindow.xaml so the mistake can't come back.
/// </summary>
public class ChatUiTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static XDocument MainWindow() => XDocument.Load(Path.Combine(Repo.Root, "src", "Monitor.App", "MainWindow.xaml"));

    private static XElement Named(XDocument d, string name) =>
        d.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);

    [Fact]
    public void Open_state_is_bound_on_an_element_that_keeps_the_dashboard_as_its_DataContext()
    {
        var d = MainWindow();
        var openBound = d.Descendants().Where(e => e.Attributes().Any(a => a.Value.Contains("Binding AssistantOpen"))).ToList();
        Assert.NotEmpty(openBound);
        foreach (var e in openBound)
        {
            Assert.Null(e.Attribute("DataContext"));
            // No ancestor switches the DataContext either (then AssistantOpen would be looked up on something else).
            Assert.DoesNotContain(e.Ancestors(), a => a.Attribute("DataContext") is not null);
        }
    }

    [Fact]
    public void The_chat_window_sits_inside_the_element_that_shows_and_hides_it()
    {
        var d = MainWindow();
        var host = Named(d, "AssistantHost");
        Assert.Contains("Binding AssistantOpen", (string?)host.Attribute("Visibility") ?? "");
        var chat = Named(d, "AssistantPanel");
        Assert.Contains(host, chat.Ancestors());
        Assert.Equal("{Binding Assistant}", (string?)chat.Attribute("DataContext"));
        Assert.Null(chat.Attribute("Visibility"));
    }

    [Fact]
    public void The_app_starts_with_the_chat_closed()
    {
        // Nothing opens it at start-up except the development render switch.
        var app = File.ReadAllText(Path.Combine(Repo.Root, "src", "Monitor.App", "App.xaml.cs"));
        var opens = app.Split('\n').Where(l => l.Contains("OpenAssistant")).ToList();
        Assert.All(opens, l => Assert.True(l.Contains("AskRequested") || l.Contains("OpenAssistantForRender"), l.Trim()));
        Assert.False(App.ViewModels.DashboardViewModel.SessionOpen);
    }
}

/// <summary>Task 13: the compact chat's sizing, bubbles and the button's dot.</summary>
public class ChatWindowTests
{
    [Theory]
    [InlineData(1024, 768, 360, 520)]
    [InlineData(1920, 1040, 360, 520)]
    [InlineData(800, 600, 320, 480)]
    [InlineData(480, 360, 260, 240)]
    public void The_chat_is_360_by_520_but_never_more_than_40_percent_wide_and_always_fits(double w, double h, double cw, double ch)
    {
        var (width, height) = App.MainWindow.ChatSize(w, h);
        Assert.Equal(cw, width);
        Assert.Equal(ch, height);
        if (w >= 650) Assert.True(width <= w * 0.4 + 0.01);
    }

    private static AssistantReply Reply(int evidence, bool understood = true, int advice = 0) =>
        new(Intent.Overall, understood, ReplyLine.L("Ask.Unknown"), [.. Enumerable.Range(0, evidence).Select(_ => ReplyLine.L("Ask.Ev.NoSpellsWeek"))],
            ReplyLine.L("Ask.Range.Now"), ReplyLine.L("Ask.Do.Nothing"), Core.Tips.TipSafety.SafeForAnyone, [ReplyLine.L("Ask.Up.Prices")])
        {
            Advice = [.. Enumerable.Range(0, advice).Select(_ => ReplyLine.L("Ask.Gen.SlowPc.1"))],
        };

    [Fact]
    public void An_answer_shows_the_headline_and_three_bullets_and_the_rest_behind_More()
    {
        var b = App.ViewModels.AssistantViewModel.OfflineBubble(Reply(5, advice: 3), null, null);
        Assert.Equal(3, b.Bullets.Count);
        Assert.Equal(2, b.MoreEvidence.Count);
        Assert.False(b.BulletsAreAdvice);
        Assert.True(b.HasAdvice);
        Assert.True(b.HasMore);
        Assert.False(b.ShowMore);
    }

    [Fact]
    public void General_advice_alone_becomes_the_labelled_bullets()
    {
        var b = App.ViewModels.AssistantViewModel.OfflineBubble(Reply(0, advice: 3) with { Todo = null, Range = null, Notes = [] }, null, null);
        Assert.True(b.BulletsAreAdvice);
        Assert.Equal(3, b.Bullets.Count);
        Assert.False(b.HasMore);
        Assert.True(b.AdviceSafety);
    }

    [Fact]
    public void Not_understood_shows_its_notes_and_no_empty_More()
    {
        var r = new AssistantReply(Intent.Unknown, false, ReplyLine.L("Ask.Unknown"), [], null, null, null, [ReplyLine.L("Ask.Unknown.Smart")])
        {
            Action = ReplyAction.AssistantSettings,
        };
        var b = App.ViewModels.AssistantViewModel.OfflineBubble(r, null, null);
        Assert.Single(b.Bullets);
        Assert.False(b.HasMore);
        Assert.True(b.HasAction);
    }

    [Theory]
    [InlineData("Short answer.", "Short answer.", "")]
    // Task 15: answers are short now; up to 700 characters (lists included) stay in one piece.
    [InlineData("First paragraph.\n\nSecond paragraph.", "First paragraph.\n\nSecond paragraph.", "")]
    public void Paragraph_answers_split_for_the_compact_bubble(string text, string first, string more)
    {
        var (s, m) = App.ViewModels.ChatMessageViewModel.Split(text);
        Assert.Equal(first, s);
        Assert.Equal(more, m);
    }

    [Fact]
    public void A_long_paragraph_is_cut_at_a_sentence()
    {
        var text = string.Join(' ', Enumerable.Repeat("This sentence has some words in it.", 30));
        var (s, m) = App.ViewModels.ChatMessageViewModel.Split(text);
        Assert.EndsWith(".", s);
        Assert.InRange(s.Length, 300, 480);
        Assert.Equal(text, s + " " + m);
    }

    [Fact]
    public void The_dot_shows_once_when_a_hot_spell_ends_and_goes_when_the_chat_opens()
    {
        var dot = new App.ViewModels.SuggestionDot();
        var t = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        Assert.False(dot.Update(false, false, t));
        Assert.False(dot.Update(true, false, t.AddMinutes(1)));      // still hot: the card says so
        Assert.True(dot.Update(false, false, t.AddMinutes(2)));      // just ended
        Assert.True(dot.Update(false, false, t.AddMinutes(3)));
        Assert.False(dot.Update(false, true, t.AddMinutes(4)));      // opened
        Assert.False(dot.Update(false, false, t.AddMinutes(5)));     // not again for the same spell
    }

    [Fact]
    public void The_dot_goes_by_itself_after_half_an_hour()
    {
        var dot = new App.ViewModels.SuggestionDot();
        var t = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        dot.Update(true, false, t);
        Assert.True(dot.Update(false, false, t.AddMinutes(1)));
        Assert.False(dot.Update(false, false, t.AddMinutes(40)));
    }

    [Fact]
    public void No_dot_for_a_spell_that_ends_while_the_chat_is_open()
    {
        var dot = new App.ViewModels.SuggestionDot();
        var t = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        dot.Update(true, true, t);
        Assert.False(dot.Update(false, true, t.AddMinutes(1)));
        Assert.False(dot.Update(false, false, t.AddMinutes(2)));
    }
}

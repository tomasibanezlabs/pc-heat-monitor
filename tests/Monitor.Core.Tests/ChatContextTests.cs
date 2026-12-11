using PcHeatMonitor.App.Assistant;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.App.Tips;
using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core.Assistant;
using Xunit;

namespace PcHeatMonitor.Tests;

/// <summary>Task 15: follow-up questions with Smarter answers on. A fake provider records every request.</summary>
[Collection("WPF windows")]
public class ChatContextTests
{
    internal sealed class RecordingProvider(Func<AssistantRequest, string> answer) : IAssistantProvider
    {
        public List<AssistantRequest> Requests { get; } = [];
        public string Name => "Groq";
        public Task<string> AskAsync(AssistantRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(answer(request));
        }
        public Task TestAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    internal static (AssistantViewModel Vm, RecordingProvider Fake) Chat(Func<AssistantRequest, string>? answer = null)
    {
        var dir = Directory.CreateTempSubdirectory("phm-chat-").FullName;
        var settings = new AppSettings();
        settings.Assistant.SmarterAnswers = true;
        settings.Assistant.Provider = AiProvider.Groq;
        settings.Assistant.FirstSendConfirmed = true;
        var keys = (Func<AiProvider, KeyStore>)(p => new KeyStore(Path.Combine(dir, $"key-{p}.bin")));
        keys(AiProvider.Groq).Save("gsk_fake");
        var n = 0;
        var fake = new RecordingProvider(answer ?? (_ => $"Answer number {++n}."));
        var connection = new MonitorConnection("phm-test-no-service-" + Guid.NewGuid().ToString("N"));
        var tips = new TipsCoordinator(connection, settings, new TipsHistory(Path.Combine(dir, "tips.json")));
        AssistantViewModel.TypingDelay = TimeSpan.Zero;
        var vm = new AssistantViewModel(connection, tips, null, settings, keys, new ChatLog(Path.Combine(dir, "chat.json")), (_, _, _) => fake);
        return (vm, fake);
    }

    [Fact]
    public async Task Each_follow_up_sends_the_new_question_and_the_earlier_turns()
    {
        var (vm, fake) = Chat();
        await vm.AskAsync("Is my Wi-Fi OK?", null);
        await vm.AskAsync("why?", null);
        await vm.AskAsync("and the CPU?", null);

        Assert.Equal(3, fake.Requests.Count);   // asked every time: nothing cached or reused
        Assert.Equal(["Is my Wi-Fi OK?"], fake.Requests[0].Messages.Select(m => m.Text));
        Assert.Equal(["Is my Wi-Fi OK?", "Answer number 1.", "why?"], fake.Requests[1].Messages.Select(m => m.Text));
        Assert.Equal(["Is my Wi-Fi OK?", "Answer number 1.", "why?", "Answer number 2.", "and the CPU?"], fake.Requests[2].Messages.Select(m => m.Text));
        Assert.All(fake.Requests, r => Assert.Equal(1, r.System.Split("</pc_data>").Length - 1));   // the data, once

        var answers = vm.Messages.Where(m => m.IsAssistant).Select(m => m.CopyText).ToList();
        Assert.Equal(["Answer number 1.", "Answer number 2.", "Answer number 3."], answers);
    }

    [Fact]
    public async Task A_meta_question_sends_the_history_and_offline_answers_it_not_the_status()
    {
        var calls = 0;
        var (vm, fake) = Chat(_ => ++calls == 1 ? "Your Wi-Fi is fine." : throw new ProviderException(ProviderError.LimitReached));
        await vm.AskAsync("Is my Wi-Fi OK?", null);
        await vm.AskAsync("why did you answer the same as before?", null);

        var second = fake.Requests[1];
        Assert.Equal(["Is my Wi-Fi OK?", "Your Wi-Fi is fine.", "why did you answer the same as before?"], second.Messages.Select(m => m.Text));
        var fallback = vm.Messages.Last(m => m.IsAssistant);
        Assert.Equal(App.Localization.Loc.T("Ask.Meta.Headline"), fallback.Headline);
        Assert.Equal(2, fallback.Bullets.Count);   // why it happened and what to try, shown at once
        Assert.False(fallback.HasMore);
        Assert.Contains("Free limit", fallback.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Clear_chat_forgets_the_conversation_and_the_topic()
    {
        var (vm, fake) = Chat();
        await vm.AskAsync("Is my Wi-Fi OK?", null);
        vm.Clear();
        await vm.AskAsync("why?", null);
        Assert.Equal(["why?"], fake.Requests[^1].Messages.Select(m => m.Text));
    }

    [Fact]
    public async Task A_markdown_answer_renders_without_asterisks_and_copies_clean()
    {
        var (vm, _) = Chat(_ => "Your CPU is at **64 %** load.\n\n- **Router**: 3 ms\n- Loss: `0 %`");
        await vm.AskAsync("how busy is my CPU?", null);
        var bubble = vm.Messages.Last(m => m.IsAssistant);
        Assert.Equal("Your CPU is at 64 % load.\n\n• Router: 3 ms\n• Loss: 0 %", bubble.CopyText);

        string shown = "";
        string? error = null;
        var t = new Thread(() =>
        {
            try
            {
                var box = new System.Windows.Controls.RichTextBox();
                App.Ui.MarkdownText.SetMarkdown(box, bubble.Text);
                shown = new System.Windows.Documents.TextRange(box.Document.ContentStart, box.Document.ContentEnd).Text;
                var bold = box.Document.Blocks.OfType<System.Windows.Documents.Paragraph>().First().Inlines.OfType<System.Windows.Documents.Bold>().Single();
                Assert.Equal("64 %", new System.Windows.Documents.TextRange(bold.ContentStart, bold.ContentEnd).Text);
                Assert.Single(box.Document.Blocks.OfType<System.Windows.Documents.List>());
            }
            catch (Exception ex) { error = ex.ToString(); }
        });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        Assert.Null(error);
        Assert.Contains("64 %", shown);
        Assert.DoesNotContain("*", shown);
        Assert.DoesNotContain("`", shown);
    }

    [Fact]
    public async Task A_code_name_in_an_ai_answer_never_reaches_the_bubble()
    {
        var (vm, _) = Chat(_ => "Your internet: problem 'RouterSlow', verdict Fair.");
        await vm.AskAsync("Is my Wi-Fi OK?", null);
        var bubble = vm.Messages.Last(m => m.IsAssistant);
        Assert.DoesNotContain("RouterSlow", bubble.CopyText);
        Assert.Contains("the router is slow to respond", bubble.CopyText);
    }
}

/// <summary>Tests that open real WPF windows and move keyboard focus run one at a time, apart from all others.</summary>
[CollectionDefinition("WPF windows", DisableParallelization = true)]
public class WpfWindowsCollection;

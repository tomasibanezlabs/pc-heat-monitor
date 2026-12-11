using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PcHeatMonitor.App.Assistant;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.App.ViewModels;
using PcHeatMonitor.Core.Assistant;
using Xunit;

namespace PcHeatMonitor.Tests;

/// <summary>
/// Task 14: Groq, Google Gemini, Ollama and Claude behind one interface; the "Connect a smarter assistant" flow; and
/// selecting / copying chat text. No test calls a real service: HTTP goes to <see cref="FakeHttp"/>, Connect uses
/// <see cref="FakeProvider"/>.
/// </summary>
[Collection("WPF windows")]
public class ProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Answers every request with a fixed status and body (or throws), and remembers what was asked.</summary>
    private sealed class FakeHttp(HttpStatusCode status = HttpStatusCode.OK, string body = "{}", Exception? fail = null) : HttpMessageHandler
    {
        public List<(HttpMethod Method, Uri Url, Dictionary<string, string> Headers, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
            Requests.Add((request.Method, request.RequestUri!, headers, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            if (fail is not null) throw fail;
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private static AssistantRequest Request() => new("SYSTEM PROMPT",
        [new ChatTurn(ChatRole.User, "first question"), new ChatTurn(ChatRole.Assistant, "first answer"), new ChatTurn(ChatRole.User, "is my pc ok?")], false);

    private static async Task<ProviderError> ErrorOf(Func<Task> call) => (await Assert.ThrowsAsync<ProviderException>(call)).Error;

    // ------------------------------------------------------------------ catalogue

    [Fact]
    public void Four_providers_in_the_setup_order_with_sensible_defaults()
    {
        Assert.Equal([AiProvider.Groq, AiProvider.Gemini, AiProvider.Ollama, AiProvider.Claude], AiProviders.All.Select(p => p.Kind));
        foreach (var p in AiProviders.All)
        {
            Assert.Contains(p.Models, m => m.Id == p.DefaultModel);
            Assert.StartsWith("https://", p.KeyUrl);
        }
        // Claude: the cheapest current Haiku by default, not Opus.
        var claude = AiProviders.Claude;
        Assert.Equal(AiProviders.ClaudeHaiku, claude.DefaultModel);
        Assert.Equal(claude.Models.MinBy(m => m.InputPerMTok)!.Id, claude.DefaultModel);
        Assert.False(AiProviders.Groq.Paid);
        Assert.True(AiProviders.Gemini.FreeTierImprovesProducts);
        Assert.True(AiProviders.Ollama.Local);
        Assert.False(AiProviders.Ollama.NeedsKey);
        Assert.Equal([AiProvider.Claude], AiProviders.All.Where(p => p.WebSearch).Select(p => p.Kind));
        Assert.StartsWith("http://127.0.0.1:", OllamaProvider.BaseUrl);   // loopback only
    }

    [Fact]
    public void Settings_pick_each_providers_model_and_migrate_the_old_claude_one()
    {
        var a = new AssistantSettings();
        Assert.False(a.SmarterAnswers);
        Assert.Equal(AiProviders.ClaudeHaiku, a.ModelFor(AiProvider.Claude));
        Assert.Equal(AiProviders.Groq.DefaultModel, a.ModelFor(AiProvider.Groq));
        a.Model = AiProviders.ClaudeOpus;   // beta.8/9's default: not a real choice
        Assert.Equal(AiProviders.ClaudeHaiku, a.ModelFor(AiProvider.Claude));
        a.Model = AiProviders.ClaudeSonnet; // picked on purpose: kept
        Assert.Equal(AiProviders.ClaudeSonnet, a.ModelFor(AiProvider.Claude));
        a.SetModel(AiProvider.Groq, "openai/gpt-oss-20b");
        Assert.Equal("openai/gpt-oss-20b", a.ModelFor(AiProvider.Groq));
        a.SetModel(AiProvider.Groq, "not-a-groq-model");
        Assert.Equal(AiProviders.Groq.DefaultModel, a.ModelFor(AiProvider.Groq));
        a.SetModel(AiProvider.Ollama, "mistral:7b");   // any model downloaded in Ollama
        Assert.Equal("mistral:7b", a.ModelFor(AiProvider.Ollama));
    }

    // ------------------------------------------------------------------ Groq

    [Fact]
    public async Task Groq_sends_an_openai_style_chat_with_the_key_as_bearer()
    {
        var http = new FakeHttp(body: """{"choices":[{"message":{"role":"assistant","content":"All good."}}]}""");
        var text = await new GroqProvider("gsk_test", "openai/gpt-oss-120b", http).AskAsync(Request(), Ct);
        Assert.Equal("All good.", text);
        var r = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Post, r.Method);
        Assert.Equal("https://api.groq.com/openai/v1/chat/completions", r.Url.ToString());
        Assert.Equal("Bearer gsk_test", r.Headers["Authorization"]);
        var body = JsonNode.Parse(r.Body)!;
        Assert.Equal("openai/gpt-oss-120b", body["model"]!.GetValue<string>());
        var roles = body["messages"]!.AsArray().Select(m => m!["role"]!.GetValue<string>()).ToList();
        Assert.Equal(["system", "user", "assistant", "user"], roles);
        Assert.Equal("SYSTEM PROMPT", body["messages"]![0]!["content"]!.GetValue<string>());
    }

    [Fact]
    public async Task Groq_key_check_lists_models_and_spends_no_tokens()
    {
        var http = new FakeHttp(body: """{"data":[]}""");
        await new GroqProvider("gsk_test", "openai/gpt-oss-120b", http).TestAsync(Ct);
        var r = Assert.Single(http.Requests);
        Assert.Equal(HttpMethod.Get, r.Method);
        Assert.Equal("https://api.groq.com/openai/v1/models", r.Url.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, ProviderError.InvalidKey)]
    [InlineData(HttpStatusCode.Forbidden, ProviderError.InvalidKey)]
    [InlineData(HttpStatusCode.TooManyRequests, ProviderError.LimitReached)]
    [InlineData(HttpStatusCode.ServiceUnavailable, ProviderError.Busy)]
    [InlineData(HttpStatusCode.BadRequest, ProviderError.Other)]
    public async Task Http_errors_become_plain_reasons(HttpStatusCode status, ProviderError expected)
    {
        Assert.Equal(expected, await ErrorOf(() => new GroqProvider("k", "m", new FakeHttp(status, """{"error":{}}""")).AskAsync(Request(), Ct)));
        Assert.Equal(expected, await ErrorOf(() => new GeminiProvider("k", "m", new FakeHttp(status, """{"error":{}}""")).AskAsync(Request(), Ct)));
    }

    [Fact]
    public async Task No_connection_is_no_internet_for_the_cloud_and_not_running_for_ollama()
    {
        var down = new HttpRequestException("refused", null, HttpStatusCode.ServiceUnavailable);
        Assert.Equal(ProviderError.NoInternet, await ErrorOf(() => new GroqProvider("k", "m", new FakeHttp(fail: down)).AskAsync(Request(), Ct)));
        Assert.Equal(ProviderError.NoInternet, await ErrorOf(() => new GeminiProvider("k", "m", new FakeHttp(fail: down)).AskAsync(Request(), Ct)));
        Assert.Equal(ProviderError.NotRunning, await ErrorOf(() => new OllamaProvider("m", new FakeHttp(fail: down)).AskAsync(Request(), Ct)));
    }

    [Fact]
    public async Task A_429_falls_back_to_the_offline_answer_with_free_limit_words()
    {
        var f = new PcFacts(DateTimeOffset.Now, [], [], [], [], new Dictionary<string, IReadOnlyList<Core.History.HistoryPoint>>(), null, [], null, new Core.Tips.TipSettings());
        var groq = new GroqProvider("k", "m", new FakeHttp(HttpStatusCode.TooManyRequests, """{"error":{"message":"rate limit"}}"""));
        var turn = await AssistantService.AskAsync(new ParsedQuestion(Intent.Overall), Request(), f, groq, Ct);
        Assert.Null(turn.Smart);
        Assert.Equal(ProviderError.LimitReached, turn.Error);
        Assert.NotNull(turn.Offline);
        Assert.Equal(App.Localization.Loc.T("Ask.Error.LimitReached.Free", "Groq"), AssistantViewModel.ErrorText(ProviderError.LimitReached, "Groq"));
        Assert.Contains("Free", App.Localization.Loc.T("Ask.Error.LimitReached.Free", "Groq"), StringComparison.OrdinalIgnoreCase);
        // Claude is paid: its limit is a usage or spending limit, not a "free limit".
        Assert.Equal(App.Localization.Loc.T("Ask.Error.LimitReached", "Anthropic"), AssistantViewModel.ErrorText(ProviderError.LimitReached, "Anthropic"));
    }

    [Fact]
    public void Every_provider_error_has_plain_words()
    {
        foreach (var e in Enum.GetValues<ProviderError>())
            foreach (var provider in new[] { "Groq", "Anthropic" })
                Assert.DoesNotContain("⟦", AssistantViewModel.ErrorText(e, provider));
    }

    // ------------------------------------------------------------------ Gemini

    [Fact]
    public async Task Gemini_uses_generate_content_with_the_key_header_and_user_model_roles()
    {
        var http = new FakeHttp(body: """{"candidates":[{"content":{"role":"model","parts":[{"text":"thinking…","thought":true},{"text":"All "},{"text":"good."}]},"finishReason":"STOP"}]}""");
        var text = await new GeminiProvider("AIza-test", "gemini-3.5-flash-lite", http).AskAsync(Request(), Ct);
        Assert.Equal("All good.", text);
        var r = Assert.Single(http.Requests);
        Assert.Equal("https://generativelanguage.googleapis.com/v1beta/models/gemini-3.5-flash-lite:generateContent", r.Url.ToString());
        Assert.Equal("AIza-test", r.Headers["x-goog-api-key"]);
        Assert.False(r.Url.Query.Contains("key=", StringComparison.Ordinal));   // never in the URL
        var body = JsonNode.Parse(r.Body)!;
        Assert.Equal("SYSTEM PROMPT", body["systemInstruction"]!["parts"]![0]!["text"]!.GetValue<string>());
        Assert.Equal(["user", "model", "user"], body["contents"]!.AsArray().Select(c => c!["role"]!.GetValue<string>()));
    }

    [Fact]
    public async Task Gemini_wrong_key_and_blocked_answers()
    {
        var bad = new FakeHttp(HttpStatusCode.BadRequest, """{"error":{"code":400,"message":"API key not valid. Please pass a valid API key.","status":"INVALID_ARGUMENT","details":[{"reason":"API_KEY_INVALID"}]}}""");
        Assert.Equal(ProviderError.InvalidKey, await ErrorOf(() => new GeminiProvider("k", "m", bad).TestAsync(Ct)));
        var blocked = new FakeHttp(body: """{"promptFeedback":{"blockReason":"SAFETY"}}""");
        Assert.Equal(ProviderError.Refused, await ErrorOf(() => new GeminiProvider("k", "m", blocked).AskAsync(Request(), Ct)));
    }

    // ------------------------------------------------------------------ Ollama

    [Fact]
    public async Task Ollama_chats_on_this_pc_without_streaming()
    {
        var http = new FakeHttp(body: """{"model":"llama3.2:3b","message":{"role":"assistant","content":"Local answer."},"done":true}""");
        Assert.Equal("Local answer.", await new OllamaProvider("llama3.2:3b", http).AskAsync(Request(), Ct));
        var r = Assert.Single(http.Requests);
        Assert.Equal("http://127.0.0.1:11434/api/chat", r.Url.ToString());
        Assert.False(r.Headers.ContainsKey("Authorization"));
        var body = JsonNode.Parse(r.Body)!;
        Assert.False(body["stream"]!.GetValue<bool>());
        Assert.Equal("llama3.2:3b", body["model"]!.GetValue<string>());
    }

    [Fact]
    public async Task Ollama_check_finds_a_missing_model()
    {
        var tags = new FakeHttp(body: """{"models":[{"name":"qwen3.5:2b"},{"name":"llama3.2:latest"}]}""");
        Assert.Equal(ProviderError.ModelMissing, await ErrorOf(() => new OllamaProvider("llama3.2:3b", tags).TestAsync(Ct)));
        await new OllamaProvider("qwen3.5:2b", tags).TestAsync(Ct);
        await new OllamaProvider("llama3.2", tags).TestAsync(Ct);   // "latest"
        Assert.Equal(ProviderError.ModelMissing, await ErrorOf(() => new OllamaProvider("x", new FakeHttp(HttpStatusCode.NotFound, """{"error":"model 'x' not found"}""")).AskAsync(Request(), Ct)));
    }

    // ------------------------------------------------------------------ connect / disconnect

    private sealed class FakeProvider(ProviderError? fail = null) : IAssistantProvider
    {
        public int Checks { get; private set; }
        public string? Key { get; init; }
        public string Name => "Fake";
        public Task<string> AskAsync(AssistantRequest request, CancellationToken cancellationToken) => Task.FromResult("ok");
        public Task TestAsync(CancellationToken cancellationToken)
        {
            Checks++;
            return fail is { } e ? throw new ProviderException(e) : Task.CompletedTask;
        }
    }

    private static Func<AiProvider, KeyStore> TempKeys()
    {
        var dir = Directory.CreateTempSubdirectory("phm-connect-").FullName;
        return p => new KeyStore(Path.Combine(dir, $"key-{p}.bin"));
    }

    [Fact]
    public async Task Connect_checks_the_key_then_stores_it_encrypted_and_turns_smarter_answers_on()
    {
        var a = new AssistantSettings();
        var keys = TempKeys();
        var saves = 0;
        FakeProvider? made = null;
        string? keyGiven = null;
        var flow = new ConnectFlow(a, () => saves++, keys, (p, k, m) => { keyGiven = k; return made = new FakeProvider(); });
        var r = await flow.ConnectAsync(AiProvider.Groq, "  gsk_live_key_1234  ", Ct);
        Assert.True(r.Connected);
        Assert.Null(r.Error);
        Assert.Equal(1, made!.Checks);
        Assert.Equal("gsk_live_key_1234", keyGiven);
        Assert.Equal("gsk_live_key_1234", keys(AiProvider.Groq).Load());
        Assert.DoesNotContain("gsk_live_key_1234", Encoding.UTF8.GetString(File.ReadAllBytes(keys(AiProvider.Groq).FilePath)));
        Assert.True(a.SmarterAnswers);
        Assert.Equal(AiProvider.Groq, a.Provider);
        Assert.True(SmartConnection.IsOn(a, keys));
        Assert.Equal(1, saves);
    }

    [Theory]
    [InlineData(ProviderError.InvalidKey)]
    [InlineData(ProviderError.NoInternet)]
    public async Task A_key_that_doesnt_work_is_not_stored(ProviderError error)
    {
        var a = new AssistantSettings();
        var keys = TempKeys();
        var r = await new ConnectFlow(a, () => { }, keys, (_, _, _) => new FakeProvider(error)).ConnectAsync(AiProvider.Gemini, "AIza-bad", Ct);
        Assert.False(r.Connected);
        Assert.Equal(error, r.Error);
        Assert.False(keys(AiProvider.Gemini).HasKey);
        Assert.False(a.SmarterAnswers);
    }

    [Fact]
    public async Task An_empty_key_is_refused_without_any_call()
    {
        var calls = 0;
        var r = await new ConnectFlow(new AssistantSettings(), () => { }, TempKeys(), (_, _, _) => { calls++; return new FakeProvider(); })
            .ConnectAsync(AiProvider.Claude, "   ", Ct);
        Assert.False(r.Connected);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task A_free_limit_used_up_still_connects_and_says_so()
    {
        var a = new AssistantSettings();
        var r = await new ConnectFlow(a, () => { }, TempKeys(), (_, _, _) => new FakeProvider(ProviderError.LimitReached)).ConnectAsync(AiProvider.Groq, "gsk", Ct);
        Assert.True(r.Connected);
        Assert.Equal(ProviderError.LimitReached, r.Error);
    }

    [Fact]
    public async Task Ollama_connects_without_a_key_and_disconnect_turns_everything_off()
    {
        var a = new AssistantSettings { FirstSendConfirmed = true };
        var keys = TempKeys();
        var flow = new ConnectFlow(a, () => { }, keys, (_, k, _) => { Assert.Null(k); return new FakeProvider(); });
        Assert.True((await flow.ConnectAsync(AiProvider.Ollama, null, Ct)).Connected);
        Assert.True(SmartConnection.IsOn(a, keys));
        Assert.False(a.FirstSendConfirmed);   // a different provider: "what will be sent" again

        var groq = new ConnectFlow(a, () => { }, keys, (_, _, _) => new FakeProvider());
        await groq.ConnectAsync(AiProvider.Groq, "gsk", Ct);
        Assert.True(keys(AiProvider.Groq).HasKey);
        groq.Disconnect();
        Assert.False(keys(AiProvider.Groq).HasKey);
        Assert.False(a.SmarterAnswers);
        Assert.False(SmartConnection.IsOn(a, keys));
    }

    [Fact]
    public void Each_provider_has_its_own_key_file_and_claude_keeps_the_old_one()
    {
        var names = AiProviders.All.Where(p => p.NeedsKey).Select(p => Path.GetFileName(KeyStore.For(p.Kind).FilePath)).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Equal("assistant-key.bin", Path.GetFileName(KeyStore.For(AiProvider.Claude).FilePath));
    }

    // ------------------------------------------------------------------ copying chat text

    [Fact]
    public void Copy_message_is_the_answer_in_plain_text()
    {
        var r = new AssistantReply(Intent.Crashes, true, ReplyLine.L("Ask.Unknown"),
            [ReplyLine.L("Ask.Ev.NoSpellsWeek"), ReplyLine.L("Ask.Ev.NoSpellsWeek"), ReplyLine.L("Ask.Ev.NoSpellsWeek"), ReplyLine.L("Ask.Ev.NoSpellsWeek")],
            ReplyLine.L("Ask.Range.Now"), ReplyLine.L("Ask.Do.Nothing"), Core.Tips.TipSafety.SafeForAnyone, [ReplyLine.L("Ask.Crash.Note.Cause")]);
        var b = AssistantViewModel.OfflineBubble(r, ProviderError.NoInternet, "Groq");
        var text = b.CopyText;
        var lines = text.Split('\n');
        Assert.Equal(b.Headline, lines[0]);
        Assert.Equal(4, lines.Count(l => l.StartsWith("• ", StringComparison.Ordinal)));   // visible and "More" bullets
        Assert.Contains(lines, l => l.StartsWith(App.Localization.Loc.T("Ask.WhatToDo"), StringComparison.Ordinal) && l.EndsWith($"[{b.SafetyWord}]", StringComparison.Ordinal));
        Assert.Contains(b.Notes[0], text);
        // No time, no source line, no error banner, no invisible wrap marks.
        Assert.DoesNotContain(b.Source, text);
        Assert.DoesNotContain(b.Error, text);
        Assert.DoesNotContain(b.Meta, text);
        Assert.DoesNotContain('​', text);
    }

    [Fact]
    public void Stop_code_names_copy_without_their_wrap_marks()
    {
        var b = new ChatMessageViewModel { Headline = "Blue screen", Bullets = ["0x7E (SYSTEM_​THREAD_​EXCEPTION)"] };
        Assert.Contains("SYSTEM_THREAD_EXCEPTION", b.CopyText);
        Assert.Equal("a_b", ChatMessageViewModel.Clean("a_​b"));
    }

    [Fact]
    public void User_messages_and_smarter_answers_copy_their_whole_text()
    {
        Assert.Equal("is my pc ok?", new ChatMessageViewModel { IsUser = true, Text = "is my pc ok?", PlainText = "is my pc ok?" }.CopyText);
        var smart = new ChatMessageViewModel { Text = "First.", MoreText = "Second.", PlainText = "First.\n\nSecond." };
        Assert.Equal("First.\n\nSecond.", smart.CopyText);
    }

    private static void Sta(Action test)
    {
        Exception? error = null;
        var t = new Thread(() => { try { test(); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new Xunit.Sdk.XunitException(error.ToString());
    }

    [Fact]
    public void Ctrl_A_selects_the_whole_bubble_and_Ctrl_C_copies_the_message() => Sta(() =>
    {
        var m = new ChatMessageViewModel { Headline = "Headline", Bullets = ["one", "two"] };
        var head = new TextBox { IsReadOnly = true, Text = "Headline" };
        var one = new TextBox { IsReadOnly = true, Text = "one" };
        var two = new TextBox { IsReadOnly = true, Text = "two" };
        var bubble = new Border { Tag = m, Child = new StackPanel { Children = { head, one, two } } };
        var other = new TextBox { IsReadOnly = true, Text = "another message" };
        var otherBubble = new Border { Tag = new ChatMessageViewModel { IsUser = true, Text = "another message", PlainText = "another message" }, Child = other };
        var w = new Window { Content = new StackPanel { Children = { bubble, otherBubble } }, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Width = 300, Height = 300 };
        w.Show();
        try
        {
            var copied = new List<string>();
            var sel = new ChatTextSelection(copied.Add);

            Assert.False(sel.HandleKey(one, Key.A, ModifierKeys.None));   // plain "a" is not select-all
            Assert.True(sel.HandleKey(one, Key.A, ModifierKeys.Control));
            Assert.All([head, one, two], t => Assert.Equal(t.Text.Length, t.SelectionLength));
            Assert.Equal(0, other.SelectionLength);
            Assert.Same(m, sel.AllSelected);

            Assert.True(sel.HandleKey(two, Key.C, ModifierKeys.Control));
            Assert.Equal(m.CopyText, Assert.Single(copied));

            // Clicking into another message drops the bubble's highlight; Ctrl+C then copies just the selected words.
            sel.Clear(other);
            Assert.All([head, one, two], t => Assert.Equal(0, t.SelectionLength));
            other.Select(0, 7);
            sel.HandleKey(other, Key.C, ModifierKeys.Control);
            Assert.Equal("another", copied[^1]);

            // "Copy message" from the menu: the whole message, whatever is selected.
            sel.CopyMessage(one);
            Assert.Equal(m.CopyText, copied[^1]);
            // "Copy" with nothing selected in that box: the message too.
            sel.CopyFromMenu(head);
            Assert.Equal(m.CopyText, copied[^1]);
        }
        finally { w.Close(); }
    });
}

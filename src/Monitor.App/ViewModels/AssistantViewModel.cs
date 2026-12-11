using System.Collections.ObjectModel;
using System.Text;
using System.Windows.Media;
using PcHeatMonitor.App.Assistant;
using PcHeatMonitor.App.Localization;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.App.Tips;
using PcHeatMonitor.App.Ui;
using PcHeatMonitor.Core.Assistant;
using PcHeatMonitor.Core.History;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using PcHeatMonitor.Core.Tips;

namespace PcHeatMonitor.App.ViewModels;

/// <summary>Reply lines → words in the current language (same formatting as tips' evidence).</summary>
public static class ReplyText
{
    public static string Render(ReplyLine l) => Loc.T(l.Key, [.. l.Args.Select(TipText.Arg)]);

    /// <summary>The whole answer as plain text (saved chat, and earlier turns sent with a Smarter question).</summary>
    public static string Plain(AssistantReply r)
    {
        var sb = new StringBuilder(Render(r.Headline));
        foreach (var e in r.Evidence) sb.Append("\n• ").Append(Render(e));
        if (r.Range is { } range) sb.Append('\n').Append(Render(range));
        if (r.Todo is { } todo)
            sb.Append('\n').Append(Loc.T("Ask.WhatToDo")).Append(' ').Append(Render(todo))
              .Append(r.Safety is { } s ? $" [{TipText.Safety(s)}]" : "");
        foreach (var n in r.Notes) sb.Append('\n').Append(Render(n));
        if (r.Advice.Count > 0)
        {
            sb.Append('\n').Append(Loc.T("Ask.Advice.Label"));
            foreach (var a in r.Advice) sb.Append("\n• ").Append(Render(a));
        }
        return sb.ToString();
    }
}

/// <summary>
/// One bubble in the chat (task 13: compact, like a messaging app). Visible: the headline and up to 3 bullets; the
/// rest (more evidence, "Measured …", what to do, notes, general advice) sits behind "More ▸".
/// </summary>
public sealed class ChatMessageViewModel : ObservableObject
{
    /// <summary>How many bullets show before "More ▸".</summary>
    public const int VisibleBullets = 3;

    private bool _showMore;

    public bool IsUser { get; init; }
    public bool IsAssistant => !IsUser && !IsTyping;
    /// <summary>The "…" bubble while an answer is on its way.</summary>
    public bool IsTyping { get; init; }
    public bool IsUserMessage => IsUser;

    /// <summary>"14:05" (and "· Offline answer" for answers), small under the bubble.</summary>
    public string Meta { get; init; } = "";

    /// <summary>The user's question, or the first paragraph of a saved / Smarter answer.</summary>
    public string Text { get; init; } = "";
    public bool HasText => Text.Length > 0;
    /// <summary>The rest of a saved / Smarter answer (behind "More ▸").</summary>
    public string MoreText { get; init; } = "";
    public bool HasMoreText => MoreText.Length > 0;

    // Offline answer, structured (evidence first).
    public string Headline { get; init; } = "";
    public bool HasHeadline => Headline.Length > 0;
    public IReadOnlyList<string> Bullets { get; init; } = [];
    public bool HasBullets => Bullets.Count > 0;
    /// <summary>The visible bullets are general advice (then they carry the "not measured" label).</summary>
    public bool BulletsAreAdvice { get; init; }
    public IReadOnlyList<string> MoreEvidence { get; init; } = [];
    public bool HasMoreEvidence => MoreEvidence.Count > 0;
    public string Range { get; init; } = "";
    public bool HasRange => Range.Length > 0;
    public string Todo { get; init; } = "";
    public bool HasTodo => Todo.Length > 0;
    public string SafetyWord { get; init; } = "";
    public Brush SafetyBrush { get; init; } = Brushes.Gray;
    public bool HasSafety => SafetyWord.Length > 0;
    /// <summary>Safety shown next to the advice label (general answers have no "What to do" line).</summary>
    public bool AdviceSafety => HasSafety && !HasTodo;
    public IReadOnlyList<string> Notes { get; init; } = [];
    public bool HasNotes => Notes.Count > 0;
    public IReadOnlyList<string> Advice { get; init; } = [];
    public bool HasAdvice => Advice.Count > 0;

    /// <summary>A button under the answer (open Reliability Monitor, open Settings → Assistant).</summary>
    public ReplyAction Action { get; init; }
    public string ActionLabel { get; init; } = "";
    public bool HasAction => Action != ReplyAction.None;

    /// <summary>"Offline answer · from this PC's numbers" or "Smarter answer · Anthropic" (in "More").</summary>
    public string Source { get; init; } = "";
    public bool HasSource => Source.Length > 0;
    /// <summary>Why a Smarter answer didn't come (then the offline answer is shown).</summary>
    public string Error { get; init; } = "";
    public bool HasError => Error.Length > 0;
    public bool IsSmart { get; init; }

    /// <summary>Something worth opening "More ▸" for (the source line alone isn't).</summary>
    public bool HasMore => HasMoreEvidence || HasRange || HasTodo || HasNotes || (HasAdvice && !BulletsAreAdvice) || HasMoreText;

    /// <summary>"More ▸" is open.</summary>
    public bool ShowMore { get => _showMore; set => Set(ref _showMore, value); }

    /// <summary>Plain text of this bubble, for the saved chat and for context sent with a later Smarter question.</summary>
    public string PlainText { get; init; } = "";

    private bool _copied;

    /// <summary>"Copied ✓" shows for a moment after the copy icon (task 14).</summary>
    public bool Copied { get => _copied; set => Set(ref _copied, value); }

    /// <summary>
    /// What "Copy message" and the copy icon put on the clipboard (task 14): plain text, the answer itself (headline,
    /// bullets, what to do, notes, general advice), without the time, the source line or the error banner.
    /// </summary>
    public string CopyText => Clean(BuildCopyText());

    /// <summary>Copied text without the invisible wrap points put into long stop-code names (task 13).</summary>
    public static string Clean(string text) => text.Replace("\u200B", "", StringComparison.Ordinal);

    private string BuildCopyText()
    {
        {
            if (IsUser) return PlainText.Length > 0 ? PlainText.Trim() : Text.Trim();
            // Smarter answers are markdown (task 15): copied as plain text, without asterisks or backticks.
            if (!HasHeadline) return ChatMarkdown.ToPlain(PlainText.Length > 0 ? PlainText : Text + (HasMoreText ? "\n\n" + MoreText : "")).Trim();
            var sb = new StringBuilder(Headline);
            if (HasText) sb.Append('\n').Append(Text);
            if (BulletsAreAdvice) sb.Append('\n').Append(Loc.T("Ask.Advice.Label"));
            foreach (var b in Bullets.Concat(MoreEvidence)) sb.Append("\n• ").Append(b);
            if (HasTodo) sb.Append('\n').Append(Loc.T("Ask.WhatToDo")).Append(' ').Append(Todo).Append(HasSafety ? $" [{SafetyWord}]" : "");
            foreach (var n in Notes) sb.Append('\n').Append(n);
            if (HasAdvice && !BulletsAreAdvice)
            {
                sb.Append('\n').Append(Loc.T("Ask.Advice.Label"));
                foreach (var a in Advice) sb.Append("\n• ").Append(a);
            }
            return sb.ToString().Trim();
        }
    }

    /// <summary>
    /// A long answer split for the compact bubble: the first part, then the rest behind "More ▸". Task 15: answers are
    /// short now (2–5 sentences or 4 bullets), so up to 700 characters stay whole; longer ones split at a blank line
    /// (never inside a list), or at a sentence end.
    /// </summary>
    public static (string Short, string More) Split(string text)
    {
        text = text.Trim();
        if (text.Length <= 700) return (text, "");
        var cut = text.LastIndexOf("\n\n", 500, StringComparison.Ordinal);
        if (cut < 120) cut = text.IndexOf("\n\n", StringComparison.Ordinal);
        if (cut < 0 || cut > 700) cut = SentenceEnd(text, 300);
        return cut <= 0 || cut >= text.Length - 1 ? (text, "") : (text[..cut].TrimEnd(), text[cut..].Trim());
    }

    private static int SentenceEnd(string text, int after)
    {
        for (var i = after; i < Math.Min(text.Length - 1, after + 160); i++)
            if (text[i] is '.' or '!' or '?' && char.IsWhiteSpace(text[i + 1])) return i + 1;
        return -1;
    }
}

public sealed record ChipViewModel(string Label, ParsedQuestion Question);

/// <summary>
/// "Ask about your PC" side panel (task 12). Offline by default; Smarter answers only when the user turned them on,
/// stored a key, and pressed Send (the exact payload is shown once before the first send). Answers only: nothing
/// here can change settings, hardware or processes.
/// </summary>
public sealed class AssistantViewModel : ObservableObject
{
    private readonly MonitorConnection _connection;
    private readonly Tips.TipsCoordinator _tips;
    private readonly Network.NetworkCoordinator? _network;
    private readonly AppSettings _settings;
    private readonly Func<AiProvider, KeyStore> _keys;
    private readonly ChatLog _log;
    private readonly Func<AiProvider, string?, string, IAssistantProvider> _providerFactory;
    private readonly List<ChatEntry> _saved;

    private string _input = "", _previewText = "";
    private bool _busy, _showPreview, _confirming;
    private IReadOnlyList<ChipViewModel> _chips = [];
    private (string Text, ParsedQuestion Q)? _pending;

    /// <summary>The last question answered (task 15): "why?", "and the CPU?" and "explain more" build on it.</summary>
    private ParsedQuestion? _lastTopic;

    // Cached slow facts (hot spells and week history come from the service over the pipe).
    private IReadOnlyList<HeatEpisode> _episodes = [];
    private Dictionary<string, IReadOnlyList<HistoryPoint>> _week = new();
    private DateTimeOffset _slowFetched = DateTimeOffset.MinValue;
    private Task? _slowTask;
    private CrashLog? _crashes;

    public AssistantViewModel(MonitorConnection connection, Tips.TipsCoordinator tips, Network.NetworkCoordinator? network, AppSettings settings,
        Func<AiProvider, KeyStore>? keys = null, ChatLog? log = null, Func<AiProvider, string?, string, IAssistantProvider>? providerFactory = null)
    {
        _connection = connection;
        _tips = tips;
        _network = network;
        _settings = settings;
        _keys = keys ?? KeyStore.For;
        _log = log ?? new ChatLog();
        _providerFactory = providerFactory ?? ((kind, key, model) => ProviderFactory.Create(kind, key, model));
        _saved = _log.Load();
        foreach (var e in _saved)
        {
            var user = e.Role == ChatRole.User;
            var (text, more) = user ? (e.Text, "") : ChatMessageViewModel.Split(e.Text);
            Messages.Add(new ChatMessageViewModel
            {
                IsUser = user, Text = text, MoreText = more, PlainText = e.Text, IsSmart = e.Smart, Meta = Format.Time(e.Time),
                Source = user ? "" : Loc.T(e.Smart ? "Ask.Source.SmartSaved" : "Ask.Source.OfflineSaved"),
            });
        }
    }

    /// <summary>How long the "…" bubble shows before an offline answer (task 13: 300–600 ms, so it reads as a reply).</summary>
    internal static TimeSpan TypingDelay { get; set; } = TimeSpan.FromMilliseconds(450);

    public ObservableCollection<ChatMessageViewModel> Messages { get; } = [];
    public bool IsEmpty => Messages.Count == 0;

    public IReadOnlyList<ChipViewModel> Chips { get => _chips; private set => Set(ref _chips, value); }

    public string Input
    {
        get => _input;
        set { if (Set(ref _input, value)) { Raise(nameof(CanSend)); if (ShowPreview) _ = RefreshPreviewAsync(); } }
    }

    public bool IsBusy { get => _busy; private set { if (Set(ref _busy, value)) Raise(nameof(CanSend)); } }
    public bool CanSend => !IsBusy && !Confirming && Input.Trim().Length > 0;

    /// <summary>Smarter answers can be used: connected (a key stored; Ollama needs none).</summary>
    public bool SmartOn => SmartConnection.IsOn(_settings.Assistant, _keys);

    /// <summary>The connected provider (task 14).</summary>
    public AiProviderInfo Provider => AiProviders.Get(_settings.Assistant.Provider);

    /// <summary>The AI runs on this PC (Ollama): nothing leaves it, so no "what will be sent" step.</summary>
    public bool SmartLocal => SmartOn && Provider.Local;
    public bool SmartCloud => SmartOn && !Provider.Local;

    public string BadgeText => Loc.T(Provider.Local ? "Ask.Badge.Local" : "Ask.Badge.Ai");
    public string BadgeTip => Provider.Local ? Loc.T("Ask.Badge.Local.Tip") : Loc.T("Ask.Badge.Ai.Tip", Provider.Name);
    public string ConfirmTitle => Loc.T("Ask.Confirm.Title", Provider.Name);
    public string ConfirmSend => Loc.T("Ask.Confirm.Send", Provider.Name);

    /// <summary>The honest note under "What will be sent ▸", per provider.</summary>
    public string AiNote => Provider.Kind switch
    {
        AiProvider.Claude => Loc.T("Ask.Ai.Note", Provider.Name),
        AiProvider.Gemini => Loc.T("Ask.Ai.Note.Free", Provider.Name) + " " + Loc.T("Connect.Gemini.Improve"),
        _ => Loc.T("Ask.Ai.Note.Free", Provider.Name),
    };

    /// <summary>"What will be sent ▸" is open.</summary>
    public bool ShowPreview { get => _showPreview; set { if (Set(ref _showPreview, value) && value) _ = RefreshPreviewAsync(); } }
    public string PreviewText { get => _previewText; private set => Set(ref _previewText, value); }

    /// <summary>First Smarter send: the exact payload is shown and must be confirmed once.</summary>
    public bool Confirming { get => _confirming; private set { if (Set(ref _confirming, value)) Raise(nameof(CanSend)); } }

    public string BusyText => SmartOn ? Loc.T("Ask.Busy.Smart", Provider.Name) : Loc.T("Ask.Busy");

    /// <summary>Settings changed (Smarter on/off, key added or removed): badge, footer and hints follow.</summary>
    public void SettingsChanged()
    {
        foreach (var n in new[] { nameof(SmartOn), nameof(BusyText), nameof(Provider), nameof(SmartLocal), nameof(SmartCloud), nameof(BadgeText),
                     nameof(BadgeTip), nameof(ConfirmTitle), nameof(ConfirmSend), nameof(AiNote) })
            Raise(n);
        if (!SmartOn) { ShowPreview = false; Confirming = false; _pending = null; }
        else if (ShowPreview) _ = RefreshPreviewAsync();
    }

    /// <summary>The panel opened: fresh chips from what's happening now.</summary>
    public async Task OpenAsync()
    {
        Raise(nameof(SmartOn));
        Chips = SuggestedQuestions.For(Live()).Select(Chip).ToList();
        var facts = await FactsAsync();
        Chips = SuggestedQuestions.For(facts).Select(Chip).ToList();
    }

    private static ChipViewModel Chip(SuggestedQuestion q) => new(ReplyText.Render(q.Label), q.Question);

    public Task SendAsync() => AskAsync(Input.Trim(), null);

    public Task AskChipAsync(ChipViewModel chip) => AskAsync(chip.Label, chip.Question);

    public async Task AskAsync(string text, ParsedQuestion? parsed)
    {
        if (IsBusy || Confirming || text.Length == 0) return;
        var facts = await FactsAsync();
        parsed ??= QuestionParser.Parse(text, facts.Now, _lastTopic);
        if (SmartCloud && !_settings.Assistant.FirstSendConfirmed)
        {
            // Show exactly what would leave the PC, and wait for "Send".
            _pending = (text, parsed);
            PreviewText = BuildRequest(text, facts).PreviewText;
            Confirming = true;
            return;
        }
        Input = "";
        await RunAsync(text, parsed, facts);
    }

    /// <summary>"Send to Groq" (or the connected provider) under the one-time preview.</summary>
    public async Task ConfirmAsync()
    {
        if (_pending is not { } p) { Confirming = false; return; }
        _settings.Assistant.FirstSendConfirmed = true;
        _settings.Save();
        _pending = null;
        Confirming = false;
        Input = "";
        await RunAsync(p.Text, p.Q, await FactsAsync());
    }

    /// <summary>"Cancel" under the one-time preview: nothing is sent; the question stays in the box.</summary>
    public void CancelConfirm()
    {
        if (_pending is { } p) Input = p.Text;
        _pending = null;
        Confirming = false;
    }

    private AssistantRequest BuildRequest(string text, PcFacts facts) =>
        AssistantService.BuildRequest(text, facts,
            new SmartOptions(_settings.Assistant.IncludeProgramNames, _settings.Assistant.WebSearch && Provider.WebSearch, Loc.Instance.Language),
            History(), PrivateWords(), TipText.Title);

    /// <summary>Names that must never leave the PC, whatever they're found in.</summary>
    internal static IReadOnlyList<string?> PrivateWords() =>
        [Environment.UserName, Environment.MachineName, Environment.UserDomainName,
         Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)];

    private IReadOnlyList<ChatTurn> History() =>
        [.. Messages.Where(m => m.PlainText.Length > 0).Select(m => new ChatTurn(m.IsUser ? ChatRole.User : ChatRole.Assistant, m.PlainText))];

    private async Task RunAsync(string text, ParsedQuestion parsed, PcFacts facts)
    {
        AddMessage(new ChatMessageViewModel { IsUser = true, Text = text, PlainText = text, Meta = Format.Time(facts.Now) }, new ChatEntry(facts.Now, ChatRole.User, text));
        IsBusy = true;
        var typing = new ChatMessageViewModel { IsTyping = true };
        Messages.Add(typing);
        try
        {
            var started = DateTimeOffset.Now;
            var provider = SmartOn ? _providerFactory(Provider.Kind, Provider.NeedsKey ? _keys(Provider.Kind).Load() : null, _settings.Assistant.ModelFor(Provider.Kind)) : null;
            var request = provider is null ? null : BuildRequest(text, facts);
            var turn = await AssistantService.AskAsync(parsed, request, facts, provider);
            if (!turn.Offline.Understood)
            {
                // Task 13: never guess. Logged without the question (it may hold private words).
                Log.Info($"Assistant: not sure (confidence {parsed.Confidence:0.00}, closest {parsed.Guess?.ToString() ?? "none"}); said so instead of guessing.");
                if (!SmartOn)
                    turn = turn with { Offline = turn.Offline with { Notes = [.. turn.Offline.Notes, ReplyLine.L("Ask.Unknown.Smart")], Action = ReplyAction.AssistantSettings } };
            }
            if (provider is not null) Log.Info(turn.Error is { } err ? $"Assistant: Smarter answer failed ({err}), offline answer shown." : "Assistant: Smarter answer received.");
            // A short "…" so an instant offline answer reads as a reply, not a flicker.
            var left = TypingDelay - (DateTimeOffset.Now - started);
            if (left > TimeSpan.Zero) await Task.Delay(left);
            var bubble = turn.Smart is { } s ? SmartBubble(s, turn.ProviderName!) : OfflineBubble(turn.Offline, turn.Error, turn.ProviderName, parsed.FollowUp);
            if (turn.Offline.Understood && parsed.Intent != Intent.Meta) _lastTopic = parsed with { FollowUp = false };
            Messages.Remove(typing);
            AddMessage(bubble, new ChatEntry(DateTimeOffset.Now, ChatRole.Assistant, bubble.PlainText, turn.Smart is not null));
            // Next suggestions, without the question just answered.
            Chips = SuggestedQuestions.For(facts, 5).Where(q => q.Question.Intent != parsed.Intent || q.Question.Part != parsed.Part)
                .Take(4).Select(Chip).ToList();
        }
        finally
        {
            Messages.Remove(typing);
            IsBusy = false;
        }
    }

    private ChatMessageViewModel SmartBubble(string text, string provider)
    {
        var (first, more) = ChatMessageViewModel.Split(text);
        return new()
        {
            Text = first, MoreText = more, PlainText = text, IsSmart = true,
            Meta = $"{Format.Time(DateTimeOffset.Now)} · {Loc.T("Ask.Meta.Smart")}",
            Source = Loc.T("Ask.Source.Smart", provider, _settings.Assistant.ModelFor(Provider.Kind)),
        };
    }

    /// <summary>
    /// An offline answer, compact: headline + up to 3 bullets (evidence; or general advice when there's none; or, when
    /// the question wasn't understood, its notes), the rest behind "More ▸".
    /// </summary>
    internal static ChatMessageViewModel OfflineBubble(AssistantReply r, ProviderError? error, string? provider, bool allDetails = false)
    {
        var evidence = r.Evidence.Select(ReplyText.Render).ToList();
        var advice = r.Advice.Select(ReplyText.Render).ToList();
        var notes = r.Notes.Select(ReplyText.Render).ToList();
        List<string> bullets;
        var bulletsAreAdvice = false;
        // Not understood, or a remark about the last answer (task 15): the explanation shows at once, not behind "More".
        if (!r.Understood || r.Intent == Intent.Meta) { bullets = notes; notes = []; }
        // A follow-up ("why?", "explain more") shows every detail at once (task 15), not the same compact answer again.
        else if (evidence.Count > 0 && allDetails) { bullets = evidence; evidence = []; }
        else if (evidence.Count > 0) { bullets = [.. evidence.Take(ChatMessageViewModel.VisibleBullets)]; evidence = [.. evidence.Skip(ChatMessageViewModel.VisibleBullets)]; }
        else if (advice.Count > 0) { bullets = advice; advice = []; bulletsAreAdvice = true; }
        else bullets = [];
        if (bulletsAreAdvice) evidence = [];

        return new()
        {
            Headline = ReplyText.Render(r.Headline),
            Bullets = bullets,
            BulletsAreAdvice = bulletsAreAdvice,
            MoreEvidence = evidence,
            Range = r.Range is { } range ? ReplyText.Render(range) : "",
            Todo = r.Todo is { } todo ? ReplyText.Render(todo) : "",
            SafetyWord = r.Safety is { } s && (r.Todo is not null || r.Advice.Count > 0) ? TipText.Safety(s) : "",
            SafetyBrush = r.Safety switch
            {
                TipSafety.SafeForAnyone => Format.StatusBrush(HeatStatus.Fine),
                TipSafety.Careful => Format.StatusBrush(HeatStatus.Warm),
                _ => Format.StatusBrush(HeatStatus.Hot),
            },
            Notes = notes,
            Advice = advice,
            Action = r.Action,
            ActionLabel = r.Action switch
            {
                ReplyAction.ReliabilityMonitor => Loc.T("Ask.Action.Reliability"),
                ReplyAction.AssistantSettings => Loc.T("Ask.Action.AssistantSettings"),
                _ => "",
            },
            Meta = $"{Format.Time(DateTimeOffset.Now)} · {Loc.T("Ask.Meta.Offline")}",
            Source = Loc.T("Ask.Source.Offline"),
            Error = error is { } e ? ErrorText(e, provider) : "",
            PlainText = ReplyText.Plain(r),
        };
    }

    /// <summary>
    /// Why a Smarter answer didn't come, in plain words. A free provider's 429 is "Free limit reached, try again later"
    /// (task 14); a paid one's is a usage or spending limit.
    /// </summary>
    internal static string ErrorText(ProviderError e, string? provider)
    {
        var free = AiProviders.All.FirstOrDefault(p => p.Name == provider) is { Paid: false };
        return e == ProviderError.LimitReached && free ? Loc.T("Ask.Error.LimitReached.Free", provider ?? "") : Loc.T($"Ask.Error.{e}", provider ?? "");
    }

    private void AddMessage(ChatMessageViewModel m, ChatEntry entry)
    {
        Messages.Add(m);
        _saved.Add(entry);
        _log.Save(_saved);
        Raise(nameof(IsEmpty));
    }

    /// <summary>"Clear chat": the panel and the saved file.</summary>
    public void Clear()
    {
        Messages.Clear();
        _saved.Clear();
        _lastTopic = null;
        _log.Clear();
        Raise(nameof(IsEmpty));
    }

    private async Task RefreshPreviewAsync()
    {
        if (!SmartOn) { PreviewText = ""; return; }
        var facts = await FactsAsync();
        var q = Input.Trim();
        PreviewText = BuildRequest(q.Length > 0 ? q : Loc.T("Ask.Preview.YourQuestion"), facts).PreviewText;
    }

    // ------------------------------------------------------------------ facts

    /// <summary>What's known right now without asking the service anything (for instant chips).</summary>
    private PcFacts Live()
    {
        var latest = _connection.Latest;
        return new PcFacts(DateTimeOffset.Now,
            latest?.Snapshot.Components ?? [],
            latest?.Statuses ?? [],
            latest?.TopPrograms ?? [],
            [.. _episodes, .. latest?.OpenEpisodes ?? []],
            _week,
            _network is { Enabled: true } n ? n.State : null,
            [.. _tips.Current, .. _network?.Tips ?? []],
            _tips.Bottleneck,
            _settings.Tips,
            FormFactorProbe.Current,
            _crashes);
    }

    /// <summary>
    /// Live facts plus the last 7 days of hot spells and history (fetched at most every 2 minutes). A question asked
    /// while a fetch is running waits for it, so answers never miss the week's history.
    /// </summary>
    public async Task<PcFacts> FactsAsync()
    {
        if (_slowTask is null || (_slowTask.IsCompleted && DateTimeOffset.Now - _slowFetched > TimeSpan.FromMinutes(2)))
            _slowTask = LoadSlowAsync();
        await _slowTask;
        return Live();
    }

    private async Task LoadSlowAsync()
    {
        // Blue screens and unexpected restarts: Windows' System log, read here (task 13), off the UI thread.
        _crashes = await Task.Run(() => CrashLogReader.Read(TimeSpan.FromDays(30)));
        if (_connection.Latest is not { } latest) { _slowFetched = DateTimeOffset.MinValue; return; }
        try
        {
            var ev = await _connection.GetEventsAsync(7);
            if (ev.Ok) _episodes = ev.Events ?? [];
            var week = new Dictionary<string, IReadOnlyList<HistoryPoint>>();
            foreach (var s in latest.Statuses.Where(s => s.Kind != ComponentKind.Other))
            {
                var h = await _connection.GetHistoryAsync(s.ComponentId, HistoryRange.Week);
                if (h.Ok) week[s.ComponentId] = h.History ?? [];
            }
            _week = week;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log.Warn($"Assistant: history unavailable ({ex.GetType().Name}); answering from live numbers.");
        }
        _slowFetched = DateTimeOffset.Now;   // fetched (or failed): again in 2 minutes at the earliest
    }
}

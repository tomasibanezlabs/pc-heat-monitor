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
        return sb.ToString();
    }
}

/// <summary>One bubble in the chat.</summary>
public sealed class ChatMessageViewModel : ObservableObject
{
    public bool IsUser { get; init; }
    public bool IsAssistant => !IsUser;
    /// <summary>The user's question, a saved earlier answer, or a Smarter answer: shown as a paragraph.</summary>
    public string Text { get; init; } = "";
    public bool HasText => Text.Length > 0;

    // Offline answer, structured (evidence first).
    public string Headline { get; init; } = "";
    public bool HasHeadline => Headline.Length > 0;
    public IReadOnlyList<string> Evidence { get; init; } = [];
    public bool HasEvidence => Evidence.Count > 0;
    public string Range { get; init; } = "";
    public bool HasRange => Range.Length > 0;
    public string Todo { get; init; } = "";
    public bool HasTodo => Todo.Length > 0;
    public string SafetyWord { get; init; } = "";
    public Brush SafetyBrush { get; init; } = Brushes.Gray;
    public bool HasSafety => SafetyWord.Length > 0;
    public IReadOnlyList<string> Notes { get; init; } = [];
    public bool HasNotes => Notes.Count > 0;

    /// <summary>"Offline answer · from this PC's numbers" or "Smarter answer · Anthropic".</summary>
    public string Source { get; init; } = "";
    public bool HasSource => Source.Length > 0;
    /// <summary>Why a Smarter answer didn't come (then the offline answer is shown).</summary>
    public string Error { get; init; } = "";
    public bool HasError => Error.Length > 0;
    public bool IsSmart { get; init; }

    /// <summary>Plain text of this bubble, for the saved chat and for context sent with a later Smarter question.</summary>
    public string PlainText { get; init; } = "";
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
    private readonly KeyStore _keys;
    private readonly ChatLog _log;
    private readonly Func<string, string, IAssistantProvider> _providerFactory;
    private readonly List<ChatEntry> _saved;

    private string _input = "", _previewText = "";
    private bool _busy, _showPreview, _confirming;
    private IReadOnlyList<ChipViewModel> _chips = [];
    private (string Text, ParsedQuestion Q)? _pending;

    // Cached slow facts (hot spells and week history come from the service over the pipe).
    private IReadOnlyList<HeatEpisode> _episodes = [];
    private Dictionary<string, IReadOnlyList<HistoryPoint>> _week = new();
    private DateTimeOffset _slowFetched = DateTimeOffset.MinValue;
    private Task? _slowTask;
    private CrashLog? _crashes;

    public AssistantViewModel(MonitorConnection connection, Tips.TipsCoordinator tips, Network.NetworkCoordinator? network, AppSettings settings,
        KeyStore? keys = null, ChatLog? log = null, Func<string, string, IAssistantProvider>? providerFactory = null)
    {
        _connection = connection;
        _tips = tips;
        _network = network;
        _settings = settings;
        _keys = keys ?? new KeyStore();
        _log = log ?? new ChatLog();
        _providerFactory = providerFactory ?? ((key, model) => new AnthropicProvider(key, model));
        _saved = _log.Load();
        foreach (var e in _saved)
            Messages.Add(new ChatMessageViewModel { IsUser = e.Role == ChatRole.User, Text = e.Text, PlainText = e.Text, IsSmart = e.Smart,
                Source = e.Role == ChatRole.Assistant ? Loc.T(e.Smart ? "Ask.Source.SmartSaved" : "Ask.Source.OfflineSaved") : "" });
    }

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

    /// <summary>Smarter answers can be used: turned on and a key stored.</summary>
    public bool SmartOn => _settings.Assistant.SmarterAnswers && _keys.HasKey;

    /// <summary>"What will be sent ▸" is open.</summary>
    public bool ShowPreview { get => _showPreview; set { if (Set(ref _showPreview, value) && value) _ = RefreshPreviewAsync(); } }
    public string PreviewText { get => _previewText; private set => Set(ref _previewText, value); }

    /// <summary>First Smarter send: the exact payload is shown and must be confirmed once.</summary>
    public bool Confirming { get => _confirming; private set { if (Set(ref _confirming, value)) Raise(nameof(CanSend)); } }

    public string BusyText => Loc.T(SmartOn ? "Ask.Busy.Smart" : "Ask.Busy");

    /// <summary>Settings changed (Smarter on/off, key added or removed): badge, footer and hints follow.</summary>
    public void SettingsChanged()
    {
        Raise(nameof(SmartOn));
        Raise(nameof(BusyText));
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
        parsed ??= QuestionParser.Parse(text, facts.Now);
        if (SmartOn && !_settings.Assistant.FirstSendConfirmed)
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

    /// <summary>"Send to Anthropic" under the one-time preview.</summary>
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
            new SmartOptions(_settings.Assistant.IncludeProgramNames, _settings.Assistant.WebSearch, Loc.Instance.Language),
            History(), PrivateWords());

    /// <summary>Names that must never leave the PC, whatever they're found in.</summary>
    internal static IReadOnlyList<string?> PrivateWords() =>
        [Environment.UserName, Environment.MachineName, Environment.UserDomainName,
         Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)];

    private IReadOnlyList<ChatTurn> History() =>
        [.. Messages.Where(m => m.PlainText.Length > 0).Select(m => new ChatTurn(m.IsUser ? ChatRole.User : ChatRole.Assistant, m.PlainText))];

    private async Task RunAsync(string text, ParsedQuestion parsed, PcFacts facts)
    {
        AddMessage(new ChatMessageViewModel { IsUser = true, Text = text, PlainText = text }, new ChatEntry(facts.Now, ChatRole.User, text));
        IsBusy = true;
        try
        {
            var smart = SmartOn ? _keys.Load() : null;
            var provider = smart is null ? null : _providerFactory(smart, _settings.Assistant.Model);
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
            var bubble = turn.Smart is { } s ? SmartBubble(s, turn.ProviderName!) : OfflineBubble(turn.Offline, turn.Error, turn.ProviderName);
            AddMessage(bubble, new ChatEntry(DateTimeOffset.Now, ChatRole.Assistant, bubble.PlainText, turn.Smart is not null));
            Chips = SuggestedQuestions.For(facts).Select(Chip).ToList();
        }
        finally { IsBusy = false; }
    }

    private ChatMessageViewModel SmartBubble(string text, string provider) => new()
    {
        Text = text, PlainText = text, IsSmart = true,
        Source = Loc.T("Ask.Source.Smart", provider, _settings.Assistant.Model),
    };

    private static ChatMessageViewModel OfflineBubble(AssistantReply r, ProviderError? error, string? provider) => new()
    {
        Headline = ReplyText.Render(r.Headline),
        Evidence = [.. r.Evidence.Select(ReplyText.Render)],
        Range = r.Range is { } range ? ReplyText.Render(range) : "",
        Todo = r.Todo is { } todo ? ReplyText.Render(todo) : "",
        SafetyWord = r.Todo is not null && r.Safety is { } s ? TipText.Safety(s) : "",
        SafetyBrush = r.Safety switch
        {
            TipSafety.SafeForAnyone => Format.StatusBrush(HeatStatus.Fine),
            TipSafety.Careful => Format.StatusBrush(HeatStatus.Warm),
            _ => Format.StatusBrush(HeatStatus.Hot),
        },
        Notes = [.. r.Notes.Select(ReplyText.Render)],
        Source = Loc.T("Ask.Source.Offline"),
        Error = error is { } e ? Loc.T($"Ask.Error.{e}", provider ?? "") : "",
        PlainText = ReplyText.Plain(r),
    };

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

using PcHeatMonitor.Core.Assistant;
using PcHeatMonitor.App.Assistant;
using PcHeatMonitor.App.Localization;

namespace PcHeatMonitor.App.ViewModels;

/// <summary>Task 12: the "Ask about your PC" side panel and the footer's honest privacy line.</summary>
public sealed partial class DashboardViewModel
{
    private AssistantViewModel? _assistant;
    private bool _assistantOpen = SessionOpen;

    /// <summary>
    /// Open or closed, remembered while the app runs (the dashboard window is re-created each time it's shown). The
    /// app always starts with it closed (task 13).
    /// </summary>
    internal static bool SessionOpen { get; set; }

    /// <summary>Created on first use, so the saved chat isn't read until the panel opens.</summary>
    public AssistantViewModel Assistant => _assistant ??= new AssistantViewModel(_connection, _tips, _network,
        CurrentSettings ?? new Services.AppSettings());

    public bool AssistantOpen
    {
        get => _assistantOpen;
        set
        {
            if (!Set(ref _assistantOpen, value)) return;
            SessionOpen = value;
            if (value) { _dot.Seen(); AskHasSuggestion = false; _ = Assistant.OpenAsync(); }
        }
    }

    // ---------------- the dot on the chat button (task 13)

    private readonly SuggestionDot _dot = new();
    private bool _askDot;

    /// <summary>A small dot on the closed chat button: a hot spell just ended, so "What happened?" has an answer.</summary>
    public bool AskHasSuggestion { get => _askDot; private set => Set(ref _askDot, value); }

    internal void UpdateAskDot(bool hotSpellOpen, DateTimeOffset now) => AskHasSuggestion = _dot.Update(hotSpellOpen, AssistantOpen, now);

    /// <summary>
    /// "Private: no account, no telemetry. Nothing leaves this PC." — unless Smarter answers is on with a key; then it
    /// says that questions you send go to the provider (task 12, Part C).
    /// Task 14: with the AI on this PC (Ollama) "Nothing leaves this PC" stays true, so the line doesn't change.
    /// </summary>
    public string PrivacyLine => SmartAnswersOn && CurrentSettings is { } s && !AiProviders.Get(s.Assistant.Provider).Local
        ? Loc.T("Privacy.ShortAi", AiProviders.Get(s.Assistant.Provider).Name)
        : Loc.T("Privacy.Short");

    public bool SmartAnswersOn => CurrentSettings is { } s && SmartConnection.IsOn(s.Assistant);

    private void OnAssistantSettingsChanged()
    {
        Raise(nameof(PrivacyLine));
        Raise(nameof(SmartAnswersOn));
        _assistant?.SettingsChanged();
    }
}

/// <summary>
/// When the closed chat button shows its dot (task 13): one per hot spell that ends while the chat is closed; it goes
/// when the chat opens or after <see cref="For"/>. Never while a spell is still going, never twice for the same one.
/// </summary>
public sealed class SuggestionDot
{
    public static readonly TimeSpan For = TimeSpan.FromMinutes(30);

    private bool _hadSpell, _on;
    private DateTimeOffset _since;

    public bool Update(bool hotSpellOpen, bool chatOpen, DateTimeOffset now)
    {
        if (_hadSpell && !hotSpellOpen && !chatOpen) { _on = true; _since = now; }
        _hadSpell = hotSpellOpen;
        if (_on && (chatOpen || now - _since > For)) _on = false;
        return _on;
    }

    /// <summary>The chat was opened: the suggestion was seen.</summary>
    public void Seen() => _on = false;
}

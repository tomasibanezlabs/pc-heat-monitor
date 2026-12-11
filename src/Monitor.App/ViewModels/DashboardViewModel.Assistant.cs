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
            if (value) _ = Assistant.OpenAsync();
        }
    }

    /// <summary>
    /// "Private: no account, no telemetry. Nothing leaves this PC." — unless Smarter answers is on with a key; then it
    /// says that questions you send go to the provider (task 12, Part C).
    /// </summary>
    public string PrivacyLine => Loc.T(SmartAnswersOn ? "Privacy.ShortAi" : "Privacy.Short", "Anthropic");

    public bool SmartAnswersOn => CurrentSettings?.Assistant.SmarterAnswers == true && new KeyStore().HasKey;

    private void OnAssistantSettingsChanged()
    {
        Raise(nameof(PrivacyLine));
        Raise(nameof(SmartAnswersOn));
        _assistant?.SettingsChanged();
    }
}

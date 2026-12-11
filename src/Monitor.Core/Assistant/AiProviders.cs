namespace PcHeatMonitor.Core.Assistant;

/// <summary>Where "Smarter answers" come from (task 14). Order = the order of the setup cards.</summary>
public enum AiProvider { Groq, Gemini, Ollama, Claude }

/// <summary>A model the user can pick under "Advanced ▸"; prices in USD per million tokens when the provider bills.</summary>
public sealed record AiModelChoice(string Id, string Label, double? InputPerMTok = null, double? OutputPerMTok = null);

/// <summary>
/// One provider's facts, all hard-coded (no URL or model comes from settings or files except the model the user picked
/// from <see cref="Models"/>). Checked on the providers' official docs on <see cref="AiProviders.CheckedOn"/>; sources
/// in PROGRESS.md "Task 14".
/// </summary>
public sealed record AiProviderInfo(
    AiProvider Kind,
    string Name,
    bool Local,
    bool Paid,
    bool NeedsKey,
    // The free tier lets the provider use what's sent to improve its products (Google: said plainly in the card).
    bool FreeTierImprovesProducts,
    // The page where the user makes a key (or downloads the local app).
    string KeyUrl,
    string DefaultModel,
    IReadOnlyList<AiModelChoice> Models,
    // "Let the AI search the web" works with this provider.
    bool WebSearch)
{
    public AiModelChoice Model(string? id) => Models.FirstOrDefault(m => m.Id == id) ?? Models.First(m => m.Id == DefaultModel);
}

public static class AiProviders
{
    public const string CheckedOn = "2026-12-11";

    /// <summary>Groq: OpenAI-compatible, free tier without a card. Default suggestion in the setup.</summary>
    public static readonly AiProviderInfo Groq = new(AiProvider.Groq, "Groq", Local: false, Paid: false, NeedsKey: true,
        FreeTierImprovesProducts: false, "https://console.groq.com/keys", "openai/gpt-oss-120b",
        [
            new("openai/gpt-oss-120b", "GPT-OSS 120B"),
            new("openai/gpt-oss-20b", "GPT-OSS 20B"),
            new("llama-3.3-70b-versatile", "Llama 3.3 70B"),
        ], WebSearch: false);

    /// <summary>Google Gemini: free tier; on it Google may use what's sent to improve its products (said in the card).</summary>
    public static readonly AiProviderInfo Gemini = new(AiProvider.Gemini, "Google Gemini", Local: false, Paid: false, NeedsKey: true,
        FreeTierImprovesProducts: true, "https://aistudio.google.com/apikey", "gemini-3.5-flash-lite",
        [
            new("gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite"),
            new("gemini-3.1-flash-lite", "Gemini 3.1 Flash-Lite"),
        ], WebSearch: false);

    /// <summary>Ollama on this PC: free and private; slow without a graphics card.</summary>
    public static readonly AiProviderInfo Ollama = new(AiProvider.Ollama, "Ollama", Local: true, Paid: false, NeedsKey: false,
        FreeTierImprovesProducts: false, "https://ollama.com/download/windows", SmallOllamaModel,
        [
            new(SmallOllamaModel, "Llama 3.2 3B (2.0 GB)"),
            new("qwen3.5:2b", "Qwen 3.5 2B (about 3 GB)"),
        ], WebSearch: false);

    /// <summary>Anthropic Claude: paid, best. Cheapest current Haiku by default (task 14), not Opus.</summary>
    public static readonly AiProviderInfo Claude = new(AiProvider.Claude, "Anthropic", Local: false, Paid: true, NeedsKey: true,
        FreeTierImprovesProducts: false, "https://platform.claude.com/settings/keys", ClaudeHaiku,
        [
            new(ClaudeHaiku, "Claude Haiku 5.5", 0.10, 0.50),
            new(ClaudeSonnet, "Claude Sonnet 5.5", 2, 10),
            new(ClaudeOpus, "Claude Opus 5.5", 4, 20),
        ], WebSearch: true);

    public const string SmallOllamaModel = "llama3.2:3b";
    public const string ClaudeHaiku = "claude-haiku-5-5";
    public const string ClaudeSonnet = "claude-sonnet-5-5";
    public const string ClaudeOpus = "claude-opus-5-5";

    public static readonly IReadOnlyList<AiProviderInfo> All = [Groq, Gemini, Ollama, Claude];

    public static AiProviderInfo Get(AiProvider p) => All.First(x => x.Kind == p);

    /// <summary>
    /// A typical question's cost in US cents: ~3,000 tokens in (instructions + PC summary + question) and ~600 out.
    /// An estimate for the Advanced text; the provider bills the real amount. Null for free providers.
    /// </summary>
    public static double? TypicalCents(AiModelChoice m) =>
        m.InputPerMTok is { } i && m.OutputPerMTok is { } o ? (3000 * i + 600 * o) / 1_000_000 * 100 : null;
}

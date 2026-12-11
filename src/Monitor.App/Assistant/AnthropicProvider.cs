using System.Net.Http;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.App.Assistant;

/// <summary>
/// "Smarter answers" through Anthropic's Messages API with the user's own key (task 12, Part B). Official SDK
/// (package "Anthropic"); this class is the only place that references it, so the SDK is loaded only when the user
/// actually sends a Smarter question. Runs in the tray app, over HTTPS to api.anthropic.com, only on Send.
/// Checked 2026-12-10 on platform.claude.com/docs (models overview, pricing): see PROGRESS.md "Task 12".
/// </summary>
public sealed class AnthropicProvider(string apiKey, string model) : IAssistantProvider
{
    public string Name => "Anthropic";

    /// <summary>Per request; the SDK retries once on its own (connection errors, 429, 5xx).</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Models with the server-side refusal fallback ("default" routing). Haiku 5.5 has none.</summary>
    private static bool HasServerFallback(string m) => m is AiProviders.ClaudeOpus or AiProviders.ClaudeSonnet;

    public async Task<string> AskAsync(AssistantRequest request, CancellationToken cancellationToken)
    {
        var client = new AnthropicClient { ApiKey = apiKey, MaxRetries = 1, Timeout = RequestTimeout };
        var messages = new List<BetaMessageParam>();
        foreach (var m in request.Messages)
            messages.Add(m.Role == ChatRole.User
                ? new BetaUserMessageParam { Content = m.Text }
                : new BetaAssistantMessageParam { Content = m.Text });

        try
        {
            // A web search can pause a long turn ("pause_turn"): send the partial answer back to let it finish.
            for (var round = 0; round < 3; round++)
            {
                var p = new MessageCreateParams
                {
                    Model = model,
                    MaxTokens = 4000,
                    System = request.System,
                    Messages = messages,
                    // Chat-sized answers: medium effort (the default on Opus 5.5 and Haiku 5.5; set so every model matches).
                    OutputConfig = new BetaOutputConfig { Effort = Effort.Medium },
                };
                if (HasServerFallback(model)) p = p with { Betas = ["server-side-fallback-2026-07-01"], Fallbacks = new Default() };
                if (request.WebSearch) p = p with { Tools = [new BetaWebSearchTool20260318 { MaxUses = 3 }] };

                var response = await client.Beta.Messages.Create(p, cancellationToken).ConfigureAwait(false);
                if (response.StopReason == "refusal") throw new ProviderException(ProviderError.Refused);
                var text = string.Concat(response.Content.Select(b => b.TryPickText(out var t) ? t.Text : ""));
                if (response.StopReason != "pause_turn") return text;
                messages.Add(new BetaAssistantMessageParam { Content = response.Content.Select(b => new BetaContentBlockParam(b.Json)).ToList() });
            }
            throw new ProviderException(ProviderError.Other, "pause_turn did not finish");
        }
        catch (ProviderException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw Map(ex); }
    }

    /// <summary>The setup's check (task 14): one tiny message, at most 1 token back (a fraction of a US cent).</summary>
    public async Task TestAsync(CancellationToken cancellationToken)
    {
        var client = new AnthropicClient { ApiKey = apiKey, MaxRetries = 0, Timeout = TimeSpan.FromSeconds(30) };
        try
        {
            await client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = model,
                MaxTokens = 1,
                Messages = [new BetaUserMessageParam { Content = "OK?" }],
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) { throw Map(ex); }
    }

    /// <summary>SDK errors → the plain reasons the panel shows. Most specific first (the 5xx class also covers 529).</summary>
    internal static ProviderException Map(Exception ex) => ex switch
    {
        AnthropicUnauthorizedException or AnthropicForbiddenException => new(ProviderError.InvalidKey, null, ex),
        // Rate limits and spend limits (the spend-limit exception is a kind of rate-limit one).
        AnthropicRateLimitException => new(ProviderError.LimitReached, null, ex),
        AnthropicApiException { StatusCode: System.Net.HttpStatusCode.PaymentRequired } => new(ProviderError.LimitReached, null, ex),
        AnthropicOverloadedException or Anthropic5xxException => new(ProviderError.Busy, null, ex),
        AnthropicIOException or HttpRequestException => new(ProviderError.NoInternet, null, ex),
        OperationCanceledException or TimeoutException => new(ProviderError.Timeout, null, ex),
        _ => new(ProviderError.Other, ex.GetType().Name, ex),
    };
}

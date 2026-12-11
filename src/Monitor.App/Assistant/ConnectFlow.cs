using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.App.Assistant;

/// <summary>What the setup's "Connect" found.</summary>
/// <param name="Connected">Saved and turned on.</param>
/// <param name="Error">Why not (or, with <paramref name="Connected"/>, a free limit used up right now).</param>
public sealed record ConnectResult(bool Connected, ProviderError? Error = null);

/// <summary>
/// "Connect a smarter assistant" without the window (task 14), so tests can drive it with fake providers: check the
/// key (or the local model) with one tiny call, then store it encrypted and turn Smarter answers on; "Disconnect"
/// deletes the key and turns them off. Keys are never logged.
/// </summary>
public sealed class ConnectFlow(AssistantSettings settings, Action save, Func<AiProvider, KeyStore>? keys = null,
    Func<AiProvider, string?, string, IAssistantProvider>? factory = null)
{
    private readonly Func<AiProvider, KeyStore> _keys = keys ?? KeyStore.For;
    private readonly Func<AiProvider, string?, string, IAssistantProvider> _factory = factory ?? ((p, k, m) => ProviderFactory.Create(p, k, m));

    /// <summary>How long the "Connect" check may take (Ollama loads nothing for it, so this is plenty).</summary>
    public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(30);

    public bool IsConnected => SmartConnection.IsOn(settings, _keys);

    public async Task<ConnectResult> ConnectAsync(AiProvider kind, string? key, CancellationToken cancellationToken = default)
    {
        var info = AiProviders.Get(kind);
        key = key?.Trim();
        if (info.NeedsKey && string.IsNullOrEmpty(key)) return new(false, ProviderError.InvalidKey);

        var provider = _factory(kind, info.NeedsKey ? key : null, settings.ModelFor(kind));
        ProviderError? note = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CheckTimeout);
        try { await provider.TestAsync(timeout.Token).ConfigureAwait(true); }
        // A free limit used up right now still proves the key: connect, and say so.
        catch (ProviderException ex) when (ex.Error == ProviderError.LimitReached) { note = ProviderError.LimitReached; }
        catch (ProviderException ex)
        {
            Log.Info($"Assistant: connecting {info.Name} failed ({ex.Error}).");
            return new(false, ex.Error);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { return new(false, ProviderError.Timeout); }

        if (info.NeedsKey) _keys(kind).Save(key!);
        // A different company gets the questions now: show "what will be sent" again before the first one.
        if (settings.Provider != kind || !settings.SmarterAnswers) settings.FirstSendConfirmed = false;
        settings.Provider = kind;
        settings.SmarterAnswers = true;
        save();
        Log.Info($"Assistant: connected to {info.Name} (model {settings.ModelFor(kind)}{(info.NeedsKey ? ", key stored encrypted" : "")}).");
        AssistantEvents.Raise();
        return new(true, note);
    }

    /// <summary>"Disconnect": deletes the connected provider's key and goes back to offline answers.</summary>
    public void Disconnect()
    {
        var kind = settings.Provider;
        _keys(kind).Remove();
        settings.SmarterAnswers = false;
        settings.FirstSendConfirmed = false;
        save();
        Log.Info($"Assistant: disconnected from {AiProviders.Get(kind).Name}; key removed.");
        AssistantEvents.Raise();
    }
}

using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.App.Assistant;

/// <summary>
/// The three providers without an official .NET SDK (task 14), over plain HTTPS (Ollama: plain HTTP to this PC only).
/// Each is a hard-coded address, picked by <see cref="AiProvider"/>, never read from settings or files. They run in the
/// tray app, only when the user presses Send or "Connect"; the service has no network code. Shapes checked on the
/// providers' official docs on <see cref="AiProviders.CheckedOn"/> (PROGRESS.md "Task 14").
/// </summary>
public abstract class HttpProvider : IAssistantProvider
{
    private readonly HttpMessageHandler? _handler;

    /// <param name="handler">Tests pass a fake handler: no real request ever leaves a test.</param>
    protected HttpProvider(HttpMessageHandler? handler, TimeSpan timeout)
    {
        _handler = handler;
        Timeout = timeout;
    }

    public abstract string Name { get; }
    public TimeSpan Timeout { get; }

    public abstract Task<string> AskAsync(AssistantRequest request, CancellationToken cancellationToken);
    public abstract Task TestAsync(CancellationToken cancellationToken);

    /// <summary>"No internet" for the cloud; "Ollama isn't running" for the local one.</summary>
    protected virtual ProviderError Unreachable => ProviderError.NoInternet;

    /// <summary>Sends once and returns the JSON body; any failure becomes a <see cref="ProviderException"/>.</summary>
    protected async Task<JsonNode?> SendAsync(HttpMethod method, string url, JsonNode? body, Action<HttpRequestHeaders> headers,
        CancellationToken cancellationToken)
    {
        using var http = _handler is null ? new HttpClient() : new HttpClient(_handler, disposeHandler: false);
        http.Timeout = System.Threading.Timeout.InfiniteTimeSpan;   // our own timeout below, so it maps to "took too long"
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        using var req = new HttpRequestMessage(method, url);
        headers(req.Headers);
        if (body is not null) req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            using var res = await http.SendAsync(req, timeout.Token).ConfigureAwait(false);
            var text = await res.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) throw new ProviderException(MapStatus(res.StatusCode, text), $"HTTP {(int)res.StatusCode}");
            try { return JsonNode.Parse(text); }
            catch (JsonException) { throw new ProviderException(ProviderError.Other, "not JSON"); }
        }
        catch (ProviderException) { throw; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException ex) { throw new ProviderException(ProviderError.Timeout, null, ex); }
        catch (HttpRequestException ex) { throw new ProviderException(Unreachable, ex.HttpRequestError.ToString(), ex); }
    }

    /// <summary>HTTP status → the plain reason the chat shows (shared by the three; Gemini adds its key error).</summary>
    internal virtual ProviderError MapStatus(HttpStatusCode status, string body) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ProviderError.InvalidKey,
        HttpStatusCode.TooManyRequests or HttpStatusCode.PaymentRequired => ProviderError.LimitReached,
        HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => ProviderError.Timeout,
        >= HttpStatusCode.InternalServerError => ProviderError.Busy,
        _ => ProviderError.Other,
    };

    /// <summary>The conversation as OpenAI-style messages (system first), shared by Groq and Ollama.</summary>
    protected static JsonArray ChatMessages(AssistantRequest request, bool includeSystem = true)
    {
        var a = new JsonArray();
        if (includeSystem) a.Add(new JsonObject { ["role"] = "system", ["content"] = request.System });
        foreach (var m in request.Messages)
            a.Add(new JsonObject { ["role"] = m.Role == ChatRole.User ? "user" : "assistant", ["content"] = m.Text });
        return a;
    }
}

/// <summary>Groq: OpenAI-compatible chat completions at api.groq.com/openai/v1 with "Authorization: Bearer key".</summary>
public sealed class GroqProvider(string apiKey, string model, HttpMessageHandler? handler = null)
    : HttpProvider(handler, TimeSpan.FromSeconds(60))
{
    public const string BaseUrl = "https://api.groq.com/openai/v1";
    public override string Name => "Groq";

    private void Auth(HttpRequestHeaders h) => h.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

    public override async Task<string> AskAsync(AssistantRequest request, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["model"] = model, ["messages"] = ChatMessages(request) };
        var json = await SendAsync(HttpMethod.Post, BaseUrl + "/chat/completions", body, Auth, cancellationToken).ConfigureAwait(false);
        return json?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
    }

    /// <summary>Lists the models: proves the key without spending any of the free tokens.</summary>
    public override Task TestAsync(CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Get, BaseUrl + "/models", null, Auth, cancellationToken);
}

/// <summary>Google Gemini: generateContent at generativelanguage.googleapis.com/v1beta with the "x-goog-api-key" header.</summary>
public sealed class GeminiProvider(string apiKey, string model, HttpMessageHandler? handler = null)
    : HttpProvider(handler, TimeSpan.FromSeconds(60))
{
    public const string BaseUrl = "https://generativelanguage.googleapis.com/v1beta";
    public override string Name => "Google Gemini";

    private void Auth(HttpRequestHeaders h) => h.Add("x-goog-api-key", apiKey);

    private string Url => $"{BaseUrl}/models/{Uri.EscapeDataString(model)}:generateContent";

    internal static JsonObject Body(AssistantRequest request)
    {
        var contents = new JsonArray();
        foreach (var m in request.Messages)
            contents.Add(new JsonObject
            {
                ["role"] = m.Role == ChatRole.User ? "user" : "model",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = m.Text }),
            });
        return new JsonObject
        {
            ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = request.System }) },
            ["contents"] = contents,
        };
    }

    public override async Task<string> AskAsync(AssistantRequest request, CancellationToken cancellationToken)
    {
        var json = await SendAsync(HttpMethod.Post, Url, Body(request), Auth, cancellationToken).ConfigureAwait(false);
        if (json?["promptFeedback"]?["blockReason"] is not null) throw new ProviderException(ProviderError.Refused);
        var candidate = json?["candidates"]?[0];
        if (candidate?["finishReason"]?.GetValue<string>() is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST")
            throw new ProviderException(ProviderError.Refused);
        var parts = candidate?["content"]?["parts"]?.AsArray() ?? [];
        return string.Concat(parts.Select(p => p?["thought"]?.GetValue<bool>() == true ? "" : p?["text"]?.GetValue<string>() ?? ""));
    }

    /// <summary>One tiny question ("Reply with OK"): proves the key and the model.</summary>
    public override Task TestAsync(CancellationToken cancellationToken) =>
        SendAsync(HttpMethod.Post, Url, Body(new AssistantRequest("Reply with the single word OK.", [new ChatTurn(ChatRole.User, "OK?")], false)),
            Auth, cancellationToken);

    /// <summary>A wrong key comes back as 400 "API_KEY_INVALID" (or 401/403).</summary>
    internal override ProviderError MapStatus(HttpStatusCode status, string body) =>
        status == HttpStatusCode.BadRequest && (body.Contains("API_KEY_INVALID", StringComparison.Ordinal) || body.Contains("API key not valid", StringComparison.OrdinalIgnoreCase))
            ? ProviderError.InvalidKey
            : base.MapStatus(status, body);
}

/// <summary>
/// Ollama on this PC (http://127.0.0.1:11434): nothing leaves the PC. Slow without a graphics card, so a long timeout.
/// </summary>
public sealed class OllamaProvider(string model, HttpMessageHandler? handler = null)
    : HttpProvider(handler, TimeSpan.FromMinutes(3))
{
    /// <summary>Loopback only: never another machine.</summary>
    public const string BaseUrl = "http://127.0.0.1:11434";
    public override string Name => "Ollama";
    protected override ProviderError Unreachable => ProviderError.NotRunning;

    public override async Task<string> AskAsync(AssistantRequest request, CancellationToken cancellationToken)
    {
        var body = new JsonObject { ["model"] = model, ["messages"] = ChatMessages(request), ["stream"] = false };
        var json = await SendAsync(HttpMethod.Post, BaseUrl + "/api/chat", body, _ => { }, cancellationToken).ConfigureAwait(false);
        return json?["message"]?["content"]?.GetValue<string>() ?? "";
    }

    /// <summary>Running, and the chosen model is downloaded.</summary>
    public override async Task TestAsync(CancellationToken cancellationToken)
    {
        var installed = await InstalledAsync(cancellationToken).ConfigureAwait(false);
        if (!HasModel(installed, model)) throw new ProviderException(ProviderError.ModelMissing, model);
    }

    /// <summary>The models downloaded in Ollama. Throws <see cref="ProviderError.NotRunning"/> when it isn't running.</summary>
    public async Task<IReadOnlyList<string>> InstalledAsync(CancellationToken cancellationToken)
    {
        var json = await SendAsync(HttpMethod.Get, BaseUrl + "/api/tags", null, _ => { }, cancellationToken).ConfigureAwait(false);
        return [.. (json?["models"]?.AsArray() ?? []).Select(m => m?["name"]?.GetValue<string>()).OfType<string>()];
    }

    /// <summary>"llama3.2:3b" matches itself; "llama3.2" matches "llama3.2:latest".</summary>
    internal static bool HasModel(IEnumerable<string> installed, string model) =>
        installed.Any(n => string.Equals(n, model, StringComparison.OrdinalIgnoreCase)
            || (!model.Contains(':') && string.Equals(n, model + ":latest", StringComparison.OrdinalIgnoreCase)));

    /// <summary>A missing model comes back as 404.</summary>
    internal override ProviderError MapStatus(HttpStatusCode status, string body) =>
        status == HttpStatusCode.NotFound ? ProviderError.ModelMissing : base.MapStatus(status, body);
}

/// <summary>Builds the provider the user connected. Tests pass a handler (fake HTTP) or replace the whole factory.</summary>
public static class ProviderFactory
{
    public static IAssistantProvider Create(AiProvider kind, string? key, string model, HttpMessageHandler? handler = null) => kind switch
    {
        AiProvider.Groq => new GroqProvider(key ?? "", model, handler),
        AiProvider.Gemini => new GeminiProvider(key ?? "", model, handler),
        AiProvider.Ollama => new OllamaProvider(model, handler),
        _ => new AnthropicProvider(key ?? "", model),
    };
}

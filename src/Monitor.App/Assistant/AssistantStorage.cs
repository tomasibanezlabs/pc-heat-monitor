using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PcHeatMonitor.App.Services;
using PcHeatMonitor.Core;
using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.App.Assistant;

/// <summary>Settings → Assistant (task 12, 14). "Smarter answers" and everything under it is off by default.</summary>
public sealed class AssistantSettings
{
    /// <summary>A smarter assistant is connected and used (set by the setup's "Connect", cleared by "Disconnect"). Off by default.</summary>
    public bool SmarterAnswers { get; set; }

    /// <summary>
    /// Which provider (task 14). Default Claude only so settings from beta.8/9 (Claude was the only one) keep working;
    /// the setup suggests Groq to new users, and nothing is used until <see cref="SmarterAnswers"/> is on.
    /// </summary>
    public AiProvider Provider { get; set; } = AiProvider.Claude;

    /// <summary>The model picked under "Advanced ▸", per provider (key = provider name). Missing = the provider's default.</summary>
    public Dictionary<string, string> Models { get; set; } = [];

    /// <summary>Before task 14: the Claude model. Opus was the default then, so only an explicit Sonnet/Haiku carries over.</summary>
    public string? Model { get; set; }

    public string ModelFor(AiProvider p)
    {
        var info = AiProviders.Get(p);
        if (Models.TryGetValue(p.ToString(), out var m) && (info.Models.Any(x => x.Id == m) || (p == AiProvider.Ollama && m.Length > 0))) return m;
        if (p == AiProvider.Claude && Model is AiProviders.ClaudeSonnet or AiProviders.ClaudeHaiku) return Model;
        return info.DefaultModel;
    }

    public void SetModel(AiProvider p, string model) => Models[p.ToString()] = model;
    /// <summary>Program names in what's sent. Off by default.</summary>
    public bool IncludeProgramNames { get; set; }
    /// <summary>Let the AI search the web (current prices). Costs extra at the provider. Off by default.</summary>
    public bool WebSearch { get; set; }
    /// <summary>The user saw the exact payload once and confirmed it (asked again if they turn Smarter answers off and on).</summary>
    public bool FirstSendConfirmed { get; set; }
}

/// <summary>Where the key and the chat live. Render runs point it at a throw-away folder.</summary>
public static class AssistantPaths
{
    public static string Folder { get; set; } = AppInfo.UserDataFolder;

    /// <summary>
    /// Where keys are read from when it differs from <see cref="Folder"/>: only the explicit real-check render
    /// (--dev-ask-real, task 15), whose chat stays in a throw-away folder while the user's stored key is used in place.
    /// </summary>
    public static string? KeyFolder { get; set; }
}

/// <summary>Settings → Assistant changed (Smarter on/off, key saved/removed): the panel badge and the footer follow.</summary>
public static class AssistantEvents
{
    public static event Action? Changed;
    public static void Raise() => Changed?.Invoke();
}

/// <summary>
/// The user's AI key, encrypted with Windows DPAPI for the current Windows user (only this user on this PC can
/// decrypt it). Stored in its own file, never in settings.json, logs, reports or exports; "Remove key" deletes it.
/// </summary>
public sealed class KeyStore(string? path = null)
{
    public string FilePath { get; } = path ?? Path.Combine(AssistantPaths.Folder, "assistant-key.bin");

    /// <summary>One key file per provider (task 14). Claude keeps beta.8/9's file name, so a stored key still works.</summary>
    public static KeyStore For(AiProvider p) =>
        new(Path.Combine(AssistantPaths.KeyFolder ?? AssistantPaths.Folder, p == AiProvider.Claude ? "assistant-key.bin" : $"assistant-key-{p.ToString().ToLowerInvariant()}.bin"));

    // Not a secret: it only ties the blob to this app, so another program using plain DPAPI can't read it by accident.
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("PcHeatMonitor.Assistant.v1");

    public bool HasKey => File.Exists(FilePath);

    public void Save(string key)
    {
        key = key.Trim();
        if (key.Length == 0) { Remove(); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var blob = ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser);
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, blob);
        File.Move(tmp, FilePath, overwrite: true);
    }

    /// <summary>The key, or null if there's none or it can't be decrypted (another user, or a corrupted file).</summary>
    public string? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Assistant key unreadable ({ex.GetType().Name}); treated as no key.");
            return null;
        }
    }

    public void Remove()
    {
        try { if (File.Exists(FilePath)) File.Delete(FilePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Couldn't remove the assistant key: {ex.Message}"); }
    }

    /// <summary>"sk-ant-…" shown as "sk-ant-…1a2b" so the user can tell which key is stored without revealing it.</summary>
    public static string Mask(string key) => key.Length <= 10 ? "••••" : $"{key[..Math.Min(7, key.Length / 3)]}…{key[^4..]}";
}

/// <summary>One line of the saved chat: who said it, when, and the text as shown.</summary>
public sealed record ChatEntry(DateTimeOffset Time, ChatRole Role, string Text, bool Smart = false);

/// <summary>
/// The chat, kept on this PC only (%LOCALAPPDATA%\PcHeatMonitor\assistant-chat.json), capped by count and size.
/// Never part of "Export a report". "Clear chat" deletes it.
/// </summary>
public sealed class ChatLog(string? path = null)
{
    public const int MaxEntries = 60;
    public const int MaxBytes = 128 * 1024;
    public string FilePath { get; } = path ?? Path.Combine(AssistantPaths.Folder, "assistant-chat.json");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public List<ChatEntry> Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<ChatEntry>>(File.ReadAllText(FilePath), Json) ?? [] : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Chat history unreadable, starting empty: {ex.Message}");
            return [];
        }
    }

    public void Save(IEnumerable<ChatEntry> entries)
    {
        var list = entries.TakeLast(MaxEntries).ToList();
        var text = JsonSerializer.Serialize(list, Json);
        while (Encoding.UTF8.GetByteCount(text) > MaxBytes && list.Count > 1)
        {
            list.RemoveAt(0);
            text = JsonSerializer.Serialize(list, Json);
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, text);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Couldn't save the chat: {ex.Message}"); }
    }

    public void Clear()
    {
        try { if (File.Exists(FilePath)) File.Delete(FilePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn($"Couldn't clear the chat: {ex.Message}"); }
    }
}

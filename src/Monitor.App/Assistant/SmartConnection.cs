using PcHeatMonitor.Core.Assistant;

namespace PcHeatMonitor.App.Assistant;

/// <summary>Is a smarter assistant connected (task 14)? One answer for the chat, the footer and Settings.</summary>
public static class SmartConnection
{
    /// <summary>On, and the provider has what it needs: a stored key, or nothing for Ollama (checked on each Send).</summary>
    public static bool IsOn(AssistantSettings a, Func<AiProvider, KeyStore>? keys = null)
    {
        if (!a.SmarterAnswers) return false;
        var info = AiProviders.Get(a.Provider);
        return !info.NeedsKey || (keys ?? KeyStore.For)(a.Provider).HasKey;
    }
}

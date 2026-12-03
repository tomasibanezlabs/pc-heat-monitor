using System.ComponentModel;
using System.Text.Json;
using System.Windows.Data;
using System.Windows.Markup;

namespace PcHeatMonitor.App.Localization;

/// <summary>
/// Every UI string lives in Strings.en.json / Strings.es.json (embedded). English is the default;
/// switching language updates every bound string live. A missing key shows as "⟦key⟧" so it's
/// obvious in screenshots, and tools/check-strings.ps1 fails the build check.
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public static readonly string[] Languages = ["en", "es"];
    public static Loc Instance { get; } = new();

    private readonly Dictionary<string, Dictionary<string, string>> _all = new();
    private Dictionary<string, string> _current;

    private Loc()
    {
        foreach (var lang in Languages) _all[lang] = LoadEmbedded(lang);
        _current = _all["en"];
    }

    public string Language { get; private set; } = "en";

    /// <summary>Culture for numbers and times in the current language (decimal comma in Spanish).</summary>
    public System.Globalization.CultureInfo Culture =>
        System.Globalization.CultureInfo.GetCultureInfo(Language == "es" ? "es-AR" : "en-US");

    public string this[string key] => _current.TryGetValue(key, out var v) ? v : $"⟦{key}⟧";

    /// <summary>For code: <c>Loc.T("Key")</c>, with optional string.Format arguments.</summary>
    public static string T(string key, params object[] args) =>
        args.Length == 0 ? Instance[key] : string.Format(Instance.Culture, Instance[key], args);

    /// <summary>Re-renders every bound string (used when a display setting such as °C/°F changes).</summary>
    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));

    public void SetLanguage(string lang)
    {
        if (!_all.TryGetValue(lang, out var dict) || lang == Language) return;
        _current = dict;
        Language = lang;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private static Dictionary<string, string> LoadEmbedded(string lang)
    {
        using var stream = typeof(Loc).Assembly.GetManifestResourceStream($"Strings.{lang}.json")
                           ?? throw new InvalidOperationException($"Missing embedded Strings.{lang}.json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? new();
    }
}

/// <summary>XAML: <c>Text="{l:Tr Dashboard.Title}"</c>. Binds to the dictionary so language changes apply live.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}

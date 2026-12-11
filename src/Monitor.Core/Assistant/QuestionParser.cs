using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Assistant;

/// <summary>
/// Understands a typed question in English or Spanish by keywords (task 12, offline assistant). No AI: accents and
/// punctuation are dropped, then the most specific pattern wins (a temperature, a time, a term, upgrades, internet,
/// programs, heat, one part, the whole PC). Anything else is <see cref="Intent.Unknown"/>, and the app says so.
/// </summary>
public static partial class QuestionParser
{
    public static ParsedQuestion Parse(string text, DateTimeOffset now)
    {
        var raw = (text ?? "").Trim();
        var t = Normalize(raw);
        if (t.Length == 0) return new(Intent.Unknown);
        var part = FindPart(t);

        // "Is 88 °C bad?" / "¿88 grados es mucho?"
        if (FindTemperature(raw, t) is { } temp)
            return new(Intent.IsTempBad, part, Temperature: temp);

        // "What happened yesterday at 21:00?" / "¿Qué pasó ayer a las 21?"
        var at = FindTime(t, now);
        if (at is not null || Has(t, "what happened", "que paso", "que sucedio", "what went on", "earlier today", "last night", "anoche"))
            if (at is not null || !Has(t, "upgrade", "mejorar"))
                return new(Intent.WhatHappened, part, At: at);

        // "What does throttling mean?"
        if (FindTerm(t) is { } term && (Has(t, "mean", "meaning", "significa", "what is", "what s", "whats", "que es", "explain", "explica", "que quiere decir", "define")
                                       || t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length <= 3))
            return new(Intent.Explain, part, Term: term);

        if (Has(t, "upgrade", "conviene mejorar", "mejorar algo", "que le cambio", "que pieza", "mejorar mi pc", "mejorar la pc", "mejorar el", "mejorar la", "vale la pena", "should i buy", "comprar", "buy a", "buy more",
                "more ram", "mas ram", "new gpu", "new graphics", "nueva placa", "placa de video nueva", "tarjeta grafica nueva", "worth it", "cambiar la", "cambiar el"))
            return new(Intent.Upgrade, part);

        var wifi = Has(t, "wifi", "wi fi", "wireless", "inalambric", "senal", "signal");
        var slow = Has(t, "slow", "lento", "lenta", "laggy", "lag", "bad", "mal", "weak", "debil", "drops", "se corta", "cuts out");
        if (wifi && slow) return new(Intent.WifiSlow);
        if (wifi || Has(t, "internet", "connection", "conexion", "network", " red ", " wlan", "ping", "router", "modem", "online", "offline", "desconect", "disconnect"))
            return new(Intent.InternetOk);

        if (Has(t, "what s using", "whats using", "what is using", "who is using", "que esta usando", "que usa", "que consume", "what uses", "which app", "which program",
                "que programa", "que app", "programs", "programas", "apps ", "consuming", "eating", "hogging", "slow", "lento", "lenta", "laggy"))
            return new(Intent.WhatsUsing, part);

        if (Has(t, "hot", "heat", "caliente", "calienta", "calor", "temperatura", "temperature", "temps", "overheat", "sobrecalent", "fan", "ventilador",
                "cooler", "noise", "noisy", "ruido", "loud"))
            return part is not null && Has(t, " ok", "okay", "fine", "bien", "normal", "healthy", "sano") && !Has(t, "why", "por que")
                ? new(Intent.PartOk, part)
                : new(Intent.WhyHot, part);

        if (part is not null)
            return new(Intent.PartOk, part);

        if (Has(t, "help", "ayuda", "what can you", "que podes", "que puedes", "que sabes"))
            return new(Intent.Help);

        if (Has(t, "how is my pc", "how s my pc", "hows my pc", "how is my computer", "is my pc ok", "is everything ok", "everything ok", "everything fine",
                "all good", "status", "estado", "como esta mi", "como anda", "todo bien", "esta todo", "health", "salud", "esta bien mi pc", "my pc ok", "pc ok"))
            return new(Intent.Overall);

        return new(Intent.Unknown);
    }

    /// <summary>Lower case, no accents, punctuation → spaces, single spaces, padded so " ok" matches at the end.</summary>
    public static string Normalize(string text)
    {
        var d = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length + 2).Append(' ');
        foreach (var ch in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(char.IsLetterOrDigit(ch) || ch is ':' or '°' or 'º' or '.' or ',' ? ch : ' ');
        }
        var s = Spaces().Replace(sb.Append(' ').ToString(), " ");
        // Sentence dots and commas (not decimals) become spaces.
        s = Regex.Replace(s, @"(?<!\d)[.,]|[.,](?!\d)", " ");
        var x = Spaces().Replace(s, " ").Trim();
        return x.Length > 0 ? $" {x} " : "";
    }

    private static bool Has(string t, params string[] words) => words.Any(w => t.Contains(w, StringComparison.Ordinal));

    public static ComponentKind? FindPart(string t)
    {
        // Video memory is the graphics card, not RAM.
        if (Has(t, "gpu", "graphics", "grafica", "placa de video", "tarjeta de video", "video card", "videocard", "vram", "memoria de video", "video memory", "nvidia", "radeon", "geforce"))
            return ComponentKind.Gpu;
        if (Has(t, " cpu", "processor", "procesador", " micro ", "ryzen", "intel core", " core i"))
            return ComponentKind.Cpu;
        if (Has(t, " ssd", "nvme", " disk", " disco", " drive", "storage", "almacenamiento", " hdd", "hard drive"))
            return ComponentKind.Storage;
        if (Has(t, " ram", "memory", "memoria"))
            return ComponentKind.Memory;
        if (Has(t, "motherboard", "mainboard", "placa madre", "placa base", "mother ", " board"))
            return ComponentKind.Motherboard;
        return null;
    }

    /// <summary>A temperature in the question, in °C ("88 °C", "88 grados", "190 F"). Two- or three-digit numbers only.</summary>
    public static double? FindTemperature(string raw, string t)
    {
        var m = TempPattern().Match(t);
        if (!m.Success)
        {
            // "Is 88 bad?" / "¿88 es mucho?": a bare number with a judging word, and no time.
            // Not a temperature when it comes with another unit ("85 %", "60 fps", "300 Mbps").
            if (raw.Contains('%') || Has(t, "fps", "mbps", "ms ", " gb", " mb ", "rpm", "mhz", "ghz", " w ", "watts", "percent", "por ciento", " ram", "memoria"))
                return null;
            var bare = BareNumber().Match(t);
            if (!bare.Success || !Has(t, "bad", "ok", "okay", "fine", "normal", "high", "too hot", "safe", "mucho", "malo", "alto", "bien", "peligro", "seguro", "dangerous", "much"))
                return null;
            m = bare;
        }
        if (!double.TryParse(m.Groups["n"].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        var fahrenheit = m.Groups["u"].Value is "f" or "°f" or "ºf" or "fahrenheit" || raw.Contains("°F", StringComparison.OrdinalIgnoreCase);
        var c = fahrenheit ? (v - 32) * 5 / 9 : v;
        return c is >= 20 and <= 130 ? Math.Round(c, 1) : null;
    }

    /// <summary>
    /// A clock time in the question ("21:00", "9pm", "a las 21", "9:15 PM"), placed on "yesterday"/"ayer"/"anoche",
    /// "today"/"hoy", or else the most recent time it was that o'clock.
    /// </summary>
    public static DateTimeOffset? FindTime(string t, DateTimeOffset now)
    {
        var m = TimePattern().Match(t);
        if (!m.Success) return null;
        var hour = int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture);
        var minute = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
        var ampm = m.Groups["ap"].Value;
        // A bare number needs "at"/"a las" or am/pm to be a time ("21:00" is always one).
        if (!m.Groups["m"].Success && ampm.Length == 0 && !m.Groups["at"].Success) return null;
        if (ampm.StartsWith('p') && hour < 12) hour += 12;
        if (ampm.StartsWith('a') && hour == 12) hour = 0;
        if (hour > 23 || minute > 59) return null;
        // Spanish "de la noche"/"de la tarde" after a 12-hour number.
        if (hour < 12 && Has(t, "de la noche", "de la tarde", "at night", "in the evening", "in the afternoon", "anoche")) hour += 12;

        // The caller's clock (the app passes local time): no conversion to this machine's zone, so results don't
        // depend on where it runs.
        var local = now;
        var day = local.Date;
        if (Has(t, "yesterday", "ayer", "anoche", "last night")) day = day.AddDays(-1);
        else if (Has(t, "today", " hoy", "this morning", "esta manana", "esta tarde", "this afternoon", "tonight", "esta noche")) { }
        var at = new DateTimeOffset(day.AddHours(hour).AddMinutes(minute), local.Offset);
        // With no day word, a time still to come today means yesterday's.
        if (at > now && !Has(t, "today", " hoy")) at = at.AddDays(-1);
        return at;
    }

    public static Term? FindTerm(string t)
    {
        if (Has(t, "throttl", "estrangul", "se frena", "se ralentiza", "thermal limit")) return Term.Throttling;
        if (Has(t, "hot spot", "hotspot", "junction", "punto caliente")) return Term.Hotspot;
        if (Has(t, "jitter")) return Term.Jitter;
        if (Has(t, "packet loss", "perdida de paquetes", "paquetes perdidos", " loss ", "checks lost", "chequeos perdidos")) return Term.PacketLoss;
        if (Has(t, "latency", "latencia", " ping ")) return Term.Latency;
        if (Has(t, "vram", "video memory", "memoria de video")) return Term.Vram;
        if (Has(t, "effective clock", "frecuencia efectiva", "(effective)", "effective ")) return Term.EffectiveClock;
        if (Has(t, "page file", "pagefile", "paging file", "archivo de paginacion", "memoria virtual", "virtual memory")) return Term.PageFile;
        if (Has(t, "bottleneck", "cuello de botella")) return Term.Bottleneck;
        if (Has(t, "headroom", "margen")) return Term.Headroom;
        if (Has(t, "tjmax", "tj max", "limite", " limit ", "critical temp", "temperatura critica")) return Term.Limit;
        return null;
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    [GeneratedRegex(@"(?<!\d)(?<n>\d{2,3}(?:[.,]\d)?)\s*(?<u>°c|ºc|°f|ºf|°|º|grados|degrees|celsius|fahrenheit|c|f)(?![a-z])")]
    private static partial Regex TempPattern();

    [GeneratedRegex(@"(?<![\d:])(?<n>\d{2,3}(?:[.,]\d)?)(?![\d:])")]
    private static partial Regex BareNumber();

    [GeneratedRegex(@"(?:(?<at>\bat|\ba las|\ba la|\bal rededor de las|\bcerca de las|\baround|\bto las)\s+)?(?<!\d)(?<h>\d{1,2})(?::(?<m>\d{2}))?\s*(?<ap>a\s?m|p\s?m|hs|h)?\b")]
    private static partial Regex TimePattern();
}

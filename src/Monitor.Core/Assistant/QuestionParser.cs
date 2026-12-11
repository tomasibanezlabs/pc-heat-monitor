using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PcHeatMonitor.Core.Model;

namespace PcHeatMonitor.Core.Assistant;

/// <summary>
/// Understands a typed question in English or Spanish by keywords (task 12, offline assistant). No AI: accents and
/// punctuation are dropped, then the most specific pattern wins (a temperature, a time, a term, upgrades, internet,
/// programs, heat, one part, the whole PC).
/// <para>
/// Task 13: every match has a confidence. A part named in passing ("…when I unplug a USB drive") used to fall through
/// to "is my drive OK?" and got "Yes, your drive is fine". Now a bare part mention is weak, questions about something
/// the app doesn't measure (printers, passwords, sound…) lose confidence, and remarks about the assistant itself
/// ("you didn't read my question") never match a topic. Below <see cref="Threshold"/> the answer is an honest
/// "I'm not sure I understood", never a guess.
/// </para>
/// </summary>
public static partial class QuestionParser
{
    /// <summary>Below this the question is <see cref="Intent.Unknown"/>.</summary>
    public const double Threshold = 0.6;

    public static ParsedQuestion Parse(string text, DateTimeOffset now)
    {
        var raw = (text ?? "").Trim();
        var t = Normalize(raw);
        if (t.Length == 0) return new(Intent.Unknown, Confidence: 0);

        var q = Classify(raw, t, now) with { YesNo = IsYesNo(raw, t), Usb = Has(t, " usb", "pendrive", "pen drive") };
        var confidence = q.Confidence;
        // About the assistant itself ("you didn't read my question", "wrong answer"): never a topic.
        if (AboutTheAssistant(t)) confidence = Math.Min(confidence, 0.1);
        // Something the app doesn't measure (a printer, a password, sound…): don't answer about parts instead.
        else if (q.Intent is not (Intent.Crashes or Intent.General) && OffTopic(t)) confidence -= 0.5;

        if (confidence >= Threshold) return q with { Confidence = confidence };
        return new(Intent.Unknown, Confidence: Math.Max(0, confidence), Guess: q.Intent == Intent.Unknown ? null : q.Intent,
            YesNo: q.YesNo, Usb: q.Usb);
    }

    /// <summary>
    /// Task 15: a question in a conversation. Short follow-ups take the previous topic: "why?" / "explain more" ask for
    /// the reasons or the details of the last answer; "and the CPU?" / "¿y la placa de video?" ask the same about
    /// another part. A remark about the last answer ("why did you answer the same?") is <see cref="Intent.Meta"/>.
    /// A clear new question is answered as itself.
    /// </summary>
    public static ParsedQuestion Parse(string text, DateTimeOffset now, ParsedQuestion? previous)
    {
        var q = Parse(text, now);
        if (previous is null || previous.Intent is Intent.Unknown or Intent.Help or Intent.Meta) return q;
        var t = Normalize((text ?? "").Trim()).Trim();
        if (AboutTheAssistant(t) || Has(t, "same as before", "same answer", "same thing", "lo mismo", "misma respuesta", "igual que antes", "repeat", "repetis", "repetiste", "otra vez lo mismo"))
            return new(Intent.Meta, previous.Part, Confidence: 0.9);

        // Only when the message isn't a clear question of its own ("why is my GPU hot?" is answered as itself).
        var words = q.Intent == Intent.Unknown ? Words(t) : int.MaxValue;
        if (words <= 5 && Has($" {t} ", " why ", " por que ", " porque ", " how come ", " como asi ", " reason", " razon", " causa"))
            return Why(previous) with { FollowUp = true, Confidence = 0.8 };
        if (words <= 5 && (Has($" {t} ", " more ", " mas ", " explain", " explica", " details", " detalle", " tell me ", " contame", " decime", " go on ", " segui ", " and then")
                           || t is "ok" or "and" or "y" or "so" or "entonces"))
            return previous with { FollowUp = true, Confidence = 0.8, YesNo = false };

        // "and the CPU?", "what about the drive?", "¿y la GPU?"
        var part = FindPart(t);
        if (part is not null && Words(t) <= 6 && (t.StartsWith("and ", StringComparison.Ordinal) || t.StartsWith("y ", StringComparison.Ordinal)
                                              || Has(t, "what about", "how about", "que tal", "que onda", "y el ", "y la ")))
            return previous.Intent switch
            {
                Intent.WhyHot or Intent.PartOk or Intent.WhatHappened or Intent.IsTempBad => previous with { Part = part, Confidence = 0.8, FollowUp = false },
                _ => new(Intent.PartOk, part, Confidence: 0.8),
            };
        return q;
    }

    /// <summary>The "why?" behind an answer: why a part is (or isn't) hot, why the internet is how it is.</summary>
    private static ParsedQuestion Why(ParsedQuestion previous) => previous.Intent switch
    {
        Intent.Overall => new(Intent.WhyHot),
        Intent.PartOk => new(Intent.WhyHot, previous.Part),
        Intent.InternetOk => new(Intent.WifiSlow),
        _ => previous with { YesNo = false },
    };

    private static ParsedQuestion Classify(string raw, string t, DateTimeOffset now)
    {
        var q = ClassifyTopic(raw, t, now);
        // General advice for what the app can't measure, added to the measured answer (task 13).
        return FindAdvice(t, q.Intent) is { } advice ? q with { Advice = advice } : q;
    }

    private static ParsedQuestion ClassifyTopic(string raw, string t, DateTimeOffset now)
    {
        var part = FindPart(t);

        // "Why does my PC crash with a blue screen?" / "¿Por qué se reinicia sola?" (task 13: Windows' System log).
        if (Has(t, "blue screen", "bluescreen", "pantalla azul", "pantallazo", "bsod", "crash", "stop code", "codigo de detencion", "minidump", "whea",
                "se reinici", "reinicia sol", "reinicio sol", "random restart", "reboots", "rebooted", "restarts", "restarted", "shuts down by itself",
                "shut down by itself", "turns off by itself", "turned off by itself", "shuts off", "shut off by itself", "turns off on its own", "shuts down on its own",
                "se apaga sol", "se apago sol", "se colg", " cuelga", " colgo", " colgada", " tilda", " tildo", " tildada", " congela", "freez", " hangs", " hung "))
            return new(Intent.Crashes, part, Confidence: 0.9);

        // "Is it safe to leave my PC on overnight?", "how do I clean the dust?", "should I overclock?"
        if (FindGeneral(t) is { } topic)
            return new(Intent.General, part, Confidence: 0.8, Advice: topic);

        // "Is 88 °C bad?" / "¿88 grados es mucho?"
        if (FindTemperature(raw, t) is { } temp)
            return new(Intent.IsTempBad, part, Temperature: temp, Confidence: 1);

        // "What happened yesterday at 21:00?" / "¿Qué pasó ayer a las 21?"
        var at = FindTime(t, now);
        if (at is not null || Has(t, "what happened", "que paso", "que sucedio", "what went on", "earlier today", "last night", "anoche"))
            if (at is not null || !Has(t, "upgrade", "mejorar"))
                return new(Intent.WhatHappened, part, At: at, Confidence: 0.9);

        // "What does throttling mean?"
        if (FindTerm(t) is { } term && (Has(t, "mean", "meaning", "significa", "what is", "what s", "whats", "que es", "explain", "explica", "que quiere decir", "define")
                                       || Words(t) <= 3))
            return new(Intent.Explain, part, Term: term, Confidence: 0.9);

        if (Has(t, "upgrade", "conviene mejorar", "mejorar algo", "que le cambio", "que pieza", "mejorar mi pc", "mejorar la pc", "mejorar el", "mejorar la", "vale la pena", "should i buy", "comprar", "buy a", "buy more",
                "more ram", "mas ram", "new gpu", "new graphics", "nueva placa", "placa de video nueva", "tarjeta grafica nueva", "worth it", "cambiar la", "cambiar el",
                "actualizar mi pc", "actualizar la pc", "actualizar la placa", "actualizar el procesador"))
            return new(Intent.Upgrade, part, Confidence: 0.9);

        var wifi = Has(t, "wifi", "wi fi", "wireless", "inalambric", "senal", "signal");
        var slow = Has(t, "slow", "lento", "lenta", "laggy", "lag", "bad", "mal", "weak", "debil", "drops", "dropping", " corta", " se cae", "cuts out",
            "desconect", "disconnect");
        if (wifi && slow) return new(Intent.WifiSlow, Confidence: 0.9);
        if (wifi || Has(t, "internet", "connection", "conexion", " red ", " wlan", "ping", "router", "modem"))
            return new(Intent.InternetOk, Confidence: 0.8);
        if (Has(t, "online", "offline", "desconect", "disconnect", "network"))
            return new(Intent.InternetOk, Confidence: 0.6);

        if (Has(t, "what s using", "whats using", "what is using", "who is using", "que esta usando", "que usa", "que consume", "what uses", "which app", "which program",
                "que programa", "que app", "consuming", "eating", "hogging"))
            return new(Intent.WhatsUsing, part, Confidence: 0.9);
        if (Has(t, "programs", "programas", "apps ", "slow", "lento", "lenta", "laggy"))
            return new(Intent.WhatsUsing, part, Confidence: 0.7);

        if (Has(t, "hot", "heat", "caliente", "calienta", "calor", "temperatura", "temperature", "temps", "overheat", "sobrecalent", "fan", "ventilador",
                "cooler", "noise", "noisy", "ruido", "loud"))
            return part is not null && StatusCue(t) && !Has(t, "why", "por que")
                ? new(Intent.PartOk, part, Confidence: 0.8)
                : new(Intent.WhyHot, part, Confidence: 0.8);

        // A part on its own: "is my GPU OK?", "¿cómo anda el disco?", "my ssd?" are clear; a part named in passing in
        // a longer sentence about something else is not.
        if (part is not null)
            return new(Intent.PartOk, part, Confidence: StatusCue(t) || Words(t) <= 3 ? 0.8 : 0.4);

        if (Has(t, "help", "ayuda", "what can you", "que podes", "que puedes", "que sabes"))
            return new(Intent.Help, Confidence: 0.9);

        if (Has(t, "how is my pc", "how s my pc", "hows my pc", "how is my computer", "is my pc ok", "is everything ok", "everything ok", "everything fine",
                "all good", "status", "estado", "como esta mi", "como anda", "todo bien", "esta todo", "health", "salud", "esta bien mi pc", "my pc ok", "pc ok"))
            return new(Intent.Overall, Confidence: 0.8);

        return new(Intent.Unknown, Confidence: 0);
    }

    /// <summary>A topic answered only with general advice (nothing to measure).</summary>
    private static AdviceTopic? FindGeneral(string t)
    {
        if (Has(t, "overclock", "undervolt", " xmp", " expo ", " oc "))
            return AdviceTopic.Overclock;
        if (Has(t, "clean", "limpi", "dust", "polvo", "thermal paste", "pasta termica", "compressed air", "aire comprimido", "open the case", "open my pc",
                "abrir el gabinete", "abrir la pc", "repaste"))
            return AdviceTopic.CleanInside;
        if (Has(t, "leave it on", "leave my pc on", "leave the pc on", "leave my computer on", "leave the computer on", "left on", "all night", "overnight",
                " 24 7", "dejar prendid", "dejarla prendid", "dejarlo prendid", "dejar encendid", "toda la noche", "sleep or shut down", "shut down or sleep",
                "apagar o suspender", "suspender o apagar", "turn it off at night", "apagarla de noche", "apagar la pc de noche", "turn off my pc every"))
            return AdviceTopic.LeaveOn;
        return null;
    }

    /// <summary>General advice to add under a measured answer: slow PC, fan noise, Wi-Fi drops.</summary>
    private static AdviceTopic? FindAdvice(string t, Intent intent) => intent switch
    {
        Intent.WhatsUsing when Has(t, "slow", "lento", "lenta", "laggy", " lag", "tarda", "se traba", "takes forever") => AdviceTopic.SlowPc,
        Intent.WhyHot or Intent.PartOk when Has(t, "fan", "ventilador", "cooler") && Has(t, "noise", "noisy", "loud", "ruido", "suena", "zumb", "fuerte", "sound", "sonido")
            => AdviceTopic.FanNoise,
        Intent.WifiSlow or Intent.InternetOk when Has(t, "drop", "disconnect", "desconect", " corta", " se cae", "cuts out")
            => AdviceTopic.WifiDrops,
        _ => null,
    };

    private static int Words(string t) => t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;

    /// <summary>Asking how something is ("OK?", "healthy", "¿anda bien?").</summary>
    private static bool StatusCue(string t) => Has(t, " ok", "okay", "fine", "bien", "normal", "healthy", "sano", "how is", "how s ", "hows ", "como esta",
        "como anda", "como va", "estado", "status", "check", "revisa", "working", "funciona", "health", "salud", "good", "alright", "all right");

    /// <summary>Remarks and complaints about the assistant itself, in either language.</summary>
    private static bool AboutTheAssistant(string t) => Has(t,
        " you didn t", " you did not", " did you ", " you don t ", " you do not", " can t you", " cant you", " you re wrong", " youre wrong", " are you sure",
        " your answer", " that s wrong", " thats wrong", " wrong answer", " not what i asked", " i didn t ask", " i did not ask", " i asked ", " you never",
        " stupid", " useless", " dumb ", " who are you", " what are you", " read my question", " listen to me", " understand me", " understand my",
        " no me entend", " no entend", " no leiste", " no lees", " no me lees", " no es lo que pregunte", " no pregunte", " te pregunte", " respuesta equivocada",
        " estupid", " inutil", " sos un ", " eres un ", " quien sos", " quien eres", " que sos", " que eres", " mi pregunta", " no me escuch", " leiste");

    /// <summary>Things the app doesn't measure. Crash and freeze words are their own topic (see <see cref="Intent.Crashes"/>).</summary>
    private static bool OffTopic(string t)
    {
        if (Has(t, " printer", " impresora", "bluetooth", " mouse", " raton", "keyboard", "teclado", "headphone", "headset", "auricular", "speaker", "parlante",
                "microphone", " mic ", "microfono", "webcam", "camera", "camara", "password", "contrasena", "virus", "malware", "hacked", "hacke", " email", " e mail",
                " correo", "whatsapp", "excel", " battery", "bateria", "charger", "cargador", "touchpad", "trackpad", " bios", "windows update", "update windows",
                "actualizar windows", "actualizacion de windows", " driver", "controlador", " usb", "pendrive", "pen drive", "flicker", "parpade", "black screen",
                "pantalla negra", "wallpaper", "fondo de pantalla", "photo", " foto", "blue screen", "pantalla azul", "pantallazo", "bsod", "crash", "freez",
                "se cuelga", "se tilda", "se congela", "reboot", "restart", "reinici", "se apaga sol", "shuts down", "shut down by", "turns off by"))
            return true;
        // "Sound" is off-topic unless it's the fans.
        return Has(t, " sound", " audio", "sonido") && !Has(t, "fan", "ventilador", "cooler");
    }

    /// <summary>
    /// Asked as a yes/no question ("Is my CPU OK?", "¿Está bien el disco?"), so an answer may start with "Yes,". Not for
    /// "how / what / why…" questions.
    /// </summary>
    public static bool IsYesNo(string raw, string t)
    {
        var first = t.Trim().Split(' ', 2)[0];
        string[] aux = ["is", "are", "am", "was", "were", "do", "does", "did", "can", "could", "should", "would", "will", "has", "have", "had", "may", "might",
                        "must", "isn", "aren", "doesn", "don", "didn", "won", "shouldn", "esta", "es", "anda", "funciona", "tengo", "hay", "puedo", "conviene",
                        "deberia", "debo", "va", "son", "estan", "necesito", "tiene", "sera", "andan"];
        string[] wh = ["how", "what", "why", "when", "where", "which", "who", "whats", "hows", "como", "que", "por", "porque", "cual", "cuales", "cuando",
                       "donde", "cuanto", "cuanta", "cuantos", "quien"];
        if (aux.Contains(first)) return true;
        if (wh.Contains(first)) return false;
        return raw.Contains('?') && Has(t, " ok", "okay", "fine", "bien", "normal", "safe", "seguro", "healthy", "sano");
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

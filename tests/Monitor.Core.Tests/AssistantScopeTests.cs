using PcHeatMonitor.App.Assistant;
using PcHeatMonitor.Core.Assistant;
using PcHeatMonitor.Core.Model;
using PcHeatMonitor.Core.Status;
using Xunit;

namespace PcHeatMonitor.Tests;

/// <summary>
/// Task 13: questions the app can't answer must get an honest "not sure", never a parts answer. A tester asked
/// "why does my PC crash with a blue screen when I unplug USB?" and "why did you not read my question?" and both got
/// "Yes, your drive is fine". Also: "Yes," only for yes/no questions, and desktop-aware upgrade text.
/// </summary>
public partial class AssistantTests
{
    private static readonly Intent[] PartAnswers = [Intent.PartOk, Intent.WhyHot, Intent.IsTempBad, Intent.Overall];

    [Theory]
    // The two from the report, and close variants.
    [InlineData("why did you not read my question?")]
    [InlineData("why did you not read my question? I asked about the drive")]
    [InlineData("you didn't answer what I asked about my disk")]
    [InlineData("that's the wrong answer, my GPU question was different")]
    [InlineData("are you sure? my ssd")]
    [InlineData("useless")]
    [InlineData("who are you")]
    // Things the app doesn't measure, a part named in passing.
    [InlineData("my mouse stops working when I plug in a USB drive")]
    [InlineData("how do I connect a printer to my PC")]
    [InlineData("my keyboard types the wrong letters on this computer, is the motherboard broken")]
    [InlineData("no sound from my speakers after the graphics driver update")]
    [InlineData("how do I change my Windows password")]
    [InlineData("do I have a virus on my hard drive")]
    [InlineData("my laptop battery drains fast, is the memory the problem")]
    [InlineData("the screen flickers in games on my gpu")]
    [InlineData("can I copy photos from my phone to the ssd")]
    [InlineData("what's the weather tomorrow")]
    [InlineData("tell me a joke")]
    [InlineData("asdfgh qwerty")]
    [InlineData("whats teh best game to play on a ryzn")]
    // Spanish.
    [InlineData("¿por qué no leíste mi pregunta?")]
    [InlineData("no me entendiste, te pregunté por el disco")]
    [InlineData("respuesta equivocada")]
    [InlineData("sos un inútil")]
    [InlineData("¿cómo conecto la impresora a la PC?")]
    [InlineData("el mouse se traba cuando enchufo el pendrive al disco")]
    [InlineData("no tengo sonido en los parlantes")]
    [InlineData("¿cómo cambio la contraseña de Windows?")]
    [InlineData("¿tengo un virus en el disco?")]
    [InlineData("la batería de la notebook dura poco, ¿es la memoria?")]
    [InlineData("¿qué clima va a hacer mañana?")]
    [InlineData("contame un chiste")]
    [InlineData("la pantalla parpadea con la placa de video")]
    [InlineData("quiero pasar fotos del celu al disco")]
    public void Out_of_scope_questions_never_get_a_parts_answer(string question)
    {
        var q = QuestionParser.Parse(question, Now);
        Assert.DoesNotContain(q.Intent, PartAnswers);
        var r = OfflineAssistant.Answer(q, AllFine());
        Assert.False(r.Headline.Key.StartsWith("Ask.Part.", StringComparison.Ordinal), $"{question} → {r.Headline.Key}");
        Assert.NotEqual("Ask.Part.Fine", r.Headline.Key);
    }

    [Theory]
    [InlineData("why did you not read my question?")]
    [InlineData("tell me a joke")]
    [InlineData("¿cómo conecto la impresora a la PC?")]
    public void Not_sure_is_said_plainly(string question)
    {
        var q = QuestionParser.Parse(question, Now);
        Assert.Equal(Intent.Unknown, q.Intent);
        Assert.True(q.Confidence < QuestionParser.Threshold);
        var r = OfflineAssistant.Answer(q, AllFine());
        Assert.False(r.Understood);
        Assert.Equal("Ask.Unknown", r.Headline.Key);
    }

    [Fact]
    public void The_reported_drive_answer_came_from_a_part_named_in_passing()
    {
        // Before: any sentence with "drive" fell through to "is my drive OK?". Now a bare mention is a weak guess.
        var q = QuestionParser.Parse("why are my files gone from the drive after I moved them", Now);
        Assert.Equal(Intent.Unknown, q.Intent);
        Assert.Equal(Intent.PartOk, q.Guess);
    }

    [Theory]
    // Still understood: clear, short, or with a status word.
    [InlineData("is my ssd ok?", Intent.PartOk)]
    [InlineData("my gpu?", Intent.PartOk)]
    [InlineData("how's my drive doing", Intent.PartOk)]
    [InlineData("¿cómo anda el disco?", Intent.PartOk)]
    [InlineData("check my processor", Intent.PartOk)]
    [InlineData("why is my gpu so hot", Intent.WhyHot)]
    [InlineData("my pc is slow", Intent.WhatsUsing)]
    [InlineData("la compu está lenta", Intent.WhatsUsing)]
    [InlineData("my fan is loud", Intent.WhyHot)]
    [InlineData("can you tell me if my cpu is ok", Intent.PartOk)]
    [InlineData("hows my pc", Intent.Overall)]
    [InlineData("¿conviene actualizar la placa de video?", Intent.Upgrade)]
    public void Clear_questions_are_still_understood(string question, Intent expected)
    {
        var q = QuestionParser.Parse(question, Now);
        Assert.Equal(expected, q.Intent);
        Assert.True(q.Confidence >= QuestionParser.Threshold);
    }

    [Theory]
    [InlineData("Is my CPU OK?", true)]
    [InlineData("is my cpu fine", true)]
    [InlineData("Does my GPU run hot?", true)]
    [InlineData("¿Está bien mi procesador?", true)]
    [InlineData("¿Mi disco está bien?", true)]
    [InlineData("How is my CPU?", false)]
    [InlineData("check my processor", false)]
    [InlineData("¿Cómo anda el disco?", false)]
    [InlineData("¿Qué tal el procesador?", false)]
    public void Yes_no_questions_are_recognised(string question, bool yesNo) =>
        Assert.Equal(yesNo, QuestionParser.Parse(question, Now).YesNo);

    [Fact]
    public void Yes_only_answers_a_yes_no_question()
    {
        var f = AllFine();
        Assert.Equal("Ask.Part.Fine", OfflineAssistant.Answer(QuestionParser.Parse("Is my CPU OK?", Now), f).Headline.Key);
        Assert.Equal("Ask.Part.Fine.Plain", OfflineAssistant.Answer(QuestionParser.Parse("How is my CPU?", Now), f).Headline.Key);
        Assert.Equal("Ask.Part.Fine.Plain", OfflineAssistant.Answer(QuestionParser.Parse("check my processor", Now), f).Headline.Key);
    }

    [Fact]
    public void Only_the_yes_no_headline_starts_with_yes_in_both_languages()
    {
        foreach (var lang in new[] { "en", "es" })
        {
            var d = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
                File.ReadAllText(Path.Combine(Repo.Root, "src", "Monitor.App", "Localization", $"Strings.{lang}.json")))!;
            var yes = d.Where(kv => kv.Key.StartsWith("Ask.", StringComparison.Ordinal)
                                    && (kv.Value.StartsWith("Yes,", StringComparison.Ordinal) || kv.Value.StartsWith("Sí,", StringComparison.Ordinal)))
                       .Select(kv => kv.Key).ToList();
            Assert.Equal(["Ask.Part.Fine"], yes);
        }
    }

    [Fact]
    public void Upgrade_text_follows_desktop_or_laptop()
    {
        var integrated = AllFine() with
        {
            Components = [CpuSnap(), GpuSnap(vramTotalMb: 512, vramUsedMb: 200), RamSnap(10, 22)],
            Statuses = [Cpu(52, HeatStatus.Fine), Memory(31)],
        };
        var desktop = UpgradeAdvisor.Advise(integrated with { Form = FormFactor.Desktop });
        Assert.Contains(desktop.Notes, n => n.Key == "Ask.Up.GpuFitNote.Desktop");
        Assert.Contains(desktop.Notes, n => n.Key == "Ask.Up.Platform");
        Assert.DoesNotContain(desktop.Notes, n => n.Key.Contains("Laptop", StringComparison.Ordinal));

        var laptop = UpgradeAdvisor.Advise(integrated with { Form = FormFactor.Laptop });
        Assert.Contains(laptop.Notes, n => n.Key == "Ask.Up.GpuFitNote.Laptop");
        Assert.Contains(laptop.Notes, n => n.Key == "Ask.Up.Platform.Laptop");
    }

    [Fact]
    public void Desktop_text_never_mentions_laptops()
    {
        var en = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(
            File.ReadAllText(Path.Combine(Repo.Root, "src", "Monitor.App", "Localization", "Strings.en.json")))!;
        Assert.DoesNotContain("laptop", en["Ask.Up.GpuFitNote.Desktop"], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("laptop", en["Ask.Do.Airflow.Desktop"], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("laptop", en["Ask.Up.Platform"], StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(128, FormFactor.Desktop)]
    [InlineData(255, FormFactor.Unknown)]
    [InlineData(1, FormFactor.Laptop)]
    [InlineData(8, FormFactor.Laptop)]
    public void A_battery_means_a_laptop(byte flag, FormFactor expected) =>
        Assert.Equal(expected, FormFactorProbe.FromBatteryFlag(flag));
}

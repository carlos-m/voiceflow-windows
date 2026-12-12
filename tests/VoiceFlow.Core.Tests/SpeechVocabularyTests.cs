using VoiceFlow.Core.Settings;
using VoiceFlow.Core.Speech;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class SpeechVocabularyTests
{
    [Fact]
    public void BuiltInTerms_CoverTheRequestedTechnicalVocabulary()
    {
        string[] required =
        [
            "commit", "deploy", "merge", "push", "pull", "build", "release", "sprint",
            "backlog", "ticket", "branch", "feature", "hotfix", "rollback", "pipeline",
            "endpoint", "payload", "framework", "cache", "query", "schema", "migration",
            "dashboard", "roadmap", "stakeholder", "KPI", "OKR", "QBR", "demo", "deck",
            "follow-up", "onboarding", "churn", "lead", "IA", "AI",
        ];

        foreach (var term in required)
        {
            Assert.Contains(SpeechVocabulary.BuiltInTerms, candidate =>
                string.Equals(candidate, term, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void BuildPromptTerms_FiltersInvalidPhrasesAndDeduplicatesWithoutCase()
    {
        var terms = SpeechVocabulary.BuildPromptTerms(
            [
                " commit ",
                "COMMIT",
                "two words",
                "this term has far too many words",
                "bad,term",
                "<script>",
                new string('x', SpeechVocabulary.MaxTermLength + 1),
                "C++",
                ".NET",
                " ",
            ],
            builtInTerms: []);

        Assert.Equal(["commit", "two words", "C++", ".NET"], terms);
    }

    [Fact]
    public void BuildPromptTerms_IncludesBuiltInsFirstAndKeepsUniquePersonalTerms()
    {
        var terms = SpeechVocabulary.BuildPromptTerms(
            ["QBR", "Contoso", "commit"],
            builtInTerms: ["commit", "deploy", "QBR", "pipeline"]);

        Assert.Equal("commit", terms[0]);
        Assert.Equal("deploy", terms[1]);
        Assert.Equal("QBR", terms[2]);
        Assert.Equal("pipeline", terms[3]);
        Assert.Contains("Contoso", terms);
        Assert.Single(terms, term => string.Equals(term, "commit", StringComparison.OrdinalIgnoreCase));
        Assert.Single(terms, term => string.Equals(term, "QBR", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildPromptTerms_RespectsTheTermAndCharacterBudget()
    {
        var candidates = Enumerable.Range(1, 200).Select(index => $"term{index}").ToArray();

        var byTerms = SpeechVocabulary.BuildPromptTerms(candidates, [], maxTerms: 10, maxCharacters: 1000);
        Assert.Equal(10, byTerms.Count);

        var byCharacters = SpeechVocabulary.BuildPromptTerms(candidates, [], maxTerms: 60, maxCharacters: 40);
        Assert.InRange(string.Join(", ", byCharacters).Length, 1, 40);

        // A large personal vocabulary must never push the sprint's core terms out of the prompt.
        var withDefaults = SpeechVocabulary.BuildPromptTerms(candidates);
        Assert.Contains("commit", withDefaults);
        Assert.Contains("deploy", withDefaults);
        Assert.Contains("QBR", withDefaults);
        Assert.InRange(withDefaults.Count, 1, SpeechVocabulary.DefaultMaxTerms);
        Assert.InRange(
            string.Join(", ", withDefaults).Length,
            1,
            SpeechVocabulary.DefaultMaxCharacters);
    }

    [Fact]
    public void BuildDecoderPrompt_FixedKeepsTheOriginalGenericPrompt()
    {
        var prompt = SpeechVocabulary.BuildDecoderPrompt(
            "es-ES",
            SpeechLanguageMode.Fixed,
            ["commit", "deploy"]);

        Assert.Contains("Dictado en español de España", prompt);
        Assert.DoesNotContain("Conserva tal cual", prompt);
        Assert.DoesNotContain("commit", prompt);
    }

    [Fact]
    public void BuildDecoderPrompt_MixedForcesTheLanguageAndKeepsTheTermsAsContext()
    {
        var prompt = SpeechVocabulary.BuildDecoderPrompt(
            "es-ES",
            SpeechLanguageMode.Mixed,
            ["commit", "deploy", "QBR"]);

        Assert.Contains("Transcribe en español de España", prompt);
        Assert.Contains("Conserva tal cual los términos técnicos en inglés", prompt);
        Assert.Contains("commit, deploy, QBR", prompt);
        Assert.DoesNotContain("English only", prompt);
    }

    [Fact]
    public void BuildDecoderPrompt_AutoDoesNotForceSpanishOrEnglish()
    {
        var prompt = SpeechVocabulary.BuildDecoderPrompt(
            "es-ES",
            SpeechLanguageMode.Auto,
            ["commit"]);

        Assert.DoesNotContain("Transcribe en español", prompt);
        Assert.DoesNotContain("Transcribe in US English", prompt);
        Assert.Contains("commit", prompt);
        Assert.Equal("auto", SpeechVocabulary.ResolveLanguage("es-ES", SpeechLanguageMode.Auto));
        Assert.Equal("es", SpeechVocabulary.ResolveLanguage("es-ES", SpeechLanguageMode.Mixed));
    }

    [Fact]
    public void LanguageMode_DefaultsToFixedAndNormalizesInvalidValues()
    {
        var settings = new AppSettings();
        Assert.Equal(SpeechLanguageMode.Fixed, settings.Speech.LanguageMode);

        settings.Speech.LanguageMode = (SpeechLanguageMode)99;
        SettingsDefaults.Normalize(settings);

        Assert.Equal(SpeechLanguageMode.Fixed, settings.Speech.LanguageMode);
    }

    [Fact]
    public void LanguageMode_ClonesWithTheRestOfTheSettings()
    {
        var settings = new AppSettings();
        settings.Speech.LanguageMode = SpeechLanguageMode.Mixed;

        var clone = settings.Clone();

        Assert.Equal(SpeechLanguageMode.Mixed, clone.Speech.LanguageMode);
    }
}

namespace VoiceFlow.Core.Speech;

/// <summary>
/// Technical terms that Whisper and the correction model should keep in English when the user dictates
/// in Spanish. The list is intentionally small and generic; <c>AiSettings.Vocabulary</c> is appended
/// to it so personal names and product terms travel to the recognizer too.
/// </summary>
public static class SpeechVocabulary
{
    public const int DefaultMaxTerms = 60;

    public const int DefaultMaxCharacters = 600;

    public const int MaxTermLength = 32;

    public const int MaxTermWords = 3;

    /// <summary>Frequent engineering, product and sales terms dictated in English inside Spanish.</summary>
    public static IReadOnlyList<string> BuiltInTerms { get; } =
    [
        "commit",
        "deploy",
        "merge",
        "push",
        "pull",
        "build",
        "release",
        "sprint",
        "backlog",
        "ticket",
        "branch",
        "feature",
        "hotfix",
        "rollback",
        "pipeline",
        "endpoint",
        "payload",
        "framework",
        "cache",
        "query",
        "schema",
        "migration",
        "dashboard",
        "roadmap",
        "stakeholder",
        "KPI",
        "OKR",
        "QBR",
        "IA",
        "AI",
        "demo",
        "deck",
        "follow-up",
        "onboarding",
        "churn",
        "lead",
    ];

    /// <summary>
    /// Builds the bounded term list that goes into the Whisper decoder prompt. Built-in technical
    /// terms come first so the sprint's core words always fit, then the personal vocabulary fills the
    /// remaining budget. Terms are filtered, deduplicated without case and cut to
    /// <paramref name="maxTerms"/> terms and <paramref name="maxCharacters"/> joined characters.
    /// </summary>
    public static IReadOnlyList<string> BuildPromptTerms(
        IEnumerable<string>? vocabulary = null,
        IEnumerable<string>? builtInTerms = null,
        int maxTerms = DefaultMaxTerms,
        int maxCharacters = DefaultMaxCharacters)
    {
        maxTerms = Math.Clamp(maxTerms, 0, 500);
        maxCharacters = Math.Clamp(maxCharacters, 0, 4000);

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var characters = 0;

        AddTerms(builtInTerms ?? BuiltInTerms);
        AddTerms(vocabulary);

        return result;

        void AddTerms(IEnumerable<string>? source)
        {
            if (source is null)
            {
                return;
            }

            foreach (var candidate in source)
            {
                if (result.Count >= maxTerms)
                {
                    return;
                }

                var term = NormalizeTerm(candidate);
                if (term is null || !seen.Add(term))
                {
                    continue;
                }

                var addedCharacters = term.Length + (result.Count == 0 ? 0 : 2);
                if (characters + addedCharacters > maxCharacters)
                {
                    return;
                }

                result.Add(term);
                characters += addedCharacters;
            }
        }
    }

    /// <summary>
    /// Returns a safe, single-line term, or null when the value is too long, a sentence, or contains
    /// characters that could turn the decoder prompt into text the model may echo.
    /// </summary>
    public static string? NormalizeTerm(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var term = string.Join(
            ' ',
            value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        if (term.Length is 0 or > MaxTermLength)
        {
            return null;
        }

        if (term.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > MaxTermWords)
        {
            return null;
        }

        var hasContent = false;
        foreach (var character in term)
        {
            if (character is >= '0' and <= '9' || char.IsLetter(character))
            {
                hasContent = true;
                continue;
            }

            // Technical spelling: C++, .NET, Node.js, mTLS, follow-up, CI/CD, C#.
            if (character is ' ' or '-' or '.' or '_' or '/' or '+' or '#')
            {
                continue;
            }

            return null;
        }

        return hasContent ? term : null;
    }

    /// <summary>
    /// Decoder prompt for one language mode. Fixed keeps the original generic prompt; Mixed forces the
    /// configured language and lists English technical terms; Auto leaves language detection to Whisper
    /// and only supplies the terms as neutral context.
    /// </summary>
    public static string BuildDecoderPrompt(
        string? languageTag,
        SpeechLanguageMode mode,
        IReadOnlyList<string>? terms = null)
    {
        var language = NormalizeLanguage(languageTag);
        var list = FormatTerms(terms);

        return mode switch
        {
            SpeechLanguageMode.Mixed when language == "en" => list.Length > 0
                ? $"VoiceFlow. Transcribe in US English. Keep these technical terms exactly as spoken: {list}."
                : "VoiceFlow. Dictation in US English with punctuation, capitalization, numbers and proper nouns.",
            SpeechLanguageMode.Mixed => list.Length > 0
                ? "VoiceFlow. Transcribe en español de España. Conserva tal cual los términos técnicos "
                  + $"en inglés: {list}."
                : "VoiceFlow. Dictado en español de España con puntuación, acentos, números y nombres propios.",
            SpeechLanguageMode.Auto => list.Length > 0
                ? $"VoiceFlow. Transcripción con puntuación y acentos. Términos técnicos en inglés: {list}."
                : "VoiceFlow.",
            _ => language switch
            {
                "es" => "VoiceFlow. Dictado en español de España con puntuación, acentos, números y nombres propios.",
                "en" => "VoiceFlow. Dictation in US English with punctuation, capitalization, numbers and proper nouns.",
                _ => "VoiceFlow.",
            },
        };
    }

    /// <summary>Whisper language code for a mode: Auto means "detect", everything else is forced.</summary>
    public static string ResolveLanguage(string? languageTag, SpeechLanguageMode mode) =>
        mode == SpeechLanguageMode.Auto ? "auto" : NormalizeLanguage(languageTag);

    public static string NormalizeLanguage(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return "auto";
        }

        var separator = tag.IndexOf('-');
        return (separator > 0 ? tag[..separator] : tag).ToLowerInvariant();
    }

    public static string ModeName(SpeechLanguageMode mode) => mode switch
    {
        SpeechLanguageMode.Mixed => "mixed",
        SpeechLanguageMode.Auto => "auto",
        _ => "fixed",
    };

    private static string FormatTerms(IReadOnlyList<string>? terms) =>
        terms is null || terms.Count == 0 ? string.Empty : string.Join(", ", terms);
}

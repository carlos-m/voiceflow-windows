namespace VoiceFlow.Core.Speech;

/// <summary>Speech engine that produces the raw transcription.</summary>
public enum SpeechEngineKind
{
    /// <summary>Legacy value kept so older settings files still deserialize. Always resolved to Whisper.</summary>
    Auto = 0,

    /// <summary>Legacy value kept only for settings compatibility; this engine is no longer available.</summary>
    WindowsMedia = 1,

    /// <summary>Legacy value kept only for settings compatibility; this engine is no longer available.</summary>
    SapiDesktop = 2,

    /// <summary>Local Whisper (whisper.cpp) transcription. Fully on-device; the only engine.</summary>
    WhisperLocal = 3,
}

/// <summary>
/// How the recognizer handles language. Fixed forces the configured language with the original
/// generic prompt; Mixed also forces it but adds English technical terms; Auto lets Whisper detect
/// the language for every recording.
/// </summary>
public enum SpeechLanguageMode
{
    Fixed = 0,
    Mixed = 1,
    Auto = 2,
}

/// <summary>A speech recognition language.</summary>
public sealed record SpeechLanguage(string Tag, string DisplayName)
{
    public static readonly SpeechLanguage EnglishUnitedStates = new("en-US", "English (United States)");
    public static readonly SpeechLanguage SpanishSpain = new("es-ES", "Spanish (Spain)");

    public static IReadOnlyList<SpeechLanguage> All { get; } = new[] { EnglishUnitedStates, SpanishSpain };

    public static SpeechLanguage FromTag(string? tag)
    {
        foreach (var language in All)
        {
            if (string.Equals(language.Tag, tag, StringComparison.OrdinalIgnoreCase))
            {
                return language;
            }
        }

        return EnglishUnitedStates;
    }
}

public enum SpeechErrorCode
{
    None = 0,
    NotSupported,
    LanguageNotInstalled,
    MicrophoneUnavailable,
    MicrophoneAccessDenied,
    PrivacyPolicyNotAccepted,
    RecognitionFailed,
    Cancelled,
    AlreadyRunning,
    Unknown,
}

/// <summary>Structured speech failure. Guidance is user-facing and never contains secrets.</summary>
public sealed record SpeechError(
    SpeechErrorCode Code,
    string Message,
    string? Guidance = null,
    int HResult = 0)
{
    public override string ToString() =>
        Guidance is null ? $"{Code}: {Message}" : $"{Code}: {Message} ({Guidance})";
}

public sealed record SpeechSessionOptions(
    SpeechLanguage Language,
    SpeechEngineKind Engine,
    double MinimumConfidence = 0,
    SpeechLanguageMode LanguageMode = SpeechLanguageMode.Fixed,
    IReadOnlyList<string>? Vocabulary = null,
    string? ArchivePath = null)
{
    /// <summary>The already-filtered terms that go into the decoder prompt (never the full vocabulary).</summary>
    public IReadOnlyList<string> PromptTerms => Vocabulary ?? Array.Empty<string>();
}

public sealed record SpeechStartResult(
    bool Success,
    SpeechEngineKind Engine,
    SpeechLanguage Language,
    SpeechError? Error = null);

public sealed class SpeechTextEventArgs(string text, double confidence, bool isFinal) : EventArgs
{
    public string Text { get; } = text;
    public double Confidence { get; } = confidence;
    public bool IsFinal { get; } = isFinal;
}

public sealed class SpeechErrorEventArgs(SpeechError error) : EventArgs
{
    public SpeechError Error { get; } = error;
}

/// <summary>A recognizer selected by the factory, plus a user-visible note when a fallback happened.</summary>
public sealed record SpeechRecognizerSelection(ISpeechRecognizer Recognizer, string? FallbackNotice = null);

/// <summary>
/// Optional recognizer capability: a smoothed 0..1 microphone level for UI meters. Audio is still
/// processed locally; this only exposes an amplitude value.
/// </summary>
public interface IAudioLevelSource
{
    event EventHandler<float>? AudioLevelChanged;
}

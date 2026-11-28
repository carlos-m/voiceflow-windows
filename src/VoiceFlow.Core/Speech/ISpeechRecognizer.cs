namespace VoiceFlow.Core.Speech;

/// <summary>
/// Stage 1 of VoiceFlow: microphone audio to raw text. Implementations must be strictly local;
/// audio never leaves the machine and is never handed to an AI provider.
/// </summary>
public interface ISpeechRecognizer : IAsyncDisposable
{
    SpeechEngineKind Engine { get; }

    SpeechLanguage Language { get; }

    bool IsRunning { get; }

    /// <summary>Raised for partial hypotheses and finalized utterances.</summary>
    event EventHandler<SpeechTextEventArgs>? TextRecognized;

    /// <summary>Raised for non-fatal and fatal recognition errors.</summary>
    event EventHandler<SpeechErrorEventArgs>? ErrorOccurred;

    Task<SpeechStartResult> StartAsync(SpeechSessionOptions options, CancellationToken cancellationToken);

    /// <summary>Stops capture and returns the accumulated raw transcription.</summary>
    Task<string> StopAsync(CancellationToken cancellationToken);

    /// <summary>Cancels the session and discards any in-flight recognition.</summary>
    Task CancelAsync(CancellationToken cancellationToken);
}

/// <summary>Creates speech recognizers. Engine choice and availability live in the implementation.</summary>
public interface ISpeechRecognizerFactory
{
    /// <summary>Creates a recognizer for a concrete engine and language, or throws SpeechUnavailableException.</summary>
    Task<ISpeechRecognizer> CreateAsync(SpeechEngineKind engine, SpeechLanguage language, CancellationToken cancellationToken);

    /// <summary>Engines that are plausibly usable for the configured preference, in priority order.</summary>
    IReadOnlyList<SpeechEngineKind> GetCandidateEngines(SpeechEngineKind preference);

    /// <summary>Human readable availability report for diagnostics and settings.</summary>
    Task<SpeechAvailabilityReport> GetAvailabilityAsync(CancellationToken cancellationToken);
}

public sealed class SpeechUnavailableException(SpeechError error) : Exception(error.Message)
{
    public SpeechError Error { get; } = error;
}

public sealed record SpeechEngineStatus(
    SpeechEngineKind Engine,
    string DisplayName,
    bool Available,
    IReadOnlyList<string> Languages,
    string? Detail);

public sealed record SpeechAvailabilityReport(
    IReadOnlyList<SpeechEngineStatus> Engines,
    bool MicrophonePresent,
    string? MicrophoneDetail,
    string? WindowsMediaNote)
{
    public static SpeechAvailabilityReport Unknown { get; } = new(
        Array.Empty<SpeechEngineStatus>(), false, "Not probed", null);
}

using VoiceFlow.Core.Speech;

namespace VoiceFlow.Core.Pipeline;

public enum DictationState
{
    Ready = 0,
    Initializing = 1,
    Listening = 2,
    Processing = 3,
    Inserting = 4,
    Completed = 5,
    Error = 6,
}

public sealed class InvalidStateTransitionException(DictationState from, DictationState to)
    : InvalidOperationException($"VoiceFlow cannot move from {from} to {to}.")
{
    public DictationState From { get; } = from;

    public DictationState To { get; } = to;
}

public sealed class DictationStateChangedEventArgs(
    DictationState state,
    string? message,
    DictationSession? session) : EventArgs
{
    public DictationState State { get; } = state;

    public string? Message { get; } = message;

    public DictationSession? Session { get; } = session;
}

/// <summary>
/// Explicit, guarded lifecycle for one dictation interaction. Every transition is validated so the
/// UI can never show a state the pipeline is not actually in.
/// </summary>
public sealed class DictationStateMachine
{
    private static readonly Dictionary<DictationState, DictationState[]> AllowedTransitions = new()
    {
        [DictationState.Ready] = [DictationState.Initializing],
        [DictationState.Initializing] = [DictationState.Listening, DictationState.Error, DictationState.Ready],
        [DictationState.Listening] = [DictationState.Processing, DictationState.Error, DictationState.Ready],
        [DictationState.Processing] = [DictationState.Inserting, DictationState.Completed, DictationState.Error, DictationState.Ready],
        [DictationState.Inserting] = [DictationState.Completed, DictationState.Error],
        [DictationState.Completed] = [DictationState.Ready, DictationState.Initializing],
        [DictationState.Error] = [DictationState.Ready, DictationState.Initializing],
    };

    private readonly object _gate = new();

    public DictationState State { get; private set; } = DictationState.Ready;

    public event EventHandler<DictationStateChangedEventArgs>? Changed;

    public bool CanTransitionTo(DictationState next)
    {
        lock (_gate)
        {
            return AllowedTransitions.TryGetValue(State, out var allowed) && Array.IndexOf(allowed, next) >= 0;
        }
    }

    public bool TryTransitionTo(DictationState next, string? message = null)
    {
        DictationState previous;
        lock (_gate)
        {
            if (!AllowedTransitions.TryGetValue(State, out var allowed) || Array.IndexOf(allowed, next) < 0)
            {
                return false;
            }

            previous = State;
            State = next;
        }

        Changed?.Invoke(this, new DictationStateChangedEventArgs(next, message, null));
        _ = previous;
        return true;
    }

    public void TransitionTo(DictationState next, string? message = null)
    {
        lock (_gate)
        {
            if (!AllowedTransitions.TryGetValue(State, out var allowed) || Array.IndexOf(allowed, next) < 0)
            {
                throw new InvalidStateTransitionException(State, next);
            }
        }

        TryTransitionTo(next, message);
    }
}

public sealed class DictationSession
{
    public string Id { get; } = Guid.NewGuid().ToString("N");

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? StoppedAt { get; set; }

    public VoiceFlow.Core.Insertion.TargetWindow? Target { get; init; }

    public SpeechLanguage Language { get; init; } = SpeechLanguage.EnglishUnitedStates;

    public SpeechLanguageMode LanguageMode { get; init; } = SpeechLanguageMode.Fixed;

    /// <summary>Filtered terms that were placed in the Whisper decoder prompt for this session.</summary>
    public IReadOnlyList<string> PromptTerms { get; init; } = Array.Empty<string>();

    public SpeechEngineKind Engine { get; set; }

    public string RawText { get; set; } = string.Empty;

    /// <summary>Text after deterministic spoken-command formatting, before the correction model.</summary>
    public string? FormattedText { get; set; }

    public string? FinalText { get; set; }

    public bool EnhancementUsed { get; set; }

    public TimeSpan? EnhancementDuration { get; set; }

    public string? Warning { get; set; }

    /// <summary>User-facing note shown even when the session succeeds (for example, lists need AI).</summary>
    public string? Notice { get; set; }

    public string? Error { get; set; }

    public bool ClipboardFallbackUsed { get; set; }
}

public sealed record DictationOutcome(
    DictationSession Session,
    bool Succeeded,
    bool Inserted,
    bool CopiedToClipboard,
    string Message);

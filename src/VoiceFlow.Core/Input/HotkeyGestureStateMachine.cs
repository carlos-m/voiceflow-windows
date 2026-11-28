namespace VoiceFlow.Core.Input;

/// <summary>How the global dictation shortcut reacts to presses and releases.</summary>
public enum HotkeyMode
{
    /// <summary>Press to start, press again to stop. The behaviour before Sprint 3.</summary>
    Toggle = 0,

    /// <summary>Keep the shortcut pressed while speaking; releasing stops and inserts.</summary>
    Hold = 1,

    /// <summary>
    /// Holding behaves like push-to-talk. Two quick presses keep the session listening (hands-free)
    /// until the next press. A single quick press does nothing.
    /// </summary>
    HoldOrDoubleTap = 2,
}

/// <summary>The high-level command produced by a shortcut gesture.</summary>
public enum HotkeyGestureAction
{
    /// <summary>Nothing to do.</summary>
    Ignore = 0,

    /// <summary>Start listening (or keep the current session in Toggle mode).</summary>
    Start = 1,

    /// <summary>Stop listening and insert the transcription.</summary>
    Stop = 2,

    /// <summary>Keep the session listening after a double tap (hands-free).</summary>
    Lock = 3,

    /// <summary>Discard the current short session without transcribing or inserting anything.</summary>
    Cancel = 4,
}

/// <summary>
/// Pure gesture logic for the global shortcut. It receives only key transitions with monotonic
/// timestamps, so it can be tested without Win32. Auto-repeat is represented by a second
/// <see cref="KeyDown"/> without an intervening <see cref="KeyUp"/> and is ignored.
/// </summary>
/// <remarks>
/// In <see cref="HotkeyMode.HoldOrDoubleTap"/> the double-tap window is measured from the release
/// of the first quick press to the press of the second one. The first quick press starts the
/// microphone immediately (push-to-talk must not wait) but is cancelled if the second press never
/// arrives; <see cref="Tick"/> resolves that pending window. Once locked, the next press stops the
/// session.
/// </remarks>
public sealed class HotkeyGestureStateMachine
{
    public const int DefaultDoubleTapWindowMs = 400;
    public const int MinDoubleTapWindowMs = 200;
    public const int MaxDoubleTapWindowMs = 600;
    public const int DefaultMinimumHoldMs = 150;
    public const int MinHoldMs = 100;
    public const int MaxHoldMs = 400;

    private static readonly IReadOnlyList<HotkeyGestureAction> Ignore = [HotkeyGestureAction.Ignore];
    private static readonly IReadOnlyList<HotkeyGestureAction> Start = [HotkeyGestureAction.Start];
    private static readonly IReadOnlyList<HotkeyGestureAction> Stop = [HotkeyGestureAction.Stop];
    private static readonly IReadOnlyList<HotkeyGestureAction> Lock = [HotkeyGestureAction.Lock];
    private static readonly IReadOnlyList<HotkeyGestureAction> Cancel = [HotkeyGestureAction.Cancel];
    private static readonly IReadOnlyList<HotkeyGestureAction> CancelThenStart =
        [HotkeyGestureAction.Cancel, HotkeyGestureAction.Start];

    private bool _isDown;
    private bool _sessionActive;
    private bool _locked;
    private bool _waitingForSecondTap;
    private long _pressStartedAt;
    private long _tapReleasedAt;

    public HotkeyGestureStateMachine(
        HotkeyMode mode,
        int doubleTapWindowMs = DefaultDoubleTapWindowMs,
        int minimumHoldMs = DefaultMinimumHoldMs)
    {
        Mode = Enum.IsDefined(mode) ? mode : HotkeyMode.Toggle;
        DoubleTapWindowMs = Math.Clamp(doubleTapWindowMs, MinDoubleTapWindowMs, MaxDoubleTapWindowMs);
        MinimumHoldMs = Math.Clamp(minimumHoldMs, MinHoldMs, MaxHoldMs);
    }

    public HotkeyMode Mode { get; }

    public int DoubleTapWindowMs { get; }

    public int MinimumHoldMs { get; }

    /// <summary>True while a session is considered open (listening, or a short tap awaiting its pair).</summary>
    public bool IsSessionActive => _sessionActive;

    /// <summary>True while the dictation was locked by a double tap and waits for the next press.</summary>
    public bool IsLocked => _locked;

    /// <summary>True while a quick release waits for a possible second press.</summary>
    public bool IsWaitingForDoubleTap => _waitingForSecondTap;

    /// <summary>
    /// A fresh key press. <paramref name="modifiersMatch"/> lets the caller reject a press whose
    /// modifiers do not match the configured gesture; such a press never starts a session.
    /// </summary>
    public IReadOnlyList<HotkeyGestureAction> KeyDown(long timestampMs, bool modifiersMatch = true)
    {
        if (!modifiersMatch)
        {
            // Track the physical key so its auto-repeats and release stay ignored.
            _isDown = true;
            return Ignore;
        }

        return Mode switch
        {
            HotkeyMode.Toggle => OnToggleDown(),
            HotkeyMode.Hold => OnHoldDown(timestampMs),
            _ => OnHoldOrDoubleTapDown(timestampMs),
        };
    }

    /// <summary>A key release. Modifiers may already be released; the base key is what matters.</summary>
    public IReadOnlyList<HotkeyGestureAction> KeyUp(long timestampMs)
    {
        if (!_isDown)
        {
            return Ignore;
        }

        _isDown = false;

        return Mode switch
        {
            HotkeyMode.Toggle => Ignore,
            HotkeyMode.Hold => OnHoldUp(timestampMs),
            _ => OnHoldOrDoubleTapUp(timestampMs),
        };
    }

    /// <summary>
    /// Resolves a pending double-tap window. The host calls this periodically after a quick
    /// release; when the window elapses without a second press, the short session is cancelled.
    /// </summary>
    public IReadOnlyList<HotkeyGestureAction> Tick(long timestampMs)
    {
        if (!_waitingForSecondTap || timestampMs - _tapReleasedAt <= DoubleTapWindowMs)
        {
            return Ignore;
        }

        _waitingForSecondTap = false;
        _sessionActive = false;
        return Cancel;
    }

    /// <summary>Forgets every in-flight gesture; used when a session ends through another path.</summary>
    public void Reset()
    {
        _isDown = false;
        _sessionActive = false;
        _locked = false;
        _waitingForSecondTap = false;
        _pressStartedAt = 0;
        _tapReleasedAt = 0;
    }

    private IReadOnlyList<HotkeyGestureAction> OnToggleDown()
    {
        if (_isDown)
        {
            return Ignore;
        }

        _isDown = true;
        if (_sessionActive)
        {
            _sessionActive = false;
            return Stop;
        }

        _sessionActive = true;
        return Start;
    }

    private IReadOnlyList<HotkeyGestureAction> OnHoldDown(long timestampMs)
    {
        if (_isDown || _sessionActive)
        {
            return Ignore;
        }

        _isDown = true;
        _pressStartedAt = timestampMs;
        _sessionActive = true;
        return Start;
    }

    private IReadOnlyList<HotkeyGestureAction> OnHoldUp(long timestampMs)
    {
        if (!_sessionActive)
        {
            return Ignore;
        }

        _sessionActive = false;
        return timestampMs - _pressStartedAt < MinimumHoldMs ? Cancel : Stop;
    }

    private IReadOnlyList<HotkeyGestureAction> OnHoldOrDoubleTapDown(long timestampMs)
    {
        if (_locked)
        {
            if (_isDown)
            {
                return Ignore;
            }

            _isDown = true;
            _locked = false;
            _sessionActive = false;
            return Stop;
        }

        if (_isDown)
        {
            return Ignore;
        }

        _isDown = true;

        if (_waitingForSecondTap)
        {
            _waitingForSecondTap = false;
            if (timestampMs - _tapReleasedAt <= DoubleTapWindowMs)
            {
                _locked = true;
                return Lock;
            }

            // The first quick press expired while no tick ran: discard it and treat the current
            // press as the beginning of a fresh hold.
            _sessionActive = true;
            _pressStartedAt = timestampMs;
            return CancelThenStart;
        }

        _sessionActive = true;
        _pressStartedAt = timestampMs;
        return Start;
    }

    private IReadOnlyList<HotkeyGestureAction> OnHoldOrDoubleTapUp(long timestampMs)
    {
        if (_locked || !_sessionActive)
        {
            return Ignore;
        }

        if (timestampMs - _pressStartedAt >= MinimumHoldMs)
        {
            _sessionActive = false;
            return Stop;
        }

        // Short tap: keep the microphone open briefly in case this is the first half of a double
        // tap. Tick cancels it when the window expires.
        _waitingForSecondTap = true;
        _tapReleasedAt = timestampMs;
        return Ignore;
    }
}

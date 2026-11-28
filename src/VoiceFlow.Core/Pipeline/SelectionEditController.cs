using System.Diagnostics;
using System.Text;
using VoiceFlow.Core.Abstractions;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Core.Selection;
using VoiceFlow.Core.Settings;
using VoiceFlow.Core.Speech;
using VoiceFlow.Core.Text;

namespace VoiceFlow.Core.Pipeline;

public sealed class SelectionEditStateChangedEventArgs(
    DictationState state,
    string? message,
    SelectionEditSession? session) : EventArgs
{
    public DictationState State { get; } = state;

    public string? Message { get; } = message;

    public SelectionEditSession? Session { get; } = session;
}

/// <summary>One voice-edit interaction: capture the selection, record the instruction, edit it.</summary>
public sealed class SelectionEditSession
{
    public string Id { get; } = Guid.NewGuid().ToString("N");

    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? ListeningStartedAt { get; set; }

    public DateTimeOffset? StoppedAt { get; set; }

    public TargetWindow? Target { get; init; }

    public SpeechLanguage Language { get; init; } = SpeechLanguage.EnglishUnitedStates;

    public SpeechLanguageMode LanguageMode { get; init; } = SpeechLanguageMode.Fixed;

    public IReadOnlyList<string> PromptTerms { get; init; } = Array.Empty<string>();

    public SelectionCaptureMethod CaptureMethod { get; set; }

    public TimeSpan CaptureDuration { get; set; }

    public string SelectedText { get; set; } = string.Empty;

    public string Instruction { get; set; } = string.Empty;

    public string? FinalText { get; set; }

    public string ProfileId { get; set; } = TextEnhancementProfiles.SelectionEditId;

    public string ProviderId { get; set; } = string.Empty;

    public string ModelId { get; set; } = string.Empty;

    public bool EnhancementUsed { get; set; }

    public TimeSpan? EnhancementDuration { get; set; }

    public string? Warning { get; set; }

    public string? Error { get; set; }

    public bool ClipboardFallbackUsed { get; set; }
}

public sealed record SelectionEditOutcome(
    SelectionEditSession Session,
    bool Succeeded,
    bool Replaced,
    bool CopiedToClipboard,
    string Message);

/// <summary>
/// Result of processing a selection edit without owning the recording/state machine. The smart
/// shortcut uses this so it can record immediately and decide the mode when the user stops.
/// </summary>
public sealed record SelectionEditResult(
    bool Succeeded,
    bool Replaced,
    bool CopiedToClipboard,
    string Message,
    string? FinalText = null,
    bool Enhanced = false,
    TimeSpan? EnhancementDuration = null,
    string? Warning = null)
{
    public static SelectionEditResult Success(
        string finalText,
        bool enhanced,
        TimeSpan? enhancementDuration,
        string message = "Selection replaced") =>
        new(true, true, false, message, finalText, enhanced, enhancementDuration);

    public static SelectionEditResult Failure(
        string message,
        bool copiedToClipboard = false,
        string? finalText = null,
        bool enhanced = false,
        TimeSpan? enhancementDuration = null) =>
        new(false, false, copiedToClipboard, message, finalText, enhanced, enhancementDuration);
}

/// <summary>
/// Orchestrates voice editing of an existing selection: capture -> record a short instruction ->
/// ask the configured provider to apply it -> verify the target window -> replace the selection.
/// It is deliberately separate from <see cref="DictationController"/>: an edit never inserts raw
/// speech, and any AI failure leaves the original selection untouched.
/// </summary>
public sealed class SelectionEditController : IAsyncDisposable
{
    public const string NoSelectionMessage = "Selecciona texto antes de editar";

    private const int InstructionStopBudgetSeconds = 60;

    /// <summary>
    /// A selection edit is one instruction over one text. Refuse a selection large enough to make the
    /// enhancer split it into chunks, because each chunk would otherwise lose the instruction.
    /// </summary>
    private const int MaxSelectionCharacters = 7000;

    private readonly ISpeechRecognizerFactory _recognizerFactory;
    private readonly ITextEnhancerFactory _enhancerFactory;
    private readonly ITextInjector _injector;
    private readonly ITargetWindowProvider _targetProvider;
    private readonly ISelectionCaptureService _selectionCapture;
    private readonly IWindowFocusService _focus;
    private readonly ISettingsService _settingsService;
    private readonly IAppLogger _logger;
    private readonly TranscriptJournal? _journal;
    private readonly LastAudioArchive? _audioArchive;
    private readonly TimeSpan _captureTimeout;

    private readonly DictationStateMachine _machine = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private readonly StringBuilder _finalized = new();

    private ISpeechRecognizer? _recognizer;
    private IAudioLevelSource? _audioLevelSource;
    private SelectionEditSession? _session;
    private bool _disposed;

    public SelectionEditController(
        ISpeechRecognizerFactory recognizerFactory,
        ITextEnhancerFactory enhancerFactory,
        ITextInjector injector,
        ITargetWindowProvider targetProvider,
        ISelectionCaptureService selectionCapture,
        IWindowFocusService focus,
        ISettingsService settingsService,
        IAppLogger? logger = null,
        TranscriptJournal? journal = null,
        TimeSpan? captureTimeout = null,
        LastAudioArchive? audioArchive = null)
    {
        _recognizerFactory = recognizerFactory ?? throw new ArgumentNullException(nameof(recognizerFactory));
        _enhancerFactory = enhancerFactory ?? throw new ArgumentNullException(nameof(enhancerFactory));
        _injector = injector ?? throw new ArgumentNullException(nameof(injector));
        _targetProvider = targetProvider ?? throw new ArgumentNullException(nameof(targetProvider));
        _selectionCapture = selectionCapture ?? throw new ArgumentNullException(nameof(selectionCapture));
        _focus = focus ?? throw new ArgumentNullException(nameof(focus));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? NullAppLogger.Instance;
        _journal = journal;
        _audioArchive = audioArchive;
        _captureTimeout = captureTimeout ?? TimeSpan.FromMilliseconds(1200);
        _machine.Changed += OnStateMachineChanged;
    }

    public DictationState State => _machine.State;

    public SelectionEditSession? CurrentSession => _session;

    public SelectionEditOutcome? LastOutcome { get; private set; }

    public string? LastFinalText => _session?.FinalText;

    public bool IsBusy => _machine.State is DictationState.Initializing or DictationState.Listening
        or DictationState.Processing or DictationState.Inserting;

    public event EventHandler<SelectionEditStateChangedEventArgs>? StateChanged;

    public event EventHandler<SelectionEditOutcome>? SessionFinished;

    public event EventHandler<float>? AudioLevelChanged;

    /// <summary>Shortcut entry point: start an edit, or finish the instruction and replace.</summary>
    public async Task ToggleAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            _logger.Info($"Selection edit ignored: busy in state {_machine.State}.");
            return;
        }

        try
        {
            switch (_machine.State)
            {
                case DictationState.Ready:
                case DictationState.Completed:
                case DictationState.Error:
                    await StartAsync(cancellationToken).ConfigureAwait(false);
                    break;
                case DictationState.Listening:
                    await FinishAsync(cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    _logger.Info($"Selection edit ignored in state {_machine.State}.");
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            _logger.Info("Selection edit cancelled.");
            await CleanupRecognizerAsync().ConfigureAwait(false);
            _machine.TryTransitionTo(DictationState.Ready, "Cancelled");
        }
        catch (Exception ex)
        {
            _logger.Error("Unexpected selection edit failure.", ex);
            await CleanupRecognizerAsync().ConfigureAwait(false);
            Fail("VoiceFlow could not complete the selection edit. The selection was not changed.");
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Reset()
    {
        if (_machine.State is DictationState.Completed or DictationState.Error)
        {
            _machine.TryTransitionTo(DictationState.Ready);
        }
    }

    /// <summary>Escape while listening: stop capture and leave the selection exactly as it was.</summary>
    public async Task CancelAsync(CancellationToken cancellationToken = default)
    {
        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            if (_machine.State is DictationState.Listening)
            {
                await CleanupRecognizerAsync(cancellationToken).ConfigureAwait(false);
                if (_session is not null)
                {
                    _session.Error = "Cancelled";
                }

                _machine.TryTransitionTo(DictationState.Ready, "Cancelled");
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await CleanupRecognizerAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    /// <summary>
    /// Starts an edit with a selection that the smart-shortcut router already captured. This avoids
    /// capturing the selection twice and keeps the same target window the user was using.
    /// </summary>
    public async Task StartFromSelectionAsync(
        TargetWindow target,
        SelectionCaptureResult capture,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        _logger.Info(
            $"Selection edit requested (state {_machine.State}, {capture.Status}, "
            + $"{capture.Text.Length} characters).");

        if (!await _gate.WaitAsync(0, cancellationToken))
        {
            _logger.Info($"Selection edit not started: busy in state {_machine.State}.");
            return;
        }

        try
        {
            if (_machine.State is not (DictationState.Ready or DictationState.Completed or DictationState.Error))
            {
                _logger.Info($"Selection edit not started in state {_machine.State}.");
                return;
            }

            _logger.Debug("Selection edit gate acquired; preparing the session.");
            await StartCoreAsync(target, capture, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _logger.Info("Selection edit cancelled while starting.");
            await CleanupRecognizerAsync().ConfigureAwait(false);
            _machine.TryTransitionTo(DictationState.Ready, "Cancelled");
        }
        catch (Exception ex)
        {
            _logger.Error("Unexpected selection edit failure while starting.", ex);
            await CleanupRecognizerAsync().ConfigureAwait(false);
            Fail("VoiceFlow could not complete the selection edit. The selection was not changed.");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Applies an already recorded instruction to a selection that the smart shortcut captured in
    /// parallel with the recording. This method does not touch this controller's state machine or
    /// events: the dictation controller owns the visible session and uses the returned result.
    /// </summary>
    public async Task<SelectionEditResult> ProcessInstructionAsync(
        TargetWindow target,
        SelectionCaptureResult capture,
        string instruction,
        SpeechLanguage language,
        TimeSpan audioDuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(capture);

        if (capture.IsFailure)
        {
            return SelectionEditResult.Failure(
                "VoiceFlow could not check whether text is selected. The selection was not changed.");
        }

        if (!capture.HasSelection)
        {
            return SelectionEditResult.Failure(NoSelectionMessage + ".");
        }

        var maxCharacters = Math.Clamp(
            _settingsService.Current.Ai.MaxInputCharacters - 1500,
            200,
            MaxSelectionCharacters);
        if (capture.Text.Length > maxCharacters)
        {
            return SelectionEditResult.Failure(
                $"The selection is too long to edit by voice ({capture.Text.Length} characters; the limit is {maxCharacters}). The selection was not changed.");
        }

        var spoken = TextNormalizer.Normalize(instruction);
        if (spoken.Length == 0)
        {
            return SelectionEditResult.Failure("No instruction was detected. The selection was not changed.");
        }

        if (audioDuration < TimeSpan.Zero)
        {
            audioDuration = TimeSpan.Zero;
        }

        var now = DateTimeOffset.UtcNow;
        var session = new SelectionEditSession
        {
            Target = target,
            Language = language,
            CaptureMethod = capture.Method,
            CaptureDuration = capture.Duration,
            SelectedText = capture.Text,
            Instruction = spoken,
            ListeningStartedAt = now - audioDuration,
            StoppedAt = now,
        };

        return await EnhanceAndReplaceCoreAsync(session, spoken, cancellationToken).ConfigureAwait(false);
    }

    private async Task StartAsync(CancellationToken cancellationToken)
    {
        var settings = _settingsService.Current;

        // Without AI there is no edit and the selection must remain untouched. Check before the
        // clipboard probe so even the fallback copy is skipped.
        if (!settings.Ai.Enabled)
        {
            PrepareForStart();
            var disabledTarget = _targetProvider.CaptureForeground();
            _session = disabledTarget is null
                ? null
                : new SelectionEditSession
                {
                    Target = disabledTarget,
                    Language = SpeechLanguage.FromTag(settings.Speech.Language),
                };
            Fail("Voice editing needs AI text correction. Turn it on in Settings > AI correction. The selection was not changed.");
            return;
        }

        var target = _targetProvider.CaptureForeground();
        if (target is null)
        {
            PrepareForStart();
            _session = null;
            Fail("No active application window was found to edit.");
            return;
        }

        var capture = await _selectionCapture
            .CaptureAsync(target, _captureTimeout, cancellationToken);

        await StartCoreAsync(target, capture, cancellationToken);
    }

    private async Task StartCoreAsync(
        TargetWindow target,
        SelectionCaptureResult capture,
        CancellationToken cancellationToken)
    {
        var settings = _settingsService.Current;
        var language = SpeechLanguage.FromTag(settings.Speech.Language);
        var promptTerms = SpeechVocabulary.BuildPromptTerms(settings.Ai.Vocabulary);

        PrepareForStart();
        _session = new SelectionEditSession
        {
            Target = target,
            Language = language,
            LanguageMode = settings.Speech.LanguageMode,
            PromptTerms = promptTerms,
            CaptureMethod = capture.Method,
            CaptureDuration = capture.Duration,
        };

        // Without AI there is no edit and the selection must remain untouched.
        if (!settings.Ai.Enabled)
        {
            Fail("Voice editing needs AI text correction. Turn it on in Settings > AI correction. The selection was not changed.");
            return;
        }

        if (capture.IsFailure)
        {
            var detail = string.IsNullOrWhiteSpace(capture.Message) ? string.Empty : " " + capture.Message;
            Fail("VoiceFlow could not check whether text is selected." + detail + " Nothing was recorded.");
            return;
        }

        if (!capture.HasSelection)
        {
            var detail = string.IsNullOrWhiteSpace(capture.Message) ? string.Empty : " " + capture.Message;
            Fail(NoSelectionMessage + "." + detail);
            return;
        }

        var maxCharacters = Math.Clamp(settings.Ai.MaxInputCharacters - 1500, 200, MaxSelectionCharacters);
        if (capture.Text.Length > maxCharacters)
        {
            Fail($"The selection is too long to edit by voice ({capture.Text.Length} characters; the limit is {maxCharacters}). The selection was not changed.");
            return;
        }

        _session.SelectedText = capture.Text;
        _session.ListeningStartedAt = DateTimeOffset.UtcNow;
        _logger.Info("Selection edit captured text accepted; starting the instruction recognizer.");

        var candidates = _recognizerFactory.GetCandidateEngines(settings.Speech.Engine);
        SpeechError? lastError = null;

        foreach (var engine in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ISpeechRecognizer? recognizer = null;
            try
            {
                recognizer = await _recognizerFactory.CreateAsync(engine, language, cancellationToken);
                recognizer.TextRecognized += OnTextRecognized;
                recognizer.ErrorOccurred += OnSpeechError;

                var start = await recognizer.StartAsync(
                    new SpeechSessionOptions(
                        language,
                        engine,
                        settings.Speech.MinimumConfidence,
                        settings.Speech.LanguageMode,
                        promptTerms,
                        settings.General.SaveLastAudio ? _audioArchive?.Path : null),
                    cancellationToken);

                if (start.Success)
                {
                    _recognizer = recognizer;
                    if (recognizer is IAudioLevelSource levelSource)
                    {
                        _audioLevelSource = levelSource;
                        levelSource.AudioLevelChanged += OnAudioLevelChanged;
                    }

                    // The instruction starts recording after the selection was captured and restored.
                    _session.ListeningStartedAt = DateTimeOffset.UtcNow;
                    _logger.Info(
                        $"Selection edit listening with {start.Engine} ({language.Tag}) targeting {target.Describe()} "
                        + $"({_session.SelectedText.Length} selected characters via {capture.Method}).");
                    _machine.TransitionTo(DictationState.Listening, "Listening...");
                    return;
                }

                lastError = start.Error ?? new SpeechError(SpeechErrorCode.RecognitionFailed, "The speech engine could not start.");
            }
            catch (SpeechUnavailableException ex)
            {
                lastError = ex.Error;
            }
            catch (Exception ex)
            {
                lastError = new SpeechError(SpeechErrorCode.RecognitionFailed, ex.Message);
                _logger.Warn($"Speech engine {engine} threw while starting a selection edit.", ex);
            }
            finally
            {
                if (recognizer is not null && !ReferenceEquals(recognizer, _recognizer))
                {
                    Detach(recognizer);
                    await recognizer.DisposeAsync().ConfigureAwait(false);
                }
            }
        }

        Fail(lastError?.Message ?? "No speech recognition engine is available.");
    }

    private void PrepareForStart()
    {
        _machine.TransitionTo(DictationState.Initializing, "Starting...");
        _finalized.Clear();
        LastOutcome = null;
    }

    private async Task FinishAsync(CancellationToken cancellationToken)
    {
        var session = _session;
        if (session is null)
        {
            _machine.TryTransitionTo(DictationState.Ready);
            return;
        }

        _machine.TransitionTo(DictationState.Processing, "Processing...");
        session.StoppedAt = DateTimeOffset.UtcNow;

        var recognizer = _recognizer;
        _recognizer = null;

        var raw = string.Empty;
        if (recognizer is not null)
        {
            using var stopTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stopTimeout.CancelAfter(TimeSpan.FromSeconds(InstructionStopBudgetSeconds));
            try
            {
                raw = await recognizer.StopAsync(stopTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.Warn("The selection-edit recognizer did not stop in time; using accumulated text.");
            }
            catch (Exception ex)
            {
                _logger.Warn("Stopping the selection-edit recognizer failed; using accumulated text.", ex);
            }
            finally
            {
                Detach(recognizer);
                await recognizer.DisposeAsync().ConfigureAwait(false);
            }
        }

        lock (_sync)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                raw = _finalized.ToString();
            }
        }

        var instruction = TextNormalizer.Normalize(raw);
        session.Instruction = instruction;
        if (instruction.Length == 0)
        {
            Fail("No instruction was detected. The selection was not changed.");
            return;
        }

        _logger.Info($"Selection edit instruction recognized ({instruction.Length} characters).");
        await EnhanceAndReplaceAsync(session, instruction, cancellationToken).ConfigureAwait(false);
    }

    private async Task EnhanceAndReplaceAsync(
        SelectionEditSession session,
        string instruction,
        CancellationToken cancellationToken)
    {
        var result = await EnhanceAndReplaceCoreAsync(session, instruction, cancellationToken).ConfigureAwait(false);
        ApplyResult(session, result);
    }

    private async Task<SelectionEditResult> EnhanceAndReplaceCoreAsync(
        SelectionEditSession session,
        string instruction,
        CancellationToken cancellationToken)
    {
        var settings = _settingsService.Current;
        var profile = TextEnhancementProfiles.SelectionEdit;
        var providerId = settings.Ai.Provider.ProviderId;
        var modelId = settings.Ai.Provider.ModelId;
        var aiElapsedMs = 0L;
        string? requestText = null;
        string? responseText = null;
        string? aiError = null;
        var enhanced = false;

        session.ProfileId = profile.Id;

        if (!settings.Ai.Enabled)
        {
            aiError = "AI editing is disabled.";
        }
        else
        {
            try
            {
                var enhancer = await _enhancerFactory.CreateAsync(settings.Ai, cancellationToken).ConfigureAwait(false);
                if (enhancer is null)
                {
                    aiError = "AI editing is not configured.";
                }
                else if (!enhancer.Capabilities.SupportsSystemPrompt)
                {
                    // The offline mock provider only normalizes a <transcript> block and ignores
                    // system prompts. Pasting its output would paste the prompt itself.
                    aiError = $"{enhancer.DisplayName} cannot follow selection-edit instructions. Choose a provider that supports system prompts.";
                }
                else
                {
                    providerId = enhancer.ProviderId;
                    var request = PromptComposer.CreateSelectionEdit(
                        session.SelectedText,
                        instruction,
                        profile,
                        settings.Ai.MaxOutputTokens,
                        settings.Ai.Temperature,
                        session.Language,
                        settings.Ai.Vocabulary);
                    requestText = request.Text;
                    var timeout = TimeSpan.FromSeconds(Math.Clamp(settings.Ai.Provider.RequestTimeoutSeconds, 5, 120));

                    using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutSource.CancelAfter(timeout);

                    var stopwatch = Stopwatch.StartNew();
                    try
                    {
                        _logger.Info(
                            $"Editing the selection with {enhancer.ProviderId} "
                            + $"({session.SelectedText.Length} selected characters, instruction {instruction.Length} characters).");
                        var result = await enhancer.EnhanceAsync(request, timeoutSource.Token).ConfigureAwait(false);
                        stopwatch.Stop();
                        aiElapsedMs = stopwatch.ElapsedMilliseconds;
                        modelId = result.ModelId;
                        var edited = result.Text?.Trim() ?? string.Empty;
                        if (edited.Length == 0)
                        {
                            aiError = "The provider returned no text.";
                        }
                        else
                        {
                            responseText = edited;
                            session.EnhancementDuration = stopwatch.Elapsed;
                            enhanced = true;
                            _logger.Info($"Selection edit completed in {stopwatch.ElapsedMilliseconds} ms using {result.ModelId}.");
                        }
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        stopwatch.Stop();
                        aiElapsedMs = stopwatch.ElapsedMilliseconds;
                        aiError = $"Timed out after {timeout.TotalSeconds:0} s.";
                        _logger.Warn("Selection edit timed out.");
                    }
                }
            }
            catch (EnhancementException ex)
            {
                aiError = $"{ex.Code}: {ex.Message}";
                _logger.Warn($"Selection edit failed: {ex.Code} {ex.Message}");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                AppendJournal(session, providerId, modelId, requestText, responseText, "Cancelled", aiElapsedMs);
                throw;
            }
            catch (Exception ex)
            {
                aiError = $"{ex.GetType().Name}: {ex.Message}";
                _logger.Warn($"Selection edit failed: {ex.GetType().Name}", ex);
            }
        }

        session.ProviderId = providerId;
        session.ModelId = modelId;
        session.EnhancementUsed = enhanced;
        AppendJournal(session, providerId, modelId, requestText, responseText, aiError, aiElapsedMs);

        if (!enhanced || string.IsNullOrWhiteSpace(responseText))
        {
            var reason = string.IsNullOrWhiteSpace(aiError) ? "The edit could not be produced." : aiError;
            return SelectionEditResult.Failure($"The selection was not changed. {reason}");
        }

        session.FinalText = responseText;
        return await ReplaceSelectionCoreAsync(session, responseText, cancellationToken).ConfigureAwait(false);
    }

    private async Task<SelectionEditResult> ReplaceSelectionCoreAsync(
        SelectionEditSession session,
        string editedText,
        CancellationToken cancellationToken)
    {
        var target = session.Target;
        if (target is null)
        {
            return await CopyAndFailCoreAsync(
                session,
                editedText,
                "The original target window is unknown. Nothing was pasted.").ConfigureAwait(false);
        }

        // The user may have switched applications while the instruction was spoken or processed.
        // Never paste into a different window; leave the result on the clipboard instead.
        if (!_focus.Exists(target) || !_focus.IsForeground(target))
        {
            return await CopyAndFailCoreAsync(
                session,
                editedText,
                "The original window changed while VoiceFlow was editing. Nothing was pasted.").ConfigureAwait(false);
        }

        InjectionResult injection;
        try
        {
            injection = await _injector.InjectAsync(target, editedText, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("Replacing the selection threw.", ex);
            injection = InjectionResult.Failed(
                InjectionErrorCode.Unknown,
                "Replacing the selection failed unexpectedly.",
                false);
        }

        if (injection.Inserted)
        {
            _logger.Info("Selection replaced in the original window.");
            return SelectionEditResult.Success(
                editedText,
                session.EnhancementUsed,
                session.EnhancementDuration);
        }

        var copied = injection.ClipboardFallbackUsed;
        if (!copied && _settingsService.Current.General.CopyOnFailure)
        {
            try
            {
                await _injector.CopyToClipboardAsync(editedText, CancellationToken.None).ConfigureAwait(false);
                copied = true;
            }
            catch (Exception ex)
            {
                _logger.Warn("The clipboard fallback for the selection edit failed.", ex);
            }
        }

        session.ClipboardFallbackUsed = copied;
        var message = injection.Message + (copied
            ? " The edited text is on your clipboard."
            : " The selection was not changed.");
        _logger.Warn($"Selection replacement failed: {injection.ErrorCode} {injection.Message}");
        return SelectionEditResult.Failure(
            message,
            copied,
            editedText,
            session.EnhancementUsed,
            session.EnhancementDuration);
    }

    private async Task<SelectionEditResult> CopyAndFailCoreAsync(
        SelectionEditSession session,
        string editedText,
        string message)
    {
        var copied = false;
        try
        {
            await _injector.CopyToClipboardAsync(editedText, CancellationToken.None).ConfigureAwait(false);
            copied = true;
        }
        catch (Exception ex)
        {
            _logger.Warn("Could not copy the edited text to the clipboard.", ex);
        }

        session.ClipboardFallbackUsed = copied;
        var fullMessage = message + (copied
            ? " The edited text is on your clipboard."
            : " The edited text could not be copied to the clipboard.");
        _logger.Warn(fullMessage);
        return SelectionEditResult.Failure(
            fullMessage,
            copied,
            editedText,
            session.EnhancementUsed,
            session.EnhancementDuration);
    }

    private void ApplyResult(SelectionEditSession session, SelectionEditResult result)
    {
        session.Error = result.Succeeded ? null : result.Message;
        session.FinalText = result.FinalText;
        session.EnhancementUsed = result.Enhanced;
        session.EnhancementDuration = result.EnhancementDuration;
        session.Warning = result.Warning;
        session.ClipboardFallbackUsed = result.CopiedToClipboard;

        if (result.Succeeded)
        {
            _machine.TransitionTo(DictationState.Completed, result.Message);
            RaiseOutcome(new SelectionEditOutcome(
                session,
                true,
                result.Replaced,
                result.CopiedToClipboard,
                result.Message));
            return;
        }

        _machine.TryTransitionTo(DictationState.Error, result.Message);
        RaiseOutcome(new SelectionEditOutcome(
            session,
            false,
            false,
            result.CopiedToClipboard,
            result.Message));
    }

    private void AppendJournal(
        SelectionEditSession session,
        string providerId,
        string modelId,
        string? requestText,
        string? responseText,
        string? error,
        long elapsedMilliseconds)
    {
        if (!_settingsService.Current.General.SaveTranscripts || _journal is null)
        {
            return;
        }

        var listeningStart = session.ListeningStartedAt ?? session.StartedAt;
        var stoppedAt = session.StoppedAt ?? DateTimeOffset.UtcNow;
        var audioSeconds = Math.Max(0, (stoppedAt - listeningStart).TotalSeconds);

        _journal.Append(new TranscriptEntry(
            DateTimeOffset.Now,
            session.Language.Tag,
            TextEnhancementProfiles.SelectionEditId,
            providerId,
            modelId,
            audioSeconds,
            elapsedMilliseconds,
            Applied: responseText is not null,
            RawText: session.SelectedText,
            RequestText: requestText,
            ResponseText: responseText,
            Error: error,
            Kind: TranscriptEntry.SelectionEditKind,
            App: session.Target?.ProcessName,
            Instruction: session.Instruction,
            RecognitionMode: SpeechVocabulary.ModeName(session.LanguageMode),
            PromptTerms: session.PromptTerms.Count == 0 ? null : string.Join(", ", session.PromptTerms)));
    }

    private void Complete(SelectionEditSession session, string message)
    {
        session.Error = null;
        _machine.TransitionTo(DictationState.Completed, message);
        RaiseOutcome(new SelectionEditOutcome(session, true, true, false, message));
    }

    private void Fail(string message)
    {
        var session = _session;
        if (session is not null)
        {
            session.Error = message;
        }

        _logger.Warn($"Selection edit failed: {message}");
        _machine.TryTransitionTo(DictationState.Error, message);
        RaiseOutcome(new SelectionEditOutcome(
            session ?? new SelectionEditSession(),
            false,
            false,
            false,
            message));
    }

    private void RaiseOutcome(SelectionEditOutcome outcome)
    {
        LastOutcome = outcome;
        SessionFinished?.Invoke(this, outcome);
    }

    private void OnStateMachineChanged(object? sender, DictationStateChangedEventArgs e) =>
        StateChanged?.Invoke(this, new SelectionEditStateChangedEventArgs(e.State, e.Message, _session));

    private void OnTextRecognized(object? sender, SpeechTextEventArgs e)
    {
        lock (_sync)
        {
            if (e.IsFinal && !string.IsNullOrWhiteSpace(e.Text))
            {
                if (_finalized.Length > 0)
                {
                    _finalized.Append(' ');
                }

                _finalized.Append(e.Text.Trim());
            }
        }
    }

    private void OnSpeechError(object? sender, SpeechErrorEventArgs e)
    {
        _logger.Warn($"Selection-edit speech engine reported {e.Error.Code}: {e.Error.Message}");
        if (e.Error.Code is SpeechErrorCode.MicrophoneUnavailable
            or SpeechErrorCode.MicrophoneAccessDenied
            or SpeechErrorCode.PrivacyPolicyNotAccepted
            or SpeechErrorCode.NotSupported
            or SpeechErrorCode.RecognitionFailed)
        {
            if (_machine.State is DictationState.Listening)
            {
                _ = Task.Run(async () =>
                {
                    if (await _gate.WaitAsync(0).ConfigureAwait(false))
                    {
                        try
                        {
                            await CleanupRecognizerAsync().ConfigureAwait(false);
                            Fail(e.Error.Message + " The selection was not changed.");
                        }
                        finally
                        {
                            _gate.Release();
                        }
                    }
                });
            }
        }
    }

    private async Task CleanupRecognizerAsync(CancellationToken cancellationToken = default)
    {
        var recognizer = _recognizer;
        _recognizer = null;
        if (recognizer is null)
        {
            return;
        }

        Detach(recognizer);
        try
        {
            await recognizer.CancelAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Cancellation is best effort.
        }

        try
        {
            await recognizer.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // Disposal is best effort.
        }
    }

    private void Detach(ISpeechRecognizer recognizer)
    {
        recognizer.TextRecognized -= OnTextRecognized;
        recognizer.ErrorOccurred -= OnSpeechError;

        if (_audioLevelSource is not null && ReferenceEquals(_audioLevelSource, recognizer))
        {
            _audioLevelSource.AudioLevelChanged -= OnAudioLevelChanged;
            _audioLevelSource = null;
        }
    }

    private void OnAudioLevelChanged(object? sender, float level) =>
        AudioLevelChanged?.Invoke(this, Math.Clamp(level, 0f, 1f));
}

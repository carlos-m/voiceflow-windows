using System.Diagnostics;
using System.Text;
using VoiceFlow.Core.Abstractions;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Core.Settings;
using VoiceFlow.Core.Speech;
using VoiceFlow.Core.Text;

namespace VoiceFlow.Core.Pipeline;

public sealed class PartialTranscriptEventArgs(string liveText) : EventArgs
{
    public string LiveText { get; } = liveText;
}

/// <summary>
/// Orchestrates one dictation interaction: target capture, speech, optional AI correction and
/// insertion. Speech runs in stage 1 and is fully independent of AI availability. The raw
/// transcription is always kept and is inserted verbatim whenever correction is unavailable.
/// </summary>
public sealed class DictationController : IAsyncDisposable
{
    private readonly ISpeechRecognizerFactory _recognizerFactory;
    private readonly ITextEnhancerFactory _enhancerFactory;
    private readonly ITextInjector _injector;
    private readonly ITargetWindowProvider _targetProvider;
    private readonly ISettingsService _settingsService;
    private readonly IAppLogger _logger;
    private readonly TranscriptJournal? _journal;
    private readonly LastAudioArchive? _audioArchive;

    private readonly DictationStateMachine _machine = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private readonly StringBuilder _finalized = new();

    private ISpeechRecognizer? _recognizer;
    private IAudioLevelSource? _audioLevelSource;
    private DictationSession? _session;
    private bool _disposed;

    public DictationController(
        ISpeechRecognizerFactory recognizerFactory,
        ITextEnhancerFactory enhancerFactory,
        ITextInjector injector,
        ITargetWindowProvider targetProvider,
        ISettingsService settingsService,
        IAppLogger? logger = null,
        TranscriptJournal? journal = null,
        LastAudioArchive? audioArchive = null)
    {
        _recognizerFactory = recognizerFactory ?? throw new ArgumentNullException(nameof(recognizerFactory));
        _enhancerFactory = enhancerFactory ?? throw new ArgumentNullException(nameof(enhancerFactory));
        _injector = injector ?? throw new ArgumentNullException(nameof(injector));
        _targetProvider = targetProvider ?? throw new ArgumentNullException(nameof(targetProvider));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _logger = logger ?? NullAppLogger.Instance;
        _journal = journal;
        _audioArchive = audioArchive;

        _machine.Changed += OnStateMachineChanged;
    }

    public DictationState State => _machine.State;

    public DictationSession? CurrentSession => _session;

    public string? LastRawText { get; private set; }

    public string? LastFinalText { get; private set; }

    public DictationOutcome? LastOutcome { get; private set; }

    /// <summary>
    /// Optional smart-mode hook. After speech is recognized, it can turn the recording into a
    /// selection edit instead of dictation. Returning null means "continue as dictation"; a result
    /// means the recording was handled as an edit (success or failure) and must not be inserted.
    /// The recording itself always starts immediately, before this hook runs.
    /// </summary>
    public Func<DictationSession, string, CancellationToken, Task<SelectionEditResult?>>? SelectionEditHandler { get; set; }

    public bool IsBusy => _machine.State is DictationState.Initializing or DictationState.Listening
        or DictationState.Processing or DictationState.Inserting;

    public event EventHandler<DictationStateChangedEventArgs>? StateChanged;

    public event EventHandler<PartialTranscriptEventArgs>? PartialTranscriptChanged;

    public event EventHandler<DictationOutcome>? SessionFinished;

    /// <summary>Live 0..1 microphone level from the active recognizer, for the UI meter.</summary>
    public event EventHandler<float>? AudioLevelChanged;

    /// <summary>Single entry point for the global shortcut: start listening, or finish and insert.</summary>
    public async Task ToggleAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        if (!await _gate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            _logger.Info($"Shortcut ignored: pipeline busy in state {_machine.State}.");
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
                    await StopAndFinishAsync(cancellationToken).ConfigureAwait(false);
                    break;
                default:
                    _logger.Info($"Shortcut ignored in state {_machine.State}.");
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            _logger.Info("Dictation cancelled.");
            await CleanupRecognizerAsync().ConfigureAwait(false);
            _machine.TryTransitionTo(DictationState.Ready, "Cancelled");
        }
        catch (Exception ex)
        {
            _logger.Error("Unexpected dictation failure.", ex);
            await CleanupRecognizerAsync().ConfigureAwait(false);
            await FailAsync("VoiceFlow could not complete the dictation.", null).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Returns to Ready from Completed or Error. Safe to call from a UI timer.</summary>
    public void Reset()
    {
        if (_machine.State is DictationState.Completed or DictationState.Error)
        {
            _machine.TryTransitionTo(DictationState.Ready);
        }
    }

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

    private async Task StartAsync(CancellationToken cancellationToken)
    {
        var settings = _settingsService.Current;
        var language = SpeechLanguage.FromTag(settings.Speech.Language);
        var promptTerms = SpeechVocabulary.BuildPromptTerms(settings.Ai.Vocabulary);

        _machine.TransitionTo(DictationState.Initializing, "Starting...");
        _finalized.Clear();
        LastOutcome = null;

        var target = _targetProvider.CaptureForeground();
        if (target is null)
        {
            await FailAsync("No active application window was found to dictate into.", null).ConfigureAwait(false);
            return;
        }

        var session = new DictationSession
        {
            Target = target,
            Language = language,
            LanguageMode = settings.Speech.LanguageMode,
            PromptTerms = promptTerms,
            Engine = settings.Speech.Engine,
        };
        _session = session;

        var candidates = _recognizerFactory.GetCandidateEngines(settings.Speech.Engine);
        SpeechError? lastError = null;
        string? fallbackNotice = null;

        foreach (var engine in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ISpeechRecognizer? recognizer = null;
            try
            {
                recognizer = await _recognizerFactory.CreateAsync(engine, language, cancellationToken).ConfigureAwait(false);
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
                    cancellationToken).ConfigureAwait(false);

                if (start.Success)
                {
                    _recognizer = recognizer;
                    session.Engine = start.Engine;
                    session.Warning = fallbackNotice;

                    if (recognizer is IAudioLevelSource levelSource)
                    {
                        _audioLevelSource = levelSource;
                        levelSource.AudioLevelChanged += OnAudioLevelChanged;
                    }

                    _logger.Info(
                        $"Speech session started with {start.Engine} ({language.Tag}, "
                        + $"{SpeechVocabulary.ModeName(settings.Speech.LanguageMode)} mode, "
                        + $"{promptTerms.Count} decoder term(s)) targeting {target.Describe()}.");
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
                _logger.Warn($"Speech engine {engine} threw while starting.", ex);
            }
            finally
            {
                if (recognizer is not null && !ReferenceEquals(recognizer, _recognizer))
                {
                    Detach(recognizer);
                    await recognizer.DisposeAsync().ConfigureAwait(false);
                }
            }

            _logger.Warn($"Speech engine {engine} unavailable: {lastError}");
            if (candidates.Count > 1)
            {
                fallbackNotice = $"{Describe(engine)} is unavailable; using the built-in desktop recognizer.";
            }
        }

        await FailAsync(
            lastError?.Message ?? "No speech recognition engine is available.",
            lastError?.Guidance).ConfigureAwait(false);
    }

    private async Task StopAndFinishAsync(CancellationToken cancellationToken)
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
            // Whisper also transcribes during StopAsync, so it gets a generous budget.
            using var stopTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stopTimeout.CancelAfter(TimeSpan.FromSeconds(120));
            try
            {
                raw = await recognizer.StopAsync(stopTimeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.Warn("The recognizer did not stop within 120 seconds; using accumulated text.");
            }
            catch (Exception ex)
            {
                _logger.Warn("Stopping the recognizer failed; using accumulated text.", ex);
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

        raw = TextNormalizer.Normalize(raw);
        session.RawText = raw;
        LastRawText = raw;

        if (raw.Length == 0)
        {
            const string message = "No speech was detected. Check the microphone and try again. Nothing was inserted.";
            session.Error = message;
            await FailAsync(message, null).ConfigureAwait(false);
            return;
        }

        if (SelectionEditHandler is not null)
        {
            SelectionEditResult? selectionEdit = null;
            try
            {
                selectionEdit = await SelectionEditHandler(session, raw, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warn("The smart selection-edit handler failed.", ex);
                selectionEdit = SelectionEditResult.Failure(
                    "The selection could not be edited. The selection was not changed.");
            }

            if (selectionEdit is not null)
            {
                CompleteIntercepted(session, selectionEdit);
                return;
            }
        }

        // Commands are a dictation feature. The selection-edit path above only ever sees the raw
        // instruction, so a spoken instruction is never reinterpreted as formatting.
        var voiceCommands = VoiceCommandResult.None(raw);
        if (_settingsService.Current.General.VoiceCommandsEnabled)
        {
            voiceCommands = VoiceCommandProcessor.Process(raw, session.Language.Tag);
            session.FormattedText = voiceCommands.Text;
        }

        await EnhanceAndInsertAsync(session, raw, voiceCommands, cancellationToken).ConfigureAwait(false);
    }

    private void CompleteIntercepted(DictationSession session, SelectionEditResult result)
    {
        session.FinalText = result.FinalText;
        session.EnhancementUsed = result.Enhanced;
        session.EnhancementDuration = result.EnhancementDuration;
        session.Warning = result.Warning;

        if (!string.IsNullOrWhiteSpace(result.FinalText))
        {
            LastFinalText = result.FinalText;
        }

        if (result.Succeeded)
        {
            session.Error = null;
            _logger.Info("Smart shortcut finished as a selection edit.");
            _machine.TransitionTo(DictationState.Completed, result.Message);
            RaiseOutcome(new DictationOutcome(
                session,
                true,
                result.Replaced,
                result.CopiedToClipboard,
                result.Message));
            return;
        }

        session.Error = result.Message;
        _logger.Warn($"Smart shortcut selection edit failed: {result.Message}");
        _machine.TransitionTo(DictationState.Error, result.Message);
        RaiseOutcome(new DictationOutcome(
            session,
            false,
            false,
            result.CopiedToClipboard,
            result.Message));
    }

    private async Task EnhanceAndInsertAsync(
        DictationSession session,
        string rawText,
        VoiceCommandResult voiceCommands,
        CancellationToken cancellationToken)
    {
        var settings = _settingsService.Current;
        // Deterministic commands run before the model. If the whole transcript was a formatting
        // command, keep the raw text rather than inserting an empty string.
        var dictatedText = voiceCommands.Changed && !string.IsNullOrWhiteSpace(voiceCommands.Text)
            ? voiceCommands.Text
            : rawText;
        var finalText = dictatedText;
        var warning = session.Warning;
        var enhanced = false;
        var profileId = AppProfileResolver.Resolve(
            session.Target?.ProcessName,
            settings.Ai.ProfileId,
            settings.Ai.AppProfiles);
        var profile = TextEnhancementProfiles.Get(profileId);
        profileId = profile.Id;
        var providerId = settings.Ai.Provider.ProviderId;
        var modelId = settings.Ai.Provider.ModelId;
        var aiElapsedMs = 0L;
        string? aiError = null;
        string? requestText = null;
        string? responseText = null;

        if (settings.Ai.Enabled)
        {
            try
            {
                var enhancer = await _enhancerFactory.CreateAsync(settings.Ai, cancellationToken).ConfigureAwait(false);
                if (enhancer is null)
                {
                    aiError = "AI correction is not configured.";
                    warning = AppendWarning(warning, "AI correction is not configured; the raw transcription was used.");
                }
                else
                {
                    providerId = enhancer.ProviderId;
                    var request = PromptComposer.Create(
                        dictatedText,
                        profile,
                        settings.Ai.MaxOutputTokens,
                        settings.Ai.Temperature,
                        session.Language,
                        settings.Ai.Vocabulary,
                        voiceCommands.ListCommandDetected ? voiceCommands.ListStyle : null);
                    requestText = request.Text;
                    var timeout = TimeSpan.FromSeconds(Math.Clamp(settings.Ai.Provider.RequestTimeoutSeconds, 5, 120));

                    using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeoutSource.CancelAfter(timeout);

                    var stopwatch = Stopwatch.StartNew();
                    try
                    {
                        _logger.Info($"Enhancing transcript with {enhancer.ProviderId} ({rawText.Length} characters).");
                        var result = await enhancer.EnhanceAsync(request, timeoutSource.Token).ConfigureAwait(false);
                        stopwatch.Stop();
                        aiElapsedMs = stopwatch.ElapsedMilliseconds;
                        modelId = result.ModelId;

                        var cleaned = TextNormalizer.Normalize(result.Text);
                        if (cleaned.Length == 0)
                        {
                            aiError = "The provider returned no text.";
                            warning = AppendWarning(warning, "The AI provider returned no text; the raw transcription was used.");
                        }
                        else
                        {
                            finalText = cleaned;
                            responseText = cleaned;
                            enhanced = true;
                            session.EnhancementDuration = stopwatch.Elapsed;
                            _logger.Info($"Enhancement completed in {stopwatch.ElapsedMilliseconds} ms using {result.ModelId}.");
                        }
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        aiElapsedMs = stopwatch.ElapsedMilliseconds;
                        aiError = $"Timed out after {timeout.TotalSeconds:0} s.";
                        warning = AppendWarning(warning, $"AI correction timed out after {timeout.TotalSeconds:0} s; the raw transcription was used.");
                        _logger.Warn("AI enhancement timed out.");
                    }
                }
            }
            catch (EnhancementException ex)
            {
                aiError = $"{ex.Code}: {ex.Message}";
                warning = AppendWarning(warning, $"AI correction failed ({ex.Code}); the raw transcription was used.");
                _logger.Warn($"AI enhancement failed: {ex.Code} {ex.Message}");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                aiError = $"{ex.GetType().Name}: {ex.Message}";
                warning = AppendWarning(warning, "AI correction failed; the raw transcription was used.");
                _logger.Warn($"AI enhancement failed: {ex.GetType().Name}", ex);
            }
        }
        else
        {
            aiError = "AI correction is disabled.";
            warning = AppendWarning(warning, "AI correction is disabled; the raw transcription was used.");
        }

        if (voiceCommands.ListCommandDetected && !enhanced)
        {
            const string listNotice =
                "List commands need AI correction; the list request was kept as text. "
                + "Turn on AI correction in Settings > AI correction.";
            session.Notice ??= listNotice;
            if (warning is null || !warning.Contains("List commands need AI", StringComparison.Ordinal))
            {
                warning = AppendWarning(warning, listNotice);
            }
        }

        session.FinalText = finalText;
        session.EnhancementUsed = enhanced;
        session.Warning = warning;
        LastFinalText = finalText;

        if (session.Warning is not null)
        {
            _logger.Info($"Session note: {session.Warning}");
        }

        if (settings.General.SaveTranscripts && _journal is not null)
        {
            var stoppedAt = session.StoppedAt ?? DateTimeOffset.UtcNow;
            _journal.Append(new TranscriptEntry(
                DateTimeOffset.Now,
                session.Language.Tag,
                profileId,
                providerId,
                modelId,
                Math.Max(0, (stoppedAt - session.StartedAt).TotalSeconds),
                aiElapsedMs,
                enhanced,
                rawText,
                requestText,
                responseText,
                aiError,
                App: session.Target?.ProcessName,
                RecognitionMode: SpeechVocabulary.ModeName(session.LanguageMode),
                PromptTerms: session.PromptTerms.Count == 0 ? null : string.Join(", ", session.PromptTerms),
                FormattedText: voiceCommands.Changed ? voiceCommands.Text : null));
        }

        if (!settings.General.AutoInsert)
        {
            var copied = false;
            try
            {
                await _injector.CopyToClipboardAsync(finalText, cancellationToken).ConfigureAwait(false);
                copied = true;
            }
            catch (Exception ex)
            {
                _logger.Warn("Could not copy the final text to the clipboard.", ex);
            }

            Complete(
                session,
                inserted: false,
                copied,
                copied
                    ? "Automatic insertion is off. The text is on your clipboard."
                    : "Automatic insertion is off and the clipboard could not be updated. The text is still available in the tray menu.");
            return;
        }

        if (session.Target is null)
        {
            session.Error = "The original target window is unknown.";
            await FailAsync("The original target window is unknown. VoiceFlow copied the text instead.", null, copyLastText: true).ConfigureAwait(false);
            return;
        }

        _machine.TransitionTo(DictationState.Inserting, "Inserting...");

        InjectionResult injection;
        try
        {
            injection = await _injector.InjectAsync(session.Target, finalText, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("Automatic insertion threw.", ex);
            injection = InjectionResult.Failed(InjectionErrorCode.Unknown, "Automatic insertion failed unexpectedly.", false);
        }

        if (injection.Inserted)
        {
            _logger.Info("Final text inserted into the original window.");
            Complete(session, inserted: true, copied: false, session.Warning is null ? "Inserted" : "Inserted (see session note)");
            return;
        }

        var copiedFallback = injection.ClipboardFallbackUsed;
        if (!copiedFallback && settings.General.CopyOnFailure)
        {
            try
            {
                await _injector.CopyToClipboardAsync(finalText, cancellationToken).ConfigureAwait(false);
                copiedFallback = true;
            }
            catch (Exception ex)
            {
                _logger.Warn("Clipboard fallback failed.", ex);
            }
        }

        session.ClipboardFallbackUsed = copiedFallback;
        var message = injection.Message +
            (copiedFallback
                ? " The text is on your clipboard."
                : " Use the tray menu to copy the text.");
        session.Error = message;
        _logger.Warn($"Insertion failed: {injection.ErrorCode} {injection.Message}");
        _machine.TransitionTo(DictationState.Error, message);
        RaiseOutcome(new DictationOutcome(session, false, false, copiedFallback, message));
    }

    private void Complete(DictationSession session, bool inserted, bool copied, string message)
    {
        session.Error = null;
        _machine.TransitionTo(DictationState.Completed, message);
        RaiseOutcome(new DictationOutcome(session, true, inserted, copied, message));
    }

    private async Task FailAsync(string message, string? guidance, bool copyLastText = false)
    {
        var session = _session;
        if (session is not null)
        {
            session.Error = message;
        }

        _logger.Warn($"Dictation failed: {message}" + (guidance is null ? string.Empty : $" ({guidance})"));
        _machine.TryTransitionTo(DictationState.Error, message);

        var final = session?.FinalText ?? LastFinalText;
        var copied = false;
        if (copyLastText && !string.IsNullOrWhiteSpace(final))
        {
            try
            {
                await _injector.CopyToClipboardAsync(final, CancellationToken.None).ConfigureAwait(false);
                copied = true;
            }
            catch
            {
                // Clipboard fallback is best effort.
            }
        }

        RaiseOutcome(new DictationOutcome(
            session ?? new DictationSession(),
            false,
            false,
            copied,
            message));
    }

    private void RaiseOutcome(DictationOutcome outcome)
    {
        LastOutcome = outcome;
        SessionFinished?.Invoke(this, outcome);
    }

    private void OnStateMachineChanged(object? sender, DictationStateChangedEventArgs e)
    {
        StateChanged?.Invoke(this, new DictationStateChangedEventArgs(e.State, e.Message, _session));
    }

    private void OnTextRecognized(object? sender, SpeechTextEventArgs e)
    {
        string live;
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

            live = _finalized.ToString();
            if (!e.IsFinal && !string.IsNullOrWhiteSpace(e.Text))
            {
                live = live.Length > 0 ? live + " " + e.Text.Trim() : e.Text.Trim();
            }
        }

        if (!string.IsNullOrWhiteSpace(live))
        {
            PartialTranscriptChanged?.Invoke(this, new PartialTranscriptEventArgs(live));
        }
    }

    private void OnSpeechError(object? sender, SpeechErrorEventArgs e)
    {
        _logger.Warn($"Speech engine reported {e.Error.Code}: {e.Error.Message}");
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
                            _machine.TryTransitionTo(DictationState.Error, e.Error.Message);
                            RaiseOutcome(new DictationOutcome(
                                _session ?? new DictationSession(),
                                false,
                                false,
                                false,
                                e.Error.Message));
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

    private static string? AppendWarning(string? existing, string warning) =>
        string.IsNullOrWhiteSpace(existing) ? warning : existing + " " + warning;

    private static string Describe(SpeechEngineKind engine) => engine switch
    {
        SpeechEngineKind.WhisperLocal => "Local Whisper",
        _ => "The selected speech engine",
    };
}

using System.Diagnostics;
using VoiceFlow.AI;
using VoiceFlow.App.UI;
using VoiceFlow.Core.Abstractions;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Input;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Core.Pipeline;
using VoiceFlow.Core.Selection;
using VoiceFlow.Core.Settings;
using VoiceFlow.Core.Speech;
using VoiceFlow.Speech;
using VoiceFlow.Windows;

namespace VoiceFlow.App;

/// <summary>
/// Composition root and tray shell. Owns the pipeline, the global shortcut, the floating indicator
/// and the settings window. There is no main window: VoiceFlow is a tray application by design.
/// </summary>
internal sealed class AppHost : ApplicationContext
{
    private readonly FileAppLogger _logger;
    private readonly JsonSettingsService _settingsService;
    private readonly WindowsCredentialStore _credentials;
    private readonly SpeechRecognizerFactory _speech;
    private readonly TextEnhancerFactory _enhancers;
    private readonly Win32TargetWindowProvider _targets;
    private readonly StaClipboardService _clipboard;
    private readonly Win32WindowFocusService _focus;
    private readonly SendInputKeystrokeSender _keystrokes;
    private readonly DictationController _controller;
    private readonly SelectionEditController _editController;
    private readonly ISelectionCaptureService _selectionCapture;
    private readonly GlobalHotkeyHook _hotkey;
    private readonly ListeningKeyHook _listeningKeys;
    private readonly SemaphoreSlim _smartGate = new(1, 1);
    private readonly object _probeSync = new();
    private readonly Control _dispatcher = new();
    private readonly System.Windows.Forms.Timer _resetTimer = new();
    private readonly System.Windows.Forms.Timer _gestureTimer = new() { Interval = 25 };

    private HotkeyGestureStateMachine _gestureMachine = new(HotkeyMode.Toggle);
    private readonly HotkeyGestureStateMachine _injectedGestureMachine = new(HotkeyMode.Toggle);
    private HotkeyMode _effectiveHotkeyMode = HotkeyMode.Toggle;
    private bool _stopWhenListening;
    private bool _cancelWhenListening;
    private bool _doubleTapLocked;
    private bool _hookFallbackWarned;

    private readonly NotifyIcon _tray;
    private readonly IndicatorForm _indicator;
    private readonly ToolStripMenuItem _statusItem;
    private readonly ToolStripMenuItem _toggleItem;
    private readonly ToolStripMenuItem _cancelItem;
    private readonly Icon _iconIdle;
    private readonly Icon _iconActive;

    private SettingsForm? _settingsForm;
    private string? _lastFinalText;
    private string? _lastRawText;
    private string? _recoveryText;
    private Task<SelectionCaptureResult>? _pendingSelectionProbe;
    private string? _probeSessionId;
    private bool _started;
    private bool _firstRun;

    public AppHost()
    {
        AppPaths.EnsureCreated();

        _logger = new FileAppLogger();
        _settingsService = new JsonSettingsService(logger: _logger);
        _credentials = new WindowsCredentialStore();
        _speech = new SpeechRecognizerFactory(_logger);
        _enhancers = new TextEnhancerFactory(
            target => ReadCredentialSafely(target),
            logger: _logger);
        _targets = new Win32TargetWindowProvider();
        _clipboard = new StaClipboardService(_logger);
        _focus = new Win32WindowFocusService(_logger);
        _keystrokes = new SendInputKeystrokeSender();
        _hotkey = new GlobalHotkeyHook(_logger);
        _listeningKeys = new ListeningKeyHook(_logger);

        var injector = new SettingsBoundInjector(_settingsService, _clipboard, _keystrokes, _focus, _logger);
        var journal = new TranscriptJournal(System.IO.Path.Combine(AppPaths.LogDirectory, "transcripts.log"));
        var audioArchive = new LastAudioArchive(AppPaths.LastAudioFile, _logger);
        _controller = new DictationController(
            _speech,
            _enhancers,
            injector,
            _targets,
            _settingsService,
            _logger,
            journal,
            audioArchive);

        _selectionCapture = new SelectionCaptureService(
            _clipboard,
            _keystrokes,
            _focus,
            new UiAutomationSelectionReader(_logger),
            logger: _logger);
        _editController = new SelectionEditController(
            _speech,
            _enhancers,
            injector,
            _targets,
            _selectionCapture,
            _focus,
            _settingsService,
            _logger,
            journal,
            audioArchive: audioArchive);

        _controller.StateChanged += OnControllerStateChanged;
        _controller.SessionFinished += OnSessionFinished;
        _controller.SelectionEditHandler = TryHandleSelectionEditAsync;

        _iconIdle = VoiceFlowIcons.CreateTrayIcon(listening: false);
        _iconActive = VoiceFlowIcons.CreateTrayIcon(listening: true);

        _indicator = new IndicatorForm();
        _indicator.RecoveryRequested += (_, _) => CopyRecoveryText();
        _controller.AudioLevelChanged += (_, level) => RunOnUi(() => _indicator.SetAudioLevel(level));

        _statusItem = new ToolStripMenuItem("VoiceFlow — Ready") { Enabled = false };
        _toggleItem = new ToolStripMenuItem("Start dictation or edit selection");
        _cancelItem = new ToolStripMenuItem("Cancel") { Visible = false };

        _tray = new NotifyIcon
        {
            Icon = _iconIdle,
            Text = "VoiceFlow — Ready",
            Visible = true,
            ContextMenuStrip = BuildMenu(),
        };
        // Left click opens Settings; right click keeps the native NotifyIcon context menu.
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                ShowSettings();
            }
        };

        _resetTimer.Tick += (_, _) =>
        {
            _resetTimer.Stop();
            _controller.Reset();
        };

        _gestureTimer.Tick += (_, _) =>
            ProcessGestureActions(_gestureMachine.Tick(Environment.TickCount64));

        // Force the dispatcher handle so cross-thread BeginInvoke is valid before Application.Run.
        _ = _dispatcher.Handle;

        _hotkey.KeyDownReceived += (_, e) => OnHotkeyKeyDown(e);
        _hotkey.KeyUpReceived += (_, e) => OnHotkeyKeyUp(e);
        _listeningKeys.Pressed += OnListeningKey;
    }

    public void Start()
    {
        if (_started)
        {
            return;
        }

        _started = true;
        _ = InitializeAsync();
    }

    private async Task InitializeAsync()
    {
        try
        {
            _firstRun = !File.Exists(AppPaths.SettingsFile);
            await _settingsService.LoadAsync().ConfigureAwait(true);
            _logger.Enabled = _settingsService.Current.General.EnableDiagnosticLogging;
            _logger.Info($"VoiceFlow {typeof(AppHost).Assembly.GetName().Version} starting on Windows {Environment.OSVersion.Version}.");

            if (_firstRun)
            {
                // Persist defaults so the welcome balloon is shown exactly once.
                await _settingsService.SaveAsync(_settingsService.Current).ConfigureAwait(true);
            }

            RegisterConfiguredHotkeys(showBalloonOnFailure: true);

            var hasModel = WhisperModelLocator.FindModel() is not null;

            if (!_settingsService.Current.General.StartMinimized)
            {
                ShowSettings();
            }

            if (!hasModel)
            {
                ShowBalloon(
                    "VoiceFlow: speech model required",
                    "Open Settings > Speech and download the Whisper model (about 181 MB) before dictating. Everything still runs on this machine.",
                    ToolTipIcon.Warning);
            }
            else if (_firstRun)
            {
                ShowBalloon(
                    "VoiceFlow is running",
                    $"Press {HotkeyFormat.Format(HotkeyFormat.Parse(_settingsService.Current.General.Hotkey))} to start. With text selected, what you say edits that text; with no selection, VoiceFlow dictates. Right-click the tray icon to configure the shortcut, languages and AI.",
                    ToolTipIcon.Info);
            }

            _ = ProbeSpeechAsync();
            if (hasModel)
            {
                _ = WarmUpWhisperAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.Error("VoiceFlow failed to initialize.", ex);
            ShowBalloon("VoiceFlow could not start", ex.Message, ToolTipIcon.Error);
        }
    }

    private async Task WarmUpWhisperAsync()
    {
        try
        {
            // Let the tray and settings settle first; the warm-up is not on the startup path.
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

            var model = WhisperModelLocator.FindModel();
            if (model is null)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var stopwatch = Stopwatch.StartNew();
            var speech = _settingsService.Current.Speech;
            var terms = SpeechVocabulary.BuildPromptTerms(_settingsService.Current.Ai.Vocabulary);
            await WhisperTranscriber.WarmUpAsync(
                model,
                speech.Language,
                speech.LanguageMode,
                terms,
                _logger,
                timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();
            _logger.Info($"Whisper warm-up finished in {stopwatch.ElapsedMilliseconds} ms using {WhisperTranscriber.LoadedRuntime}.");
        }
        catch (OperationCanceledException)
        {
            _logger.Warn("Whisper warm-up timed out.");
        }
        catch (Exception ex)
        {
            _logger.Warn("Whisper warm-up failed.", ex);
        }
    }

    private async Task ProbeSpeechAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var report = await _speech.GetAvailabilityAsync(timeout.Token).ConfigureAwait(false);
            foreach (var engine in report.Engines)
            {
                _logger.Info(
                    $"Speech engine {engine.Engine}: available={engine.Available}, languages=[{string.Join(", ", engine.Languages)}]. {engine.Detail}");
            }

            _logger.Info($"Microphone: {report.MicrophoneDetail}");
        }
        catch (Exception ex)
        {
            _logger.Warn("Speech availability probe failed.", ex);
        }
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            RenderMode = ToolStripRenderMode.System,
        };

        _toggleItem.Click += (_, _) => _ = ToggleAsync();
        _cancelItem.Click += (_, _) => _ = CancelActiveAsync();

        var copyFinal = new ToolStripMenuItem("Copy last corrected text");
        copyFinal.Click += (_, _) => CopyLast(final: true);

        var copyRaw = new ToolStripMenuItem("Copy last raw transcription");
        copyRaw.Click += (_, _) => CopyLast(final: false);

        var settings = new ToolStripMenuItem("Settings...");
        settings.Click += (_, _) => ShowSettings();

        var logs = new ToolStripMenuItem("Open log folder");
        logs.Click += (_, _) => OpenFolder(AppPaths.LogDirectory);

        var exit = new ToolStripMenuItem("Exit VoiceFlow");
        exit.Click += (_, _) => ExitThread();

        menu.Items.Add(_statusItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_toggleItem);
        menu.Items.Add(_cancelItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(copyFinal);
        menu.Items.Add(copyRaw);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(settings);
        menu.Items.Add(logs);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exit);

        menu.Opening += (_, _) =>
        {
            var hasFinal = !string.IsNullOrWhiteSpace(_lastFinalText);
            var hasRaw = !string.IsNullOrWhiteSpace(_lastRawText);
            copyFinal.Enabled = hasFinal;
            copyRaw.Enabled = hasRaw;
            _toggleItem.Enabled = !IsStartingOrProcessing();
        };

        return menu;
    }

    /// <summary>
    /// The single smart shortcut. Recording starts immediately; the selection is checked in
    /// parallel and the mode is chosen when the user stops. This removes the previous wait before
    /// the microphone opened.
    /// </summary>
    private async Task ToggleAsync()
    {
        // The same shortcut stops the active session. The gate prevents a second start from racing
        // while the previous smart session is still being prepared.
        if (!await _smartGate.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            if (_controller.State == DictationState.Listening)
            {
                await _controller.ToggleAsync().ConfigureAwait(false);
                return;
            }

            if (IsStartingOrProcessing())
            {
                return;
            }

            ResetSelectionProbe();
            await _controller.ToggleAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Error("The smart shortcut failed unexpectedly.", ex);
            ShowBalloon("VoiceFlow error", ex.Message, ToolTipIcon.Error);
        }
        finally
        {
            _smartGate.Release();
        }
    }

    private bool IsStartingOrProcessing() =>
        _controller.State is DictationState.Initializing or DictationState.Processing or DictationState.Inserting;

    /// <summary>
    /// Entry point for the low-level keyboard hook. The hook already verified the exact gesture and
    /// suppressed auto-repeat, so this only has to advance the pure state machine.
    /// </summary>
    private void OnHotkeyKeyDown(GlobalHotkeyKeyEventArgs e)
    {
        if (_hotkey.UsingRegisterHotKeyFallback)
        {
            // RegisterHotKey only reports the press: keep the old toggle behaviour.
            _ = ToggleAsync();
            return;
        }

        if (e.Injected)
        {
            // Mouse buttons and macro tools emulate a shortcut with an injected tap, not a real
            // press/release pair. Treat them as the old Toggle press so one mouse click still
            // starts and the next stops, whatever the physical keyboard mode is.
            ProcessInjectedGestureActions(_injectedGestureMachine.KeyDown(e.TimestampMs));
            return;
        }

        ProcessGestureActions(_gestureMachine.KeyDown(e.TimestampMs));
    }

    private void OnHotkeyKeyUp(GlobalHotkeyKeyEventArgs e)
    {
        if (_hotkey.UsingRegisterHotKeyFallback)
        {
            return;
        }

        if (e.Injected)
        {
            _injectedGestureMachine.KeyUp(e.TimestampMs);
            return;
        }

        ProcessGestureActions(_gestureMachine.KeyUp(e.TimestampMs));
    }

    private void ProcessGestureActions(IReadOnlyList<HotkeyGestureAction> actions)
    {
        ProcessActionList(actions);

        if (_gestureMachine.IsWaitingForDoubleTap)
        {
            _gestureTimer.Start();
        }
        else
        {
            _gestureTimer.Stop();
        }
    }

    private void ProcessInjectedGestureActions(IReadOnlyList<HotkeyGestureAction> actions)
    {
        // The injected machine is Toggle: it never waits for a double tap. A mouse click is an
        // explicit action, so abandon any half-finished physical tap that could cancel it later.
        if (_gestureMachine.IsWaitingForDoubleTap)
        {
            _gestureMachine.Reset();
            _gestureTimer.Stop();
        }

        ProcessActionList(actions);
    }

    private void ProcessActionList(IReadOnlyList<HotkeyGestureAction> actions)
    {
        if (actions.Count == 2
            && actions[0] == HotkeyGestureAction.Cancel
            && actions[1] == HotkeyGestureAction.Start)
        {
            // The stale short tap must finish cancelling before the new hold starts, otherwise the
            // new start sees the old session still listening and refuses.
            _doubleTapLocked = false;
            _ = RestartDictationAsync();
            return;
        }

        foreach (var action in actions)
        {
            switch (action)
            {
                case HotkeyGestureAction.Start:
                    _doubleTapLocked = false;
                    _ = StartDictationAsync();
                    break;

                case HotkeyGestureAction.Stop:
                    _doubleTapLocked = false;
                    _ = StopDictationAsync();
                    break;

                case HotkeyGestureAction.Lock:
                    _doubleTapLocked = true;
                    _logger.Info("Double tap: dictation stays listening until the next shortcut press.");
                    break;

                case HotkeyGestureAction.Cancel:
                    _doubleTapLocked = false;
                    _ = CancelDictationAsync();
                    break;
            }
        }
    }

    /// <summary>Starts a dictation session from the hook without toggling an active one.</summary>
    private async Task StartDictationAsync()
    {
        if (!await _smartGate.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            if (_controller.State is not (DictationState.Ready or DictationState.Completed or DictationState.Error))
            {
                return;
            }

            ResetSelectionProbe();
            await _controller.ToggleAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Error("Starting dictation from the shortcut failed.", ex);
            ShowBalloon("VoiceFlow error", ex.Message, ToolTipIcon.Error);
        }
        finally
        {
            _smartGate.Release();
        }
    }

    /// <summary>
    /// Stops the active session. If the press was released while the recognizer is still starting,
    /// the stop is deferred until the pipeline reaches Listening (requirement of push-to-talk).
    /// </summary>
    private async Task StopDictationAsync()
    {
        if (_controller.State == DictationState.Initializing)
        {
            _stopWhenListening = true;
            _logger.Info("Release while initializing: dictation will stop as soon as it is listening.");
            return;
        }

        if (_controller.State != DictationState.Listening)
        {
            return;
        }

        await _smartGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_controller.State == DictationState.Listening)
            {
                await _controller.ToggleAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Stopping dictation from the shortcut failed.", ex);
            ShowBalloon("VoiceFlow error", ex.Message, ToolTipIcon.Error);
        }
        finally
        {
            _smartGate.Release();
        }
    }

    /// <summary>Discards a short tap (or an explicit cancel) without transcribing or inserting.</summary>
    private async Task CancelDictationAsync()
    {
        if (_controller.State == DictationState.Initializing)
        {
            _cancelWhenListening = true;
            return;
        }

        if (_controller.State != DictationState.Listening)
        {
            return;
        }

        await _smartGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_controller.State == DictationState.Listening)
            {
                await _controller.CancelAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _smartGate.Release();
        }
    }

    private async Task RestartDictationAsync()
    {
        await CancelDictationAsync().ConfigureAwait(false);
        await StartDictationAsync().ConfigureAwait(false);
    }

    private void ResetGestureState()
    {
        _gestureTimer.Stop();
        _gestureMachine.Reset();
        _injectedGestureMachine.Reset();
        _doubleTapLocked = false;
        _stopWhenListening = false;
        _cancelWhenListening = false;
    }

    private async Task CancelActiveAsync()
    {
        await _controller.CancelAsync().ConfigureAwait(false);
        RunOnUi(ResetGestureState);
    }

    private void ResetSelectionProbe()
    {
        lock (_probeSync)
        {
            _pendingSelectionProbe = null;
            _probeSessionId = null;
        }
    }

    private void StartSelectionProbe(DictationSession session)
    {
        var target = session.Target;
        if (target is null)
        {
            return;
        }

        Task<SelectionCaptureResult> probe;
        lock (_probeSync)
        {
            if (string.Equals(_probeSessionId, session.Id, StringComparison.Ordinal))
            {
                return;
            }

            _probeSessionId = session.Id;
            probe = _selectionCapture.CaptureAsync(
                target,
                TimeSpan.FromMilliseconds(2000),
                CancellationToken.None);
            _pendingSelectionProbe = probe;
        }

        _logger.Info(
            $"Smart mode: recording started; checking the selection in parallel on {target.ProcessName}.");
        _ = probe.ContinueWith(
            task =>
            {
                if (task.IsFaulted)
                {
                    _logger.Warn("The parallel selection probe failed.", task.Exception);
                    return;
                }

                if (task.Status == TaskStatus.RanToCompletion && task.Result.HasSelection)
                {
                    // Show the privacy notice while the user is still speaking, before the AI call.
                    RunOnUi(() => _ = ShowSelectionEditNoticeOnceAsync());
                }
            },
            TaskScheduler.Default);
    }

    private async Task<SelectionEditResult?> TryHandleSelectionEditAsync(
        DictationSession session,
        string instruction,
        CancellationToken cancellationToken)
    {
        var target = session.Target;
        if (target is null)
        {
            return SelectionEditResult.Failure(
                "The original target window is unknown. The selection was not changed.");
        }

        Task<SelectionCaptureResult>? probe;
        lock (_probeSync)
        {
            probe = _pendingSelectionProbe;
        }

        if (probe is null)
        {
            _logger.Info("No parallel selection probe was available; checking now.");
            probe = _selectionCapture.CaptureAsync(
                target,
                TimeSpan.FromMilliseconds(1200),
                cancellationToken);
        }

        SelectionCaptureResult capture;
        try
        {
            capture = await probe.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Warn("The smart selection probe failed.", ex);
            return SelectionEditResult.Failure(
                "VoiceFlow could not check whether text is selected. Nothing was inserted; the raw transcription is available from the tray menu.");
        }

        if (capture.IsFailure)
        {
            // The parallel probe often fails while another app is holding the clipboard. The user
            // has been speaking for seconds by now, so a retry at stop usually succeeds and keeps
            // ordinary dictation working instead of refusing the session.
            _logger.Info("Selection probe failed at start; retrying once at stop.");
            try
            {
                capture = await _selectionCapture
                    .CaptureAsync(target, TimeSpan.FromMilliseconds(2500), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warn("The selection probe retry at stop failed.", ex);
            }
        }

        var decision = VoiceCommandRouter.Decide(capture, _settingsService.Current.Ai.Enabled);
        if (capture.IsFailure && decision.Mode == VoiceCommandMode.Dictation)
        {
            _logger.Warn(
                "The selection could not be checked; dictating instead. "
                + (capture.Message ?? "No details."));
        }
        _logger.Info(
            $"Smart mode at stop: {decision.Mode} ({capture.Status} via {capture.Method} "
            + $"in {capture.Duration.TotalMilliseconds:0} ms).");

        switch (decision.Mode)
        {
            case VoiceCommandMode.SelectionEdit:
                var audioDuration = (session.StoppedAt ?? DateTimeOffset.UtcNow) - session.StartedAt;
                return await _editController
                    .ProcessInstructionAsync(
                        target,
                        capture,
                        instruction,
                        session.Language,
                        audioDuration,
                        cancellationToken)
                    .ConfigureAwait(false);

            case VoiceCommandMode.Unavailable:
                return SelectionEditResult.Failure(
                    decision.Message ?? "VoiceFlow could not choose between dictation and editing.");

            default:
                return null;
        }
    }

    /// <summary>
    /// The first time voice editing runs with AI enabled, explain that only the selected text is
    /// sent to the configured provider. The notice is persisted so it is shown exactly once.
    /// </summary>
    private async Task ShowSelectionEditNoticeOnceAsync()
    {
        var settings = _settingsService.Current;
        if (settings.General.SelectionEditNoticeShown || !settings.Ai.Enabled)
        {
            return;
        }

        settings.General.SelectionEditNoticeShown = true;
        ShowBalloon(
            "VoiceFlow — voice editing",
            "Voice editing sends only the selected text to the AI provider configured in Settings > AI correction. Microphone audio never leaves this PC.",
            ToolTipIcon.Info);

        try
        {
            await _settingsService.SaveAsync(settings).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Warn("Could not persist the selection-edit notice flag.", ex);
        }
    }

    private void OnControllerStateChanged(object? sender, DictationStateChangedEventArgs e)
    {
        RunOnUi(() =>
        {
            var label = DescribeState(e.State);
            _statusItem.Text = $"VoiceFlow — {label}";
            _tray.Text = Truncate($"VoiceFlow — {label}", 63);
            _tray.Icon = e.State == DictationState.Listening ? _iconActive : _iconIdle;

            _toggleItem.Text = e.State == DictationState.Listening
                ? _doubleTapLocked ? "Stop and apply (hands-free)" : "Stop and apply"
                : "Start dictation or edit selection";
            _toggleItem.Enabled = !IsStartingOrProcessing();
            _cancelItem.Visible = e.State == DictationState.Listening;
            UpdateListeningKeyHook();

            if (e.State == DictationState.Listening && e.Session is not null)
            {
                StartSelectionProbe(e.Session);

                if (_stopWhenListening)
                {
                    _stopWhenListening = false;
                    _cancelWhenListening = false;
                    _logger.Info("The deferred release is applied now that the session is listening.");
                    _ = StopDictationAsync();
                }
                else if (_cancelWhenListening)
                {
                    _cancelWhenListening = false;
                    _logger.Info("The deferred cancel is applied now that the session is listening.");
                    _ = CancelDictationAsync();
                }
            }

            if (e.State is DictationState.Completed or DictationState.Error)
            {
                // The session ended (possibly through Enter, Space or the tray): forget any
                // in-flight gesture so the next press starts cleanly.
                ResetGestureState();
            }

            if (e.State is DictationState.Completed or DictationState.Error)
            {
                _resetTimer.Interval = e.State == DictationState.Error ? 9000 : 2200;
                _resetTimer.Start();
            }
            else
            {
                _resetTimer.Stop();
            }

            if (_settingsService.Current.General.ShowFloatingIndicator)
            {
                var recovery = e.State == DictationState.Error
                    ? _controller.LastFinalText ?? _controller.LastRawText
                    : null;
                if (e.State == DictationState.Error)
                {
                    _recoveryText = recovery;
                }

                _indicator.ShowState(
                    e.State,
                    DescribeIndicatorMessage(e.State, e.Message),
                    recovery,
                    e.Session?.Target?.Handle ?? 0);
            }
            else
            {
                _indicator.HideIndicator();
            }
        });
    }

    private void OnListeningKey(object? sender, ListeningKeyAction action)
    {
        _ = action == ListeningKeyAction.Cancel ? CancelActiveAsync() : ToggleAsync();
    }

    private void UpdateListeningKeyHook()
    {
        if (_controller.State == DictationState.Listening)
        {
            _listeningKeys.Start();
        }
        else
        {
            _listeningKeys.Stop();
        }
    }

    private void OnSessionFinished(object? sender, DictationOutcome outcome)
    {
        RunOnUi(() =>
        {
            if (!string.IsNullOrWhiteSpace(outcome.Session.FinalText))
            {
                _lastFinalText = outcome.Session.FinalText;
            }

            if (!string.IsNullOrWhiteSpace(outcome.Session.RawText))
            {
                _lastRawText = outcome.Session.RawText;
            }

            if (!outcome.Succeeded)
            {
                var message = outcome.CopiedToClipboard
                    ? outcome.Message
                    : outcome.Message + " Use the tray menu to copy the text.";
                ShowBalloon("VoiceFlow", Truncate(message, 240), ToolTipIcon.Warning);
            }
            else if (outcome.CopiedToClipboard)
            {
                ShowBalloon("VoiceFlow", outcome.Message, ToolTipIcon.Info);
            }
            else if (!string.IsNullOrWhiteSpace(outcome.Session.Notice))
            {
                ShowBalloon("VoiceFlow", Truncate(outcome.Session.Notice, 240), ToolTipIcon.Info);
            }
        });
    }

    private void CopyRecoveryText()
    {
        var text = _recoveryText
            ?? _controller.LastFinalText
            ?? _controller.LastRawText
            ?? _lastFinalText
            ?? _lastRawText;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _ = CopyTextAsync(text, "Copied to clipboard");
    }

    private void CopyLast(bool final)
    {
        var text = final ? _lastFinalText : _lastRawText;
        if (string.IsNullOrWhiteSpace(text))
        {
            ShowBalloon("VoiceFlow", final ? "No corrected text is available yet." : "No raw transcription is available yet.", ToolTipIcon.Info);
            return;
        }

        _ = CopyTextAsync(text, final ? "Corrected text copied" : "Raw transcription copied");
    }

    private async Task CopyTextAsync(string text, string confirmation)
    {
        try
        {
            await _injectorCopy(text).ConfigureAwait(true);
            _indicator.ShowTransient(confirmation);
            ShowBalloon("VoiceFlow", confirmation, ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            _logger.Warn("Copying text to the clipboard failed.", ex);
            ShowBalloon("VoiceFlow", "The clipboard could not be updated.", ToolTipIcon.Error);
        }
    }

    private Task _injectorCopy(string text) =>
        new ClipboardTextInjector(_clipboard, _keystrokes, _focus, logger: _logger)
            .CopyToClipboardAsync(text, CancellationToken.None);

    private void RegisterConfiguredHotkeys(bool showBalloonOnFailure)
    {
        var general = _settingsService.Current.General;
        var gesture = HotkeyFormat.Parse(general.Hotkey);
        var result = _hotkey.Register(gesture);
        ConfigureGestureMachine(general);

        if (result.Success)
        {
            _logger.Info(result.Message);
            return;
        }

        _logger.Warn($"Dictation shortcut unavailable: {result.Message}");
        if (showBalloonOnFailure)
        {
            ShowBalloon(
                "VoiceFlow: shortcut unavailable",
                result.Message + " Open Settings to choose another shortcut, or use the tray menu to dictate.",
                ToolTipIcon.Warning);
        }
    }

    /// <summary>
    /// Builds the pure gesture machine from the saved settings. When the low-level hook could not
    /// be installed the effective mode is forced to Toggle, because RegisterHotKey has no release.
    /// </summary>
    private void ConfigureGestureMachine(GeneralSettings general)
    {
        ResetGestureState();
        _effectiveHotkeyMode = _hotkey.UsingRegisterHotKeyFallback ? HotkeyMode.Toggle : general.HotkeyMode;
        _gestureMachine = new HotkeyGestureStateMachine(
            _effectiveHotkeyMode,
            general.DoubleTapWindowMs,
            general.MinimumHoldMs);
        _logger.Info(
            $"Shortcut behaviour: {_effectiveHotkeyMode} "
            + $"(double tap {_gestureMachine.DoubleTapWindowMs} ms, minimum hold {_gestureMachine.MinimumHoldMs} ms).");

        if (_hotkey.UsingRegisterHotKeyFallback)
        {
            if (!_hookFallbackWarned)
            {
                _hookFallbackWarned = true;
                WarnHookFallback();
            }
        }
        else
        {
            _hookFallbackWarned = false;
        }
    }

    private void WarnHookFallback()
    {
        ShowBalloon(
            "VoiceFlow: push-to-talk unavailable",
            "Windows would not install the low-level keyboard hook (security software or policy can block it). "
            + "The shortcut works in Toggle mode: press to start, press again to stop. Check the log for the Win32 error.",
            ToolTipIcon.Warning);
    }

    private void ShowSettings()
    {
        if (_settingsForm is { IsDisposed: false })
        {
            if (_settingsForm.WindowState == FormWindowState.Minimized)
            {
                _settingsForm.WindowState = FormWindowState.Normal;
            }

            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SettingsForm(
            _settingsService,
            _credentials,
            _enhancers,
            _speech,
            _hotkey,
            _logger,
            OnSettingsApplied);
        _settingsForm.FormClosed += (_, _) => _settingsForm = null;
        _settingsForm.Show();
        _settingsForm.Activate();
    }

    private void OnSettingsApplied()
    {
        _logger.Enabled = _settingsService.Current.General.EnableDiagnosticLogging;
        var general = _settingsService.Current.General;
        var gesture = HotkeyFormat.Parse(general.Hotkey);

        // A settings save that only tested the AI provider (registerHotkey: false) can still carry a
        // new shortcut; keep the hook in sync with what is persisted.
        if (_hotkey.RegisteredGesture != gesture)
        {
            var registration = _hotkey.Register(gesture);
            if (!registration.Success)
            {
                _logger.Warn($"The saved shortcut could not be activated: {registration.Message}");
                ShowBalloon(
                    "VoiceFlow: shortcut unavailable",
                    registration.Message,
                    ToolTipIcon.Warning);
            }
        }

        ConfigureGestureMachine(general);

        RunOnUi(() =>
        {
            if (!_settingsService.Current.General.ShowFloatingIndicator)
            {
                _indicator.HideIndicator();
            }
            else if (_controller.State != DictationState.Ready)
            {
                _indicator.ShowState(_controller.State, DescribeState(_controller.State));
            }
        });
    }

    private string? ReadCredentialSafely(string target)
    {
        try
        {
            return _credentials.GetAsync(target).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.Warn($"Reading credential '{target}' failed.", ex);
            return null;
        }
    }

    private void ShowBalloon(string title, string message, ToolTipIcon icon)
    {
        try
        {
            _tray.ShowBalloonTip(4500, title, message, icon);
        }
        catch (Exception ex)
        {
            _logger.Debug($"Balloon notification failed: {ex.GetType().Name}");
        }
    }

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            _logger.Warn("Opening a folder failed.", ex);
        }
    }

    private void RunOnUi(Action action)
    {
        try
        {
            if (_dispatcher.InvokeRequired)
            {
                _dispatcher.BeginInvoke(action);
            }
            else
            {
                action();
            }
        }
        catch (Exception ex)
        {
            _logger.Debug($"UI dispatch failed: {ex.GetType().Name}");
        }
    }

    protected override void ExitThreadCore()
    {
        try
        {
            _resetTimer.Stop();
            _gestureTimer.Stop();
            _gestureTimer.Dispose();
            _listeningKeys.Dispose();
            _hotkey.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _indicator.Dispose();
            _iconIdle.Dispose();
            _iconActive.Dispose();
            _clipboard.Dispose();
            _enhancers.Dispose();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            _controller.DisposeAsync().AsTask().Wait(timeout.Token);
            _editController.DisposeAsync().AsTask().Wait(timeout.Token);
            _smartGate.Dispose();
            _logger.Info("VoiceFlow exited.");
        }
        catch
        {
            // Shutdown must not throw.
        }

        base.ExitThreadCore();
    }

    private static string DescribeState(DictationState state) => state switch
    {
        DictationState.Ready => "Ready",
        DictationState.Initializing => "Starting",
        DictationState.Listening => "Listening",
        DictationState.Processing => "Processing",
        DictationState.Inserting => "Inserting",
        DictationState.Completed => "Done",
        DictationState.Error => "Error",
        _ => state.ToString(),
    };

    /// <summary>The pill is small; long diagnostics belong in the balloon and the log.</summary>
    private static string DescribeIndicatorMessage(DictationState state, string? message)
    {
        if (state == DictationState.Completed)
        {
            return message?.Contains("Selection replaced", StringComparison.OrdinalIgnoreCase) == true
                ? "Replaced"
                : "Inserted";
        }

        if (state != DictationState.Error || string.IsNullOrWhiteSpace(message))
        {
            return message ?? DescribeState(state);
        }

        if (message.Contains("Selecciona texto", StringComparison.OrdinalIgnoreCase)
            || message.Contains("No text was selected", StringComparison.OrdinalIgnoreCase))
        {
            return "Select text first";
        }

        if (message.Contains("could not check", StringComparison.OrdinalIgnoreCase))
        {
            return "Selection error";
        }

        if (message.Contains("instruction", StringComparison.OrdinalIgnoreCase))
        {
            return "No instruction";
        }

        if (message.Contains("AI correction", StringComparison.OrdinalIgnoreCase)
            || message.Contains("AI editing", StringComparison.OrdinalIgnoreCase)
            || message.Contains("needs AI", StringComparison.OrdinalIgnoreCase))
        {
            return "AI unavailable";
        }

        if (message.Contains("No speech", StringComparison.OrdinalIgnoreCase)
            || message.Contains("recognized no speech", StringComparison.OrdinalIgnoreCase))
        {
            return "No speech detected";
        }

        if (message.Contains("original window", StringComparison.OrdinalIgnoreCase)
            || message.Contains("insertion failed", StringComparison.OrdinalIgnoreCase))
        {
            return "Insertion failed";
        }

        if (message.Contains("No active application", StringComparison.OrdinalIgnoreCase))
        {
            return "No target window";
        }

        if (message.Contains("microphone", StringComparison.OrdinalIgnoreCase))
        {
            return "No microphone";
        }

        if (message.Contains("model", StringComparison.OrdinalIgnoreCase))
        {
            return "Model not installed";
        }

        return "Something went wrong";
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..(max - 1)] + "…";

    /// <summary>Applies the user's insertion preferences at the moment text is inserted.</summary>
    private sealed class SettingsBoundInjector(
        ISettingsService settings,
        IClipboardService clipboard,
        IKeystrokeSender keystrokes,
        IWindowFocusService focus,
        IAppLogger logger) : ITextInjector
    {
        private ClipboardTextInjector Create()
        {
            var general = settings.Current.General;
            var options = new TextInjectorOptions
            {
                Mode = general.InsertionMode,
                RestoreClipboard = general.RestoreClipboard,
            };
            return new ClipboardTextInjector(clipboard, keystrokes, focus, options, logger: logger);
        }

        public Task<InjectionResult> InjectAsync(TargetWindow target, string text, CancellationToken cancellationToken) =>
            Create().InjectAsync(target, text, cancellationToken);

        public Task CopyToClipboardAsync(string text, CancellationToken cancellationToken) =>
            Create().CopyToClipboardAsync(text, cancellationToken);
    }
}

using System.Diagnostics;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Insertion;

namespace VoiceFlow.Core.Selection;

/// <summary>
/// Captures a selection without disturbing the target application. UI Automation is tried first
/// because it never touches the clipboard. When the control does not expose TextPattern (or returns
/// an empty range) VoiceFlow falls back to a synthetic Ctrl+Insert copy, reads the clipboard and
/// restores the previous contents. Ctrl+Insert is used instead of Ctrl+C so a terminal running a
/// process is never sent SIGINT.
/// </summary>
public sealed class SelectionCaptureService(
    IClipboardService clipboard,
    IKeystrokeSender keystrokes,
    IWindowFocusService focus,
    IUiAutomationSelectionReader? uiAutomation = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null,
    IAppLogger? logger = null) : ISelectionCaptureService
{
    private readonly IClipboardService _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    private readonly IKeystrokeSender _keystrokes = keystrokes ?? throw new ArgumentNullException(nameof(keystrokes));
    private readonly IWindowFocusService _focus = focus ?? throw new ArgumentNullException(nameof(focus));
    private readonly IUiAutomationSelectionReader? _uiAutomation = uiAutomation;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly IAppLogger _logger = logger ?? NullAppLogger.Instance;

    private static readonly TimeSpan UiAutomationBudget = TimeSpan.FromMilliseconds(800);
    private static readonly TimeSpan ClipboardPollInterval = TimeSpan.FromMilliseconds(40);
    private static readonly TimeSpan FocusSettleDelay = TimeSpan.FromMilliseconds(70);

    public async Task<SelectionCaptureResult> CaptureAsync(
        TargetWindow target,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);

        if (timeout < TimeSpan.FromMilliseconds(150))
        {
            timeout = TimeSpan.FromMilliseconds(150);
        }

        var stopwatch = Stopwatch.StartNew();

        var automation = await TryAutomationAsync(target, timeout, cancellationToken).ConfigureAwait(false);
        _logger.Info(
            $"UI Automation selection probe: supported={automation.Supported}, "
            + $"selected={automation.HasSelection}.");
        if (automation.HasSelection)
        {
            stopwatch.Stop();
            _logger.Info($"Selection captured with UI Automation ({automation.Text!.Length} characters).");
            return new SelectionCaptureResult(
                automation.Text.Trim(),
                SelectionCaptureMethod.UiAutomation,
                stopwatch.Elapsed);
        }

        if (automation.Supported)
        {
            // The control exposes TextPattern and reports no selection. This is authoritative and
            // lets the smart shortcut start dictation without touching the clipboard at all.
            stopwatch.Stop();
            _logger.Info("UI Automation reports no selection.");
            return new SelectionCaptureResult(
                string.Empty,
                SelectionCaptureMethod.UiAutomation,
                stopwatch.Elapsed,
                "No text was selected.",
                SelectionCaptureStatus.Empty);
        }

        var remaining = timeout - stopwatch.Elapsed;
        if (remaining < TimeSpan.FromMilliseconds(250))
        {
            remaining = TimeSpan.FromMilliseconds(250);
        }

        // Bound the clipboard path to the same budget. StaClipboardService already has an 8 s
        // safety timeout, but the selection capture must never make the shortcut feel stuck when a
        // clipboard manager is holding the clipboard open.
        using var captureTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        captureTimeout.CancelAfter(remaining);

        SelectionCaptureResult result;
        try
        {
            result = await CaptureWithClipboardAsync(target, remaining, captureTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.Warn("Selection capture timed out while the clipboard was busy.");
            result = SelectionCaptureResult.Failure(
                "The clipboard was busy, so VoiceFlow could not check the selection.",
                stopwatch.Elapsed);
        }

        stopwatch.Stop();
        return result with { Duration = stopwatch.Elapsed };
    }

    private async Task<UiAutomationSelectionResult> TryAutomationAsync(
        TargetWindow target,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (_uiAutomation is null)
        {
            return UiAutomationSelectionResult.Unsupported;
        }

        // UIA calls are synchronous and can block on a hung app. Real cross-process TextPattern
        // queries can take 600-800 ms on Windows; give them most of the budget and reserve the rest
        // for the Ctrl+Insert fallback.
        var budget = TimeSpan.FromMilliseconds(
            Math.Min(UiAutomationBudget.TotalMilliseconds, Math.Max(250, timeout.TotalMilliseconds - 300)));
        using var automationTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        automationTimeout.CancelAfter(budget);

        try
        {
            // WaitAsync bounds the whole UIA call even when the provider itself blocks: the
            // cancellation token alone cannot interrupt a synchronous COM call inside the reader.
            return await _uiAutomation
                .TryGetSelectedTextAsync(target, automationTimeout.Token)
                .WaitAsync(budget, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger.Debug("UI Automation selection lookup timed out; using the clipboard fallback.");
            return UiAutomationSelectionResult.Unsupported;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.Debug("UI Automation selection lookup timed out; using the clipboard fallback.");
            return UiAutomationSelectionResult.Unsupported;
        }
        catch (Exception ex)
        {
            _logger.Debug($"UI Automation selection lookup failed: {ex.GetType().Name}");
            return UiAutomationSelectionResult.Unsupported;
        }
    }

    private async Task<SelectionCaptureResult> CaptureWithClipboardAsync(
        TargetWindow target,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        IClipboardSnapshot? snapshot = null;
        var sentinel = "VoiceFlow-selection-" + Guid.NewGuid().ToString("N");
        var stopwatch = Stopwatch.StartNew();

        try
        {
            snapshot = await _clipboard.CaptureAsync(cancellationToken).ConfigureAwait(false);
            if (snapshot is null)
            {
                return SelectionCaptureResult.Failure(
                    "The clipboard could not be read, so VoiceFlow could not check the selection.",
                    stopwatch.Elapsed);
            }

            await _clipboard.SetTextAsync(sentinel, cancellationToken).ConfigureAwait(false);

            if (!_focus.IsForeground(target))
            {
                if (!_focus.TryActivate(target, out var error))
                {
                    _logger.Debug($"Could not focus the target for selection copy: {error}");
                    return SelectionCaptureResult.Failure(
                        "The target window lost focus before VoiceFlow could copy the selection.",
                        stopwatch.Elapsed);
                }

                await _delay(FocusSettleDelay, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                await _keystrokes.SendCopyAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Warn("Sending Ctrl+Insert for the selection failed.", ex);
                return SelectionCaptureResult.Failure(
                    "VoiceFlow could not copy the selection from this application.",
                    stopwatch.Elapsed);
            }

            string? text = null;
            while (stopwatch.Elapsed < timeout)
            {
                await _delay(ClipboardPollInterval, cancellationToken).ConfigureAwait(false);
                text = await _clipboard.GetTextAsync(cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(text)
                    && !string.Equals(text, sentinel, StringComparison.Ordinal))
                {
                    break;
                }

                text = null;
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                _logger.Info("No selection was copied within the capture budget.");
                return SelectionCaptureResult.None(
                    "No text was selected.",
                    stopwatch.Elapsed);
            }

            _logger.Info($"Selection captured with Ctrl+Insert ({text.Length} characters).");
            return new SelectionCaptureResult(
                text.Trim(),
                SelectionCaptureMethod.ClipboardCopy,
                stopwatch.Elapsed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warn("Selection capture through the clipboard failed.", ex);
            return SelectionCaptureResult.Failure(
                "The selection could not be captured.",
                stopwatch.Elapsed);
        }
        finally
        {
            if (snapshot is not null)
            {
                // Restore is best effort and must not turn a failed capture into a multi-second
                // hang when another application holds the clipboard open.
                using var restoreTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try
                {
                    await _clipboard.RestoreAsync(snapshot, restoreTimeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.Warn("The clipboard could not be restored after capturing the selection.", ex);
                }
                finally
                {
                    snapshot.Dispose();
                }
            }
        }
    }
}

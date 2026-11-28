using VoiceFlow.Core.Diagnostics;

namespace VoiceFlow.Core.Insertion;

/// <summary>
/// Reliable paste-based insertion with clipboard preservation and focus verification.
/// All Windows specifics are behind IClipboardService, IKeystrokeSender and IWindowFocusService.
/// </summary>
public sealed class ClipboardTextInjector(
    IClipboardService clipboard,
    IKeystrokeSender keystrokes,
    IWindowFocusService focus,
    TextInjectorOptions? options = null,
    Func<TimeSpan, CancellationToken, Task>? delay = null,
    IAppLogger? logger = null) : ITextInjector
{
    private readonly IClipboardService _clipboard = clipboard ?? throw new ArgumentNullException(nameof(clipboard));
    private readonly IKeystrokeSender _keystrokes = keystrokes ?? throw new ArgumentNullException(nameof(keystrokes));
    private readonly IWindowFocusService _focus = focus ?? throw new ArgumentNullException(nameof(focus));
    private readonly TextInjectorOptions _options = options ?? new TextInjectorOptions();
    private readonly Func<TimeSpan, CancellationToken, Task> _delay = delay ?? Task.Delay;
    private readonly IAppLogger _logger = logger ?? NullAppLogger.Instance;

    public async Task<InjectionResult> InjectAsync(TargetWindow target, string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return InjectionResult.Failed(InjectionErrorCode.EmptyText, "There is no text to insert.", false);
        }

        if (target.IsEmpty)
        {
            return InjectionResult.Failed(InjectionErrorCode.TargetUnavailable, "The target window is unknown.", false);
        }

        IClipboardSnapshot? snapshot = null;
        var textOnClipboard = false;

        try
        {
            if (_options.Mode == InsertionMode.Paste)
            {
                try
                {
                    snapshot = await _clipboard.CaptureAsync(cancellationToken).ConfigureAwait(false);
                    await _clipboard.SetTextAsync(text, cancellationToken).ConfigureAwait(false);
                    textOnClipboard = true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.Warn("Could not place text on the clipboard.", ex);
                    return InjectionResult.Failed(
                        InjectionErrorCode.ClipboardFailed,
                        "The clipboard could not be updated, so automatic paste was skipped.",
                        false);
                }
            }

            if (!_focus.Exists(target))
            {
                return InjectionResult.Failed(
                    InjectionErrorCode.TargetUnavailable,
                    "The original window is no longer available.",
                    textOnClipboard);
            }

            if (!_focus.TryActivate(target, out var focusError))
            {
                return InjectionResult.Failed(
                    InjectionErrorCode.FocusFailed,
                    focusError ?? "VoiceFlow could not restore focus to the original window.",
                    textOnClipboard);
            }

            await _delay(_options.FocusSettleDelay, cancellationToken).ConfigureAwait(false);

            if (!_focus.IsForeground(target))
            {
                return InjectionResult.Failed(
                    InjectionErrorCode.FocusFailed,
                    "The original window did not regain focus, so VoiceFlow did not paste.",
                    textOnClipboard);
            }

            try
            {
                if (_options.Mode == InsertionMode.Paste)
                {
                    await _keystrokes.SendPasteAsync(cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await _keystrokes.SendUnicodeTextAsync(text, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Warn("Sending the insertion keystrokes failed.", ex);
                return InjectionResult.Failed(
                    InjectionErrorCode.PasteFailed,
                    "The text could not be inserted into the target window.",
                    textOnClipboard);
            }

            await _delay(_options.PasteSettleDelay, cancellationToken).ConfigureAwait(false);

            var restored = false;
            if (snapshot is not null && _options.RestoreClipboard)
            {
                restored = await TryRestoreClipboardAsync(snapshot, cancellationToken).ConfigureAwait(false);
            }

            return InjectionResult.Success(restored || snapshot is null);
        }
        finally
        {
            snapshot?.Dispose();
        }
    }

    public async Task CopyToClipboardAsync(string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        await _clipboard.SetTextAsync(text, cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> TryRestoreClipboardAsync(IClipboardSnapshot snapshot, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < _options.ClipboardRestoreAttempts; attempt++)
        {
            try
            {
                await _clipboard.RestoreAsync(snapshot, cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Debug($"Clipboard restore attempt {attempt + 1} failed: {ex.GetType().Name}");
                await _delay(_options.ClipboardRetryDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        _logger.Warn("Could not restore the previous clipboard contents.");
        return false;
    }
}

public sealed record TextInjectorOptions
{
    public InsertionMode Mode { get; init; } = InsertionMode.Paste;

    public bool RestoreClipboard { get; init; } = true;

    public int ClipboardRestoreAttempts { get; init; } = 3;

    public TimeSpan FocusSettleDelay { get; init; } = TimeSpan.FromMilliseconds(90);

    public TimeSpan PasteSettleDelay { get; init; } = TimeSpan.FromMilliseconds(220);

    public TimeSpan ClipboardRetryDelay { get; init; } = TimeSpan.FromMilliseconds(60);
}

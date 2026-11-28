using VoiceFlow.Core.Insertion;

namespace VoiceFlow.Core.Selection;

/// <summary>How the selected text was obtained from the target application.</summary>
public enum SelectionCaptureMethod
{
    None = 0,

    /// <summary>UI Automation TextPattern.GetSelection(); no clipboard interaction at all.</summary>
    UiAutomation = 1,

    /// <summary>Ctrl+Insert copy through the clipboard, restored afterwards.</summary>
    ClipboardCopy = 2,
}

public enum SelectionCaptureStatus
{
    /// <summary>The selection could not be checked (clipboard busy, target lost, UI failure).</summary>
    Failed = 0,

    /// <summary>The target was checked and there is no selected text.</summary>
    Empty = 1,

    /// <summary>Selected text was captured.</summary>
    Selected = 2,
}

/// <summary>The selected text, plus how long the capture took and which strategy worked.</summary>
public sealed record SelectionCaptureResult(
    string Text,
    SelectionCaptureMethod Method,
    TimeSpan Duration,
    string? Message = null,
    SelectionCaptureStatus Status = SelectionCaptureStatus.Selected)
{
    public bool HasSelection =>
        Status == SelectionCaptureStatus.Selected && !string.IsNullOrWhiteSpace(Text);

    public bool IsFailure => Status == SelectionCaptureStatus.Failed;

    public static SelectionCaptureResult None(string message, TimeSpan duration) =>
        new(string.Empty, SelectionCaptureMethod.None, duration, message, SelectionCaptureStatus.Empty);

    public static SelectionCaptureResult Failure(string message, TimeSpan duration) =>
        new(string.Empty, SelectionCaptureMethod.None, duration, message, SelectionCaptureStatus.Failed);
}

/// <summary>
/// Result of asking UI Automation for a selection. <see cref="Supported"/> distinguishes "the
/// control exposes TextPattern and has no selection" from "the control does not expose TextPattern".
/// The first case must not pay for a clipboard probe; the second falls back to Ctrl+Insert.
/// </summary>
public sealed record UiAutomationSelectionResult(bool Supported, string? Text)
{
    public static UiAutomationSelectionResult Unsupported { get; } = new(false, null);

    public static UiAutomationSelectionResult Empty { get; } = new(true, null);

    public static UiAutomationSelectionResult Selected(string text) => new(true, text);

    public bool HasSelection => !string.IsNullOrWhiteSpace(Text);
}

/// <summary>
/// Captures the text currently selected in an application. The preferred path is UI Automation;
/// the fallback copies with Ctrl+Insert and always restores the previous clipboard.
/// </summary>
public interface ISelectionCaptureService
{
    Task<SelectionCaptureResult> CaptureAsync(
        TargetWindow target,
        TimeSpan timeout,
        CancellationToken cancellationToken);
}

/// <summary>
/// Reads selected text with UI Automation. Implemented in the Windows project so Core stays free of
/// UIAutomationClient dependencies and the controller can be tested with a double.
/// </summary>
public interface IUiAutomationSelectionReader
{
    Task<UiAutomationSelectionResult> TryGetSelectedTextAsync(
        TargetWindow target,
        CancellationToken cancellationToken);
}

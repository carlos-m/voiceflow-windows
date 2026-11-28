namespace VoiceFlow.Core.Insertion;

/// <summary>Actual window that was in front when dictation started.</summary>
public sealed record TargetWindow(
    nint Handle,
    int ProcessId,
    string ProcessName,
    string Title,
    DateTimeOffset CapturedAt)
{
    public bool IsEmpty => Handle == 0;

    public string Describe() => $"{ProcessName} (0x{Handle:X}) \"{Title}\"";
}

public interface ITargetWindowProvider
{
    /// <summary>Captures the foreground window, ignoring VoiceFlow's own windows.</summary>
    TargetWindow? CaptureForeground();
}

public enum InsertionMode
{
    /// <summary>Put text on the clipboard, restore focus, send Ctrl+V, then restore the clipboard.</summary>
    Paste = 0,

    /// <summary>Send the text as Unicode keystrokes (slower; for apps that block paste).</summary>
    TypeText = 1,
}

public enum InjectionErrorCode
{
    None = 0,
    EmptyText,
    TargetUnavailable,
    FocusFailed,
    ClipboardFailed,
    PasteFailed,
    Blocked,
    Cancelled,
    Unknown,
}

public sealed record InjectionResult(
    bool Inserted,
    bool ClipboardFallbackUsed,
    InjectionErrorCode ErrorCode,
    string Message)
{
    public static InjectionResult Success(bool clipboardRestored) =>
        new(true, false, InjectionErrorCode.None, clipboardRestored ? "Inserted" : "Inserted (clipboard replaced)");

    public static InjectionResult Failed(InjectionErrorCode code, string message, bool textLeftOnClipboard) =>
        new(false, textLeftOnClipboard, code, message);
}

/// <summary>Inserts final text into the original application, preserving user data on failure.</summary>
public interface ITextInjector
{
    Task<InjectionResult> InjectAsync(TargetWindow target, string text, CancellationToken cancellationToken);

    /// <summary>Explicit, user-visible fallback: leave the text on the clipboard.</summary>
    Task CopyToClipboardAsync(string text, CancellationToken cancellationToken);
}

/// <summary>Abstracts the Windows clipboard so insertion logic is testable without UI.</summary>
public interface IClipboardService
{
    Task<IClipboardSnapshot?> CaptureAsync(CancellationToken cancellationToken);

    Task SetTextAsync(string text, CancellationToken cancellationToken);

    Task RestoreAsync(IClipboardSnapshot snapshot, CancellationToken cancellationToken);

    Task<string?> GetTextAsync(CancellationToken cancellationToken);
}

public interface IClipboardSnapshot : IDisposable
{
    string? Text { get; }
}

/// <summary>Abstracts synthesized keyboard input.</summary>
public interface IKeystrokeSender
{
    Task SendPasteAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Sends Ctrl+Insert. It is the clipboard copy gesture that terminals understand without the
    /// SIGINT meaning of Ctrl+C.
    /// </summary>
    Task SendCopyAsync(CancellationToken cancellationToken);

    Task SendUnicodeTextAsync(string text, CancellationToken cancellationToken);
}

/// <summary>Abstracts Win32 window focus handling.</summary>
public interface IWindowFocusService
{
    bool Exists(TargetWindow window);

    bool TryActivate(TargetWindow window, out string? error);

    bool IsForeground(TargetWindow window);
}

using System.Runtime.InteropServices;
using System.Windows.Automation;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Core.Selection;

namespace VoiceFlow.Windows;

/// <summary>
/// Reads the current selection through UI Automation TextPattern. This is the preferred capture
/// path because it never touches the clipboard. It reports whether the control exposes TextPattern
/// so the caller can decide between "no selection" and "fallback to Ctrl+Insert" without guessing.
/// </summary>
public sealed class UiAutomationSelectionReader(IAppLogger? logger = null) : IUiAutomationSelectionReader
{
    private readonly IAppLogger _logger = logger ?? NullAppLogger.Instance;

    public Task<UiAutomationSelectionResult> TryGetSelectedTextAsync(
        TargetWindow target,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();

        // UI Automation is a synchronous COM API. Run it off the caller's thread so the capture
        // service can bound it, and never let a hung application block the pipeline.
        return Task.Run(() => Read(target, cancellationToken), cancellationToken);
    }

    private UiAutomationSelectionResult Read(TargetWindow target, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The target thread knows its own focused control. This is much faster and more reliable
            // than the global focused element, especially right after a global shortcut or when the
            // window is not foreground.
            var threadFocus = TryGetThreadFocus(target);
            if (threadFocus is not null)
            {
                var threadResult = ReadSelection(threadFocus, cancellationToken);
                if (threadResult.HasSelection)
                {
                    return threadResult;
                }

                if (threadResult.Supported)
                {
                    return UiAutomationSelectionResult.Empty;
                }
            }

            // The focused element is usually the edit control itself. If it exposes TextPattern,
            // its answer is authoritative: selected text, or genuinely no selection.
            var focused = AutomationElement.FocusedElement;
            if (focused is not null && focused.Current.ProcessId == target.ProcessId)
            {
                var focusedResult = ReadSelection(focused, cancellationToken);
                if (focusedResult.HasSelection)
                {
                    return focusedResult;
                }

                if (focusedResult.Supported)
                {
                    return UiAutomationSelectionResult.Empty;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var root = AutomationElement.FromHandle(target.Handle);
            if (root is null)
            {
                return UiAutomationSelectionResult.Unsupported;
            }

            var rootResult = ReadSelection(root, cancellationToken);
            if (rootResult.HasSelection)
            {
                return rootResult;
            }

            if (rootResult.Supported)
            {
                return UiAutomationSelectionResult.Empty;
            }

            // Search direct children only. A deep TreeScope.Descendants query with
            // HasKeyboardFocus is expensive (hundreds of milliseconds) and would make every smart
            // shortcut slow. Standard edit controls are direct children of their window; deeper
            // trees fall through to the Ctrl+Insert fallback.
            AutomationElementCollection children;
            try
            {
                children = root.FindAll(TreeScope.Children, Condition.TrueCondition);
            }
            catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException)
            {
                return UiAutomationSelectionResult.Unsupported;
            }

            foreach (AutomationElement child in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var childResult = ReadSelection(child, cancellationToken);
                if (childResult.HasSelection)
                {
                    return childResult;
                }

                if (childResult.Supported)
                {
                    return UiAutomationSelectionResult.Empty;
                }
            }

            return UiAutomationSelectionResult.Unsupported;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ElementNotAvailableException)
        {
            return UiAutomationSelectionResult.Unsupported;
        }
        catch (InvalidOperationException)
        {
            return UiAutomationSelectionResult.Unsupported;
        }
        catch (Exception ex)
        {
            // UIA failures are expected on many applications; the clipboard fallback handles them.
            _logger.Warn($"UI Automation selection read failed: {ex.GetType().Name}: {ex.Message}");
            return UiAutomationSelectionResult.Unsupported;
        }
    }

    private static AutomationElement? TryGetThreadFocus(TargetWindow target)
    {
        try
        {
            var threadId = GetWindowThreadProcessId(target.Handle, out _);
            if (threadId == 0)
            {
                return null;
            }

            var info = new GuiThreadInfo { cbSize = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            if (!GetGUIThreadInfo(threadId, ref info) || info.hwndFocus == IntPtr.Zero)
            {
                return null;
            }

            return AutomationElement.FromHandle(info.hwndFocus);
        }
        catch
        {
            return null;
        }
    }

    private static UiAutomationSelectionResult ReadSelection(
        AutomationElement element,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var patternObject)
                || patternObject is not TextPattern pattern)
            {
                return UiAutomationSelectionResult.Unsupported;
            }

            var ranges = pattern.GetSelection();
            if (ranges.Length == 0)
            {
                return UiAutomationSelectionResult.Empty;
            }

            var parts = new List<string>(ranges.Length);
            foreach (var range in ranges)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = range.GetText(-1);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    parts.Add(text);
                }
            }

            return parts.Count == 0
                ? UiAutomationSelectionResult.Empty
                : UiAutomationSelectionResult.Selected(string.Join(Environment.NewLine, parts));
        }
        catch (ElementNotAvailableException)
        {
            return UiAutomationSelectionResult.Unsupported;
        }
        catch (InvalidOperationException)
        {
            // TextPattern exists but the control does not support selection inspection. The
            // clipboard fallback can still copy a selection from some of these controls.
            return UiAutomationSelectionResult.Unsupported;
        }
        catch (ArgumentException)
        {
            return UiAutomationSelectionResult.Unsupported;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint cbSize;
        public uint flags;
        public IntPtr hwndActive;
        public IntPtr hwndFocus;
        public IntPtr hwndCapture;
        public IntPtr hwndMenuOwner;
        public IntPtr hwndMoveSize;
        public IntPtr hwndCaret;
        public Rect rcCaret;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
}

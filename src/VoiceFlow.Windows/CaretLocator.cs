using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace VoiceFlow.Windows;

/// <summary>
/// Finds where the floating indicator should sit: the text caret (insertion point) inside the
/// focused control when the application exposes it, otherwise the rectangle of the focused input
/// itself. The mouse pointer is never used, so the indicator always lands next to the text field
/// that will receive the dictation.
/// The native path is instant and covers classic Win32 controls; UI Automation covers Chromium,
/// Electron and other applications that draw their own caret.
/// </summary>
public static class CaretLocator
{
    /// <summary>Vertical room used to centre the indicator on the first line of a focused control.</summary>
    private const int FirstLineHeight = 24;

    /// <summary>Fast native lookup for the foreground window or the supplied target window.</summary>
    public static bool TryGetScreenPoint(out Point point) => TryGetScreenPoint(0, out point);

    public static bool TryGetScreenPoint(nint targetWindow, out Point point)
    {
        point = default;
        try
        {
            var targetThread = targetWindow != 0 ? GetWindowThreadProcessId(targetWindow, out _) : 0;
            if (targetThread != 0 && TryGetNativeCaret(targetThread, out point))
            {
                return true;
            }

            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero)
            {
                return false;
            }

            var foregroundThread = GetWindowThreadProcessId(foreground, out _);
            return foregroundThread != 0
                && foregroundThread != targetThread
                && TryGetNativeCaret(foregroundThread, out point);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Instant anchor for the target window: the caret when Windows exposes it, otherwise the
    /// first-line centre of the focused control. Returns false only when the window has no focus
    /// at all, in which case the caller may keep a last-resort position.
    /// </summary>
    public static bool TryGetNativeAnchor(nint targetWindow, out Point point, out bool isCaret)
    {
        point = default;
        isCaret = false;
        try
        {
            var targetThread = targetWindow != 0 ? GetWindowThreadProcessId(targetWindow, out _) : 0;
            if (targetThread != 0 && TryGetNativeAnchor(targetThread, out point, out isCaret))
            {
                return true;
            }

            var foreground = GetForegroundWindow();
            if (foreground == IntPtr.Zero)
            {
                return false;
            }

            var foregroundThread = GetWindowThreadProcessId(foreground, out _);
            return foregroundThread != 0
                && foregroundThread != targetThread
                && TryGetNativeAnchor(foregroundThread, out point, out isCaret);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Slower UI Automation lookup. It runs off the UI thread and returns the caret of the focused
    /// element inside the target window (or the global focus when no target is given). When the
    /// application does not expose selection geometry, the focused input rectangle is used instead.
    /// </summary>
    public static bool TryGetUiAutomationAnchor(nint targetWindow, out Point point, out bool isCaret)
    {
        point = default;
        isCaret = false;
        try
        {
            AutomationElement? focus = null;
            var targetProcessId = 0;
            if (targetWindow != IntPtr.Zero)
            {
                GetWindowThreadProcessId(targetWindow, out var processId);
                targetProcessId = (int)processId;
                var root = AutomationElement.FromHandle(targetWindow);
                if (root is not null)
                {
                    focus = root.FindFirst(
                        TreeScope.Subtree,
                        new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true));
                }
            }

            focus ??= AutomationElement.FocusedElement;
            if (focus is null)
            {
                return false;
            }

            // Never anchor to another application that happens to own the global focus.
            if (targetProcessId != 0 && focus.Current.ProcessId != targetProcessId)
            {
                return false;
            }

            if (TryGetCaretPoint(focus, out point))
            {
                isCaret = true;
                return true;
            }

            // Chromium/Electron often report an unrelated focusable widget (a button, a list item)
            // as the focused element while the document above it still knows the real caret.
            if (TryGetAncestorCaret(focus, out point))
            {
                isCaret = true;
                return true;
            }

            // A document inside the target knows the caret even when the focused widget is not a
            // text control, and it is a better anchor than that widget's rectangle.
            if (targetWindow != IntPtr.Zero
                && AutomationElement.FromHandle(targetWindow) is { } windowRoot
                && windowRoot.FindFirst(
                    TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.IsTextPatternAvailableProperty, true)) is { } document
                && TryGetCaretPoint(document, out point))
            {
                isCaret = true;
                return true;
            }

            var bounds = focus.Current.BoundingRectangle;
            if (IsUsable(bounds) && bounds.Width > 0 && bounds.Height > 0)
            {
                point = FirstLineCenter(bounds.Left, bounds.Top, bounds.Height);
                return true;
            }
        }
        catch (ElementNotAvailableException)
        {
            // The target disappeared while reading its anchor.
        }
        catch (InvalidOperationException)
        {
            // TextPattern exists but does not expose selection geometry.
        }
        catch (ArgumentException)
        {
            // The focused element does not accept the requested pattern.
        }
        catch (COMException)
        {
            // Some providers fail transiently under UI Automation.
        }

        return false;
    }

    private static bool TryGetCaretPoint(AutomationElement focus, out Point point)
    {
        point = default;
        try
        {
            if (!focus.TryGetCurrentPattern(TextPattern.Pattern, out var patternObject)
                || patternObject is not TextPattern pattern)
            {
                return false;
            }

            var ranges = pattern.GetSelection();
            if (ranges.Length == 0)
            {
                return false;
            }

            var rectangles = ranges[0].GetBoundingRectangles();
            foreach (var rectangle in rectangles)
            {
                if (!IsFinite(rectangle.Left) || !IsFinite(rectangle.Top) || !IsFinite(rectangle.Height)
                    || rectangle.Height <= 0)
                {
                    continue;
                }

                point = new Point(
                    (int)Math.Round(rectangle.Left),
                    (int)Math.Round(rectangle.Top + rectangle.Height / 2));
                return true;
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException
                                       or ArgumentException or COMException)
        {
            // This element does not expose selection geometry; keep walking.
        }

        return false;
    }

    private static bool TryGetAncestorCaret(AutomationElement element, out Point point)
    {
        point = default;
        var walker = TreeWalker.ControlViewWalker;
        try
        {
            var ancestor = walker.GetParent(element);
            for (var depth = 0; ancestor is not null && depth < 12; depth++)
            {
                if (TryGetCaretPoint(ancestor, out point))
                {
                    return true;
                }

                ancestor = walker.GetParent(ancestor);
            }
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            // The window changed while walking; the caller falls back to other anchors.
        }

        return false;
    }

    private static bool TryGetNativeAnchor(uint threadId, out Point point, out bool isCaret)
    {
        point = default;
        isCaret = false;

        var info = new GuiThreadInfo { cbSize = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(threadId, ref info))
        {
            return false;
        }

        if (info.hwndCaret != IntPtr.Zero && TryGetCaretFromInfo(info, out point))
        {
            isCaret = true;
            return true;
        }

        if (info.hwndFocus != IntPtr.Zero && GetWindowRect(info.hwndFocus, out var focus))
        {
            var width = focus.Right - focus.Left;
            var height = focus.Bottom - focus.Top;
            if (width > 0 && height > 0)
            {
                point = FirstLineCenter(focus.Left, focus.Top, height);
                return true;
            }
        }

        return false;
    }

    private static bool TryGetNativeCaret(uint threadId, out Point point)
    {
        point = default;
        var info = new GuiThreadInfo { cbSize = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        return GetGUIThreadInfo(threadId, ref info) && TryGetCaretFromInfo(info, out point);
    }

    private static bool TryGetCaretFromInfo(GuiThreadInfo info, out Point point)
    {
        point = default;
        if (info.hwndCaret == IntPtr.Zero)
        {
            return false;
        }

        var caret = info.rcCaret;
        var width = caret.Right - caret.Left;
        var height = caret.Bottom - caret.Top;
        if (width < 0 || height <= 0 || caret is { Left: 0, Top: 0, Right: 0, Bottom: 0 })
        {
            return false;
        }

        point = new Point(caret.Left, caret.Top + height / 2);
        return ClientToScreen(info.hwndCaret, ref point);
    }

    private static Point FirstLineCenter(double left, double top, double height) =>
        new(
            (int)Math.Round(left),
            (int)Math.Round(top + Math.Min(height, FirstLineHeight) / 2));

    private static bool IsUsable(System.Windows.Rect bounds) =>
        IsFinite(bounds.Left) && IsFinite(bounds.Top) && IsFinite(bounds.Width) && IsFinite(bounds.Height);

    private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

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
        public NativeRect rcCaret;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref Point point);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
}

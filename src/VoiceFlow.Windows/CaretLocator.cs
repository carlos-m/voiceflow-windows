using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace VoiceFlow.Windows;

/// <summary>
/// Finds the text caret (the insertion point inside the focused control) in screen coordinates.
/// The native caret is instant and covers classic Win32 controls; UI Automation covers Chromium,
/// Electron and other applications that draw their own caret. The mouse pointer is never used here.
/// </summary>
public static class CaretLocator
{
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
    /// Slower UI Automation lookup. It runs off the UI thread and returns the caret rectangle of
    /// the focused element inside the target window (or the global focus when no target is given).
    /// </summary>
    public static bool TryGetUiAutomationPoint(nint targetWindow, out Point point)
    {
        point = default;
        try
        {
            AutomationElement? focus = null;
            if (targetWindow != IntPtr.Zero)
            {
                var root = AutomationElement.FromHandle(targetWindow);
                if (root is not null)
                {
                    focus = root.FindFirst(
                        TreeScope.Subtree,
                        new PropertyCondition(AutomationElement.HasKeyboardFocusProperty, true));
                }
            }

            focus ??= AutomationElement.FocusedElement;
            if (focus is null
                || !focus.TryGetCurrentPattern(TextPattern.Pattern, out var patternObject)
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
        catch (ElementNotAvailableException)
        {
            // The target disappeared while reading its caret; fall back to the pointer.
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

    private static bool TryGetNativeCaret(uint threadId, out Point point)
    {
        point = default;
        var info = new GuiThreadInfo { cbSize = (uint)Marshal.SizeOf<GuiThreadInfo>() };
        if (!GetGUIThreadInfo(threadId, ref info) || info.hwndCaret == IntPtr.Zero)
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
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hWnd, ref Point point);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);
}

using System.Text;
using VoiceFlow.Core.Insertion;

namespace VoiceFlow.Windows;

/// <summary>
/// Captures the window that was genuinely in the foreground when dictation started. VoiceFlow's own
/// windows, the desktop and the taskbar are never used as targets.
/// </summary>
public sealed class Win32TargetWindowProvider : ITargetWindowProvider
{
    private static readonly HashSet<string> IgnoredWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow",
    };

    private readonly int _ownProcessId = Environment.ProcessId;
    private TargetWindow? _lastExternal;

    public TargetWindow? CaptureForeground()
    {
        var handle = NativeMethods.GetForegroundWindow();
        if (handle == IntPtr.Zero)
        {
            return RecentExternalTarget();
        }

        NativeMethods.GetWindowThreadProcessId(handle, out var processId);
        if (processId == _ownProcessId)
        {
            // The user pressed the shortcut while a VoiceFlow window was in front. Fall back to the
            // last external target only if it is recent and still valid.
            return RecentExternalTarget();
        }

        if (!NativeMethods.IsWindow(handle) || !NativeMethods.IsWindowVisible(handle))
        {
            return RecentExternalTarget();
        }

        var className = GetClassName(handle);
        if (IgnoredWindowClasses.Contains(className))
        {
            return RecentExternalTarget();
        }

        var title = GetWindowText(handle);
        var processName = GetProcessName((int)processId);
        var target = new TargetWindow(handle, (int)processId, processName, title, DateTimeOffset.Now);
        _lastExternal = target;
        return target;
    }

    private TargetWindow? RecentExternalTarget()
    {
        if (_lastExternal is null)
        {
            return null;
        }

        if (DateTimeOffset.Now - _lastExternal.CapturedAt > TimeSpan.FromMinutes(2))
        {
            return null;
        }

        return NativeMethods.IsWindow(_lastExternal.Handle) ? _lastExternal : null;
    }

    private static string GetClassName(IntPtr handle)
    {
        var builder = new StringBuilder(256);
        var length = NativeMethods.GetClassName(handle, builder, builder.Capacity);
        return length > 0 ? builder.ToString(0, length) : string.Empty;
    }

    private static string GetWindowText(IntPtr handle)
    {
        var length = NativeMethods.GetWindowTextLength(handle);
        if (length <= 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder(length + 1);
        var copied = NativeMethods.GetWindowText(handle, builder, builder.Capacity);
        return copied > 0 ? builder.ToString(0, copied) : string.Empty;
    }

    private static string GetProcessName(int processId)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return process.ProcessName;
        }
        catch
        {
            return $"pid {processId}";
        }
    }
}

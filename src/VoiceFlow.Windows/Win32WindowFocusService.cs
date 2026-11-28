using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Insertion;

namespace VoiceFlow.Windows;

/// <summary>
/// Restores focus to the original window using AttachThreadInput, which is the supported way for a
/// background process to satisfy SetForegroundWindow's foreground lock rules.
/// </summary>
public sealed class Win32WindowFocusService(IAppLogger? logger = null) : IWindowFocusService
{
    private readonly IAppLogger _logger = logger ?? NullAppLogger.Instance;

    public bool Exists(TargetWindow window) =>
        window.Handle != IntPtr.Zero
        && NativeMethods.IsWindow(window.Handle)
        && NativeMethods.IsWindowVisible(window.Handle);

    public bool TryActivate(TargetWindow window, out string? error)
    {
        error = null;
        if (!Exists(window))
        {
            error = "The original window is no longer available.";
            return false;
        }

        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == window.Handle)
        {
            return true;
        }

        var targetThread = NativeMethods.GetWindowThreadProcessId(window.Handle, out _);
        var foregroundThread = foreground != IntPtr.Zero
            ? NativeMethods.GetWindowThreadProcessId(foreground, out _)
            : 0;

        var attached = false;
        try
        {
            if (foregroundThread != 0 && targetThread != 0 && foregroundThread != targetThread)
            {
                attached = NativeMethods.AttachThreadInput(foregroundThread, targetThread, true);
            }

            if (NativeMethods.IsIconic(window.Handle))
            {
                NativeMethods.ShowWindow(window.Handle, NativeMethods.SW_RESTORE);
            }

            NativeMethods.BringWindowToTop(window.Handle);
            if (!NativeMethods.SetForegroundWindow(window.Handle))
            {
                _logger.Debug("SetForegroundWindow returned false; verifying actual focus next.");
            }

            NativeMethods.SetFocus(window.Handle);
        }
        catch (Exception ex)
        {
            _logger.Warn("Activating the target window threw.", ex);
        }
        finally
        {
            if (attached)
            {
                NativeMethods.AttachThreadInput(foregroundThread, targetThread, false);
            }
        }

        if (NativeMethods.GetForegroundWindow() == window.Handle)
        {
            return true;
        }

        error = "Windows did not allow VoiceFlow to restore focus to the original window.";
        return false;
    }

    public bool IsForeground(TargetWindow window)
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == window.Handle)
        {
            return true;
        }

        if (foreground == IntPtr.Zero)
        {
            return false;
        }

        var foregroundOwner = NativeMethods.GetAncestor(foreground, NativeMethods.GA_ROOTOWNER);
        var targetOwner = NativeMethods.GetAncestor(window.Handle, NativeMethods.GA_ROOTOWNER);
        if (foregroundOwner == window.Handle || foregroundOwner == targetOwner)
        {
            return true;
        }

        return NativeMethods.GetAncestor(foreground, NativeMethods.GA_ROOT)
               == NativeMethods.GetAncestor(window.Handle, NativeMethods.GA_ROOT);
    }
}

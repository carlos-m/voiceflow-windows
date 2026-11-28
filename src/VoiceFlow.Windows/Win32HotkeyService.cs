using System.ComponentModel;
using System.Runtime.InteropServices;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Input;

namespace VoiceFlow.Windows;

/// <summary>
/// Global shortcut via RegisterHotKey on a message-only window. Registration failures are reported
/// with the actual Win32 error so the user can resolve conflicts.
/// </summary>
public sealed class Win32HotkeyService : IHotkeyService
{
    private const int HotkeyId = 0x5646; // "VF"
    private const int ProbeHotkeyId = 0x5647;

    private readonly IAppLogger _logger;
    private readonly MessageWindow _window;
    private HotkeyGesture? _gesture;
    private bool _disposed;

    public Win32HotkeyService(IAppLogger? logger = null)
    {
        _logger = logger ?? NullAppLogger.Instance;
        _window = new MessageWindow(this);
    }

    public bool IsRegistered => _gesture is not null;

    public HotkeyGesture? RegisteredGesture => _gesture;

    public event EventHandler? Pressed;

    public HotkeyRegistrationResult Register(HotkeyGesture gesture)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(Win32HotkeyService));
        }

        Unregister();

        if (!gesture.IsValid)
        {
            return HotkeyRegistrationResult.Fail(
                "The shortcut needs at least one modifier (Ctrl, Alt, Shift or Win) and a key.",
                0);
        }

        var modifiers = ToWin32(gesture.Modifiers) | NativeMethods.MOD_NOREPEAT;
        if (!NativeMethods.RegisterHotKey(_window.Handle, HotkeyId, modifiers, (uint)gesture.VirtualKey))
        {
            var error = Marshal.GetLastWin32Error();
            var message = DescribeFailure(gesture, error);

            _logger.Warn($"Global shortcut registration failed: {message}");
            return HotkeyRegistrationResult.Fail(message, error);
        }

        _gesture = gesture;
        _logger.Info($"Global shortcut registered: {HotkeyFormat.Format(gesture)}.");
        return HotkeyRegistrationResult.Ok(gesture);
    }

    public HotkeyRegistrationResult CheckAvailability(HotkeyGesture gesture)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(Win32HotkeyService));
        }

        if (!gesture.IsValid)
        {
            return HotkeyRegistrationResult.Fail(
                "The shortcut needs at least one modifier (Ctrl, Alt, Shift or Win) and a key.",
                0);
        }

        if (_gesture is { } active && active == gesture)
        {
            return new HotkeyRegistrationResult(
                true,
                $"{HotkeyFormat.Format(gesture)} is the active shortcut.",
                0);
        }

        // Probe with a second id on the same message window: this detects conflicts without
        // unregistering the shortcut the app is currently using.
        var modifiers = ToWin32(gesture.Modifiers) | NativeMethods.MOD_NOREPEAT;
        if (NativeMethods.RegisterHotKey(_window.Handle, ProbeHotkeyId, modifiers, (uint)gesture.VirtualKey))
        {
            NativeMethods.UnregisterHotKey(_window.Handle, ProbeHotkeyId);
            return new HotkeyRegistrationResult(
                true,
                $"{HotkeyFormat.Format(gesture)} is available.",
                0);
        }

        var error = Marshal.GetLastWin32Error();
        var message = DescribeFailure(gesture, error);
        _logger.Info($"Shortcut availability check failed: {message}");
        return HotkeyRegistrationResult.Fail(message, error);
    }

    private static string DescribeFailure(HotkeyGesture gesture, int error) => error switch
    {
        NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED =>
            $"{HotkeyFormat.Format(gesture)} is already registered by another application.",
        NativeMethods.ERROR_ACCESS_DENIED =>
            $"Windows denied access to {HotkeyFormat.Format(gesture)}.",
        _ => $"Windows could not register {HotkeyFormat.Format(gesture)} (error {error}).",
    };

    public void Unregister()
    {
        if (_gesture is null)
        {
            return;
        }

        NativeMethods.UnregisterHotKey(_window.Handle, HotkeyId);
        _logger.Info("Global shortcut unregistered.");
        _gesture = null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Unregister();
        _disposed = true;
        _window.DestroyHandle();
    }

    private void OnHotkey()
    {
        try
        {
            _logger.Debug("Global shortcut pressed.");
            Pressed?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.Error("A global shortcut handler threw.", ex);
        }
    }

    private static uint ToWin32(HotkeyModifiers modifiers)
    {
        uint result = 0;
        if (modifiers.HasFlag(HotkeyModifiers.Alt)) result |= NativeMethods.MOD_ALT;
        if (modifiers.HasFlag(HotkeyModifiers.Control)) result |= NativeMethods.MOD_CONTROL;
        if (modifiers.HasFlag(HotkeyModifiers.Shift)) result |= NativeMethods.MOD_SHIFT;
        if (modifiers.HasFlag(HotkeyModifiers.Windows)) result |= NativeMethods.MOD_WIN;
        return result;
    }

    private sealed class MessageWindow : NativeWindow
    {
        private readonly Win32HotkeyService _owner;

        public MessageWindow(Win32HotkeyService owner)
        {
            _owner = owner;
            CreateHandle(new CreateParams
            {
                Caption = "VoiceFlow.HotkeyWindow",
                Parent = NativeMethods.HWND_MESSAGE,
                Style = 0,
                ExStyle = 0,
            });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
            {
                _owner.OnHotkey();
                return;
            }

            base.WndProc(ref m);
        }
    }
}

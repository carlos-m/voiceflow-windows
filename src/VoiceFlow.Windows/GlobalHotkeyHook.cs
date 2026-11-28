using System.Runtime.InteropServices;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Input;

namespace VoiceFlow.Windows;

/// <summary>
/// One key transition that matched the configured shortcut. <see cref="Injected"/> is true for
/// keys synthesized by mouse software, accessibility tools or automation; VoiceFlow's own injected
/// keys are filtered before this event is raised.
/// </summary>
public sealed class GlobalHotkeyKeyEventArgs(bool injected, long timestampMs) : EventArgs
{
    public bool Injected { get; } = injected;

    public long TimestampMs { get; } = timestampMs;
}

/// <summary>
/// Global dictation shortcut based on a low-level keyboard hook (WH_KEYBOARD_LL). Unlike
/// RegisterHotKey it sees the release, which push-to-talk needs. It matches the configured gesture
/// exactly (modifiers plus virtual key, including OEM keys such as Ctrl+&lt;), ignores auto-repeat
/// and its own synthesized keys, and swallows only the events that belong to the gesture.
/// Keys injected by mouse software are accepted and flagged as <see cref="GlobalHotkeyKeyEventArgs.Injected"/>.
/// If the hook cannot be installed it falls back to RegisterHotKey, which only supports Toggle;
/// <see cref="UsingRegisterHotKeyFallback"/> tells the host to adapt and warn the user.
/// </summary>
public sealed class GlobalHotkeyHook : IHotkeyService
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmKeyUp = 0x0101;
    private const int WmSysKeyDown = 0x0104;
    private const int WmSysKeyUp = 0x0105;
    private const uint LlkhfInjected = 0x10;

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private readonly IAppLogger _logger;
    private readonly LowLevelKeyboardProc _callback;
    private readonly Win32HotkeyService _probe;
    private readonly Win32HotkeyService _fallback;
    private IntPtr _hook;
    private HotkeyGesture? _gesture;
    private bool _isPhysicallyDown;
    private bool _swallowKeyUp;
    private bool _disposed;

    public GlobalHotkeyHook(IAppLogger? logger = null)
    {
        _logger = logger ?? NullAppLogger.Instance;
        _callback = OnKeyboardMessage;
        _probe = new Win32HotkeyService(_logger);
        _fallback = new Win32HotkeyService(_logger);
        _fallback.Pressed += (_, _) => RaisePressed(injected: false);
    }

    public bool IsRegistered => _hook != IntPtr.Zero || _fallback.IsRegistered;

    public HotkeyGesture? RegisteredGesture => _gesture;

    /// <summary>True when the low-level hook failed and the shortcut was registered the old way.</summary>
    public bool UsingRegisterHotKeyFallback { get; private set; }

    /// <summary>Raised for the matching key press (or for RegisterHotKey when using the fallback).</summary>
    public event EventHandler? Pressed;

    /// <summary>Raised for the matching key release; only meaningful when the hook is active.</summary>
    public event EventHandler? Released;

    /// <summary>Key press with its origin; prefer this over <see cref="Pressed"/>.</summary>
    public event EventHandler<GlobalHotkeyKeyEventArgs>? KeyDownReceived;

    /// <summary>Key release with its origin.</summary>
    public event EventHandler<GlobalHotkeyKeyEventArgs>? KeyUpReceived;

    public HotkeyRegistrationResult Register(HotkeyGesture gesture)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(GlobalHotkeyHook));
        }

        Unregister();

        if (!gesture.IsValid)
        {
            return HotkeyRegistrationResult.Fail(
                "The shortcut needs at least one modifier (Ctrl, Alt, Shift or Win) and a key.",
                0);
        }

        _gesture = gesture;
        _hook = SetWindowsHookEx(WhKeyboardLl, _callback, GetModuleHandle(null), 0);
        if (_hook != IntPtr.Zero)
        {
            UsingRegisterHotKeyFallback = false;
            _logger.Info($"Global shortcut hook installed: {HotkeyFormat.Format(gesture)}.");
            return HotkeyRegistrationResult.Ok(gesture);
        }

        var hookError = Marshal.GetLastWin32Error();
        _gesture = null;
        _logger.Warn(
            $"The low-level keyboard hook could not be installed (error {hookError}); "
            + "falling back to RegisterHotKey in Toggle mode.");

        var fallback = _fallback.Register(gesture);
        if (!fallback.Success)
        {
            return fallback;
        }

        _gesture = gesture;
        UsingRegisterHotKeyFallback = true;
        var message =
            $"The keyboard hook could not be installed (error {hookError}). "
            + "VoiceFlow registered the shortcut the old way, so only Toggle mode is available.";
        _logger.Warn(message);
        return new HotkeyRegistrationResult(true, message, hookError);
    }

    public HotkeyRegistrationResult CheckAvailability(HotkeyGesture gesture)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(GlobalHotkeyHook));
        }

        if (_gesture is { } active && active == gesture)
        {
            return new HotkeyRegistrationResult(
                true,
                $"{HotkeyFormat.Format(gesture)} is the active shortcut.",
                0);
        }

        // Probe with RegisterHotKey on a second id: a gesture another app reserves would also be
        // seen by our hook, so showing the conflict before saving avoids double triggering.
        return _probe.CheckAvailability(gesture);
    }

    public void Unregister()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
            _logger.Info("Global shortcut hook removed.");
        }

        _fallback.Unregister();
        _gesture = null;
        _isPhysicallyDown = false;
        _swallowKeyUp = false;
        UsingRegisterHotKeyFallback = false;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Unregister();
        _disposed = true;
        _probe.Dispose();
        _fallback.Dispose();
    }

    private IntPtr OnKeyboardMessage(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0 || _hook == IntPtr.Zero || _gesture is not { } gesture)
        {
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
        if (info.vkCode != (uint)gesture.VirtualKey
            || info.dwExtraInfo.ToUInt64() == NativeMethods.VOICEFLOW_EXTRA_INFO)
        {
            // Not our key, or a key VoiceFlow itself synthesized (paste/copy): never react to our
            // own input. Keys injected by mouse software or accessibility tools are accepted.
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        var injected = (info.flags & LlkhfInjected) != 0;

        var message = wParam.ToInt32();
        var isDown = message is WmKeyDown or WmSysKeyDown;
        var isUp = message is WmKeyUp or WmSysKeyUp;
        if (!isDown && !isUp)
        {
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        if (isDown)
        {
            var repeated = _isPhysicallyDown;
            _isPhysicallyDown = true;
            if (repeated)
            {
                // Auto-repeat: never start/stop again, but keep it away from the target app if the
                // first press was consumed by VoiceFlow.
                return _swallowKeyUp ? (IntPtr)1 : CallNextHookEx(_hook, code, wParam, lParam);
            }

            if (!ModifiersMatch(gesture.Modifiers))
            {
                return CallNextHookEx(_hook, code, wParam, lParam);
            }

            _swallowKeyUp = true;
            RaisePressed(injected);
            return (IntPtr)1;
        }

        _isPhysicallyDown = false;
        if (!_swallowKeyUp)
        {
            return CallNextHookEx(_hook, code, wParam, lParam);
        }

        _swallowKeyUp = false;
        RaiseReleased(injected);
        return (IntPtr)1;
    }

    private void RaisePressed(bool injected)
    {
        var args = new GlobalHotkeyKeyEventArgs(injected, Environment.TickCount64);
        try
        {
            _logger.Debug(injected ? "Global shortcut pressed (injected)." : "Global shortcut pressed.");
            Pressed?.Invoke(this, EventArgs.Empty);
            KeyDownReceived?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            _logger.Error("A global shortcut press handler threw.", ex);
        }
    }

    private void RaiseReleased(bool injected)
    {
        var args = new GlobalHotkeyKeyEventArgs(injected, Environment.TickCount64);
        try
        {
            Released?.Invoke(this, EventArgs.Empty);
            KeyUpReceived?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            _logger.Error("A global shortcut release handler threw.", ex);
        }
    }

    private static bool ModifiersMatch(HotkeyModifiers required)
    {
        // Exact match: the required modifiers must be down and the others must not, so Ctrl+Alt+<
        // never steals Ctrl+< and vice versa.
        if (required.HasFlag(HotkeyModifiers.Control) != IsDown(VkControl))
        {
            return false;
        }

        if (required.HasFlag(HotkeyModifiers.Alt) != IsDown(VkMenu))
        {
            return false;
        }

        if (required.HasFlag(HotkeyModifiers.Shift) != IsDown(VkShift))
        {
            return false;
        }

        var windowsDown = IsDown(VkLWin) || IsDown(VkRWin);
        return required.HasFlag(HotkeyModifiers.Windows) == windowsDown;
    }

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    private delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc callback, IntPtr module, uint threadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}

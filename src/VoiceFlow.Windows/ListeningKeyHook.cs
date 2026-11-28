using System.ComponentModel;
using System.Runtime.InteropServices;
using VoiceFlow.Core.Diagnostics;

namespace VoiceFlow.Windows;

public enum ListeningKeyAction
{
    Finish,
    Cancel,
}

/// <summary>
/// Installs a low-level keyboard hook only while VoiceFlow is listening. Enter or Space finishes the
/// dictation and Escape cancels it; the keys are swallowed so they do not reach the target
/// application. Modifier combinations and injected keys pass through untouched.
/// </summary>
public sealed class ListeningKeyHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int WmKeyDown = 0x0100;
    private const int WmSysKeyDown = 0x0104;
    private const uint LlkhfInjected = 0x10;

    private readonly IAppLogger _logger;
    private readonly LowLevelKeyboardProc _callback;
    private IntPtr _hook;
    private bool _disposed;

    public ListeningKeyHook(IAppLogger? logger = null)
    {
        _logger = logger ?? NullAppLogger.Instance;
        _callback = OnKeyboardMessage;
    }

    public event EventHandler<ListeningKeyAction>? Pressed;

    public bool IsActive => _hook != IntPtr.Zero;

    public void Start()
    {
        if (_disposed || _hook != IntPtr.Zero)
        {
            return;
        }

        _hook = SetWindowsHookEx(WhKeyboardLl, _callback, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            var error = Marshal.GetLastWin32Error();
            _logger.Warn($"Could not install the listening keyboard hook (error {error}). The shortcut still works.");
        }
    }

    public void Stop()
    {
        if (_hook == IntPtr.Zero)
        {
            return;
        }

        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    public void Dispose()
    {
        Stop();
        _disposed = true;
    }

    private IntPtr OnKeyboardMessage(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0
            && _hook != IntPtr.Zero
            && (wParam == (IntPtr)WmKeyDown || wParam == (IntPtr)WmSysKeyDown))
        {
            var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            if ((info.flags & LlkhfInjected) == 0 && !IsAnyModifierDown())
            {
                ListeningKeyAction? action = info.vkCode switch
                {
                    0x0D => ListeningKeyAction.Finish, // Enter
                    0x20 => ListeningKeyAction.Finish, // Space
                    0x1B => ListeningKeyAction.Cancel, // Escape
                    _ => null,
                };

                if (action is not null)
                {
                    Stop();
                    try
                    {
                        Pressed?.Invoke(this, action.Value);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warn("A listening key handler failed.", ex);
                    }

                    return (IntPtr)1;
                }
            }
        }

        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static bool IsAnyModifierDown() =>
        IsDown(0x11) || IsDown(0x12) || IsDown(0x10) || IsDown(0x5B) || IsDown(0x5C);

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

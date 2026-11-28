using System.ComponentModel;
using System.Runtime.InteropServices;
using VoiceFlow.Core.Insertion;

namespace VoiceFlow.Windows;

/// <summary>Synthesizes Ctrl+V or Unicode keystrokes with SendInput.</summary>
public sealed class SendInputKeystrokeSender : IKeystrokeSender
{
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_INSERT = 0x2D;
    private const ushort VK_V = 0x56;

    public Task SendPasteAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var inputs = new[]
        {
            Key(VK_CONTROL, down: true),
            Key(VK_V, down: true),
            Key(VK_V, down: false),
            Key(VK_CONTROL, down: false),
        };

        Send(inputs);
        return Task.CompletedTask;
    }

    public Task SendCopyAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Ctrl+Insert, never Ctrl+C: in a terminal Ctrl+C sends SIGINT and interrupts the running
        // process. Ctrl+Insert is the conventional copy gesture and is harmless.
        var inputs = new[]
        {
            Key(VK_CONTROL, down: true),
            Key(VK_INSERT, down: true),
            Key(VK_INSERT, down: false),
            Key(VK_CONTROL, down: false),
        };

        Send(inputs);
        return Task.CompletedTask;
    }

    public async Task SendUnicodeTextAsync(string text, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        const int batchSize = 64;
        var batch = new List<NativeMethods.INPUT>(batchSize * 2);

        foreach (var character in text)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (batch.Count >= batchSize * 2)
            {
                Send(batch.ToArray());
                batch.Clear();
                await Task.Delay(8, cancellationToken).ConfigureAwait(false);
            }

            batch.Add(Unicode(character, down: true));
            batch.Add(Unicode(character, down: false));
        }

        if (batch.Count > 0)
        {
            Send(batch.ToArray());
        }
    }

    private static NativeMethods.INPUT Key(ushort virtualKey, bool down) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = virtualKey,
                wScan = 0,
                dwFlags = down ? 0 : NativeMethods.KEYEVENTF_KEYUP,
                time = 0,
                dwExtraInfo = new IntPtr(unchecked((long)NativeMethods.VOICEFLOW_EXTRA_INFO)),
            },
        },
    };

    private static NativeMethods.INPUT Unicode(char character, bool down) => new()
    {
        type = NativeMethods.INPUT_KEYBOARD,
        U = new NativeMethods.InputUnion
        {
            ki = new NativeMethods.KEYBDINPUT
            {
                wVk = 0,
                wScan = character,
                dwFlags = NativeMethods.KEYEVENTF_UNICODE | (down ? 0 : NativeMethods.KEYEVENTF_KEYUP),
                time = 0,
                dwExtraInfo = new IntPtr(unchecked((long)NativeMethods.VOICEFLOW_EXTRA_INFO)),
            },
        },
    };

    private static void Send(NativeMethods.INPUT[] inputs)
    {
        var size = Marshal.SizeOf<NativeMethods.INPUT>();
        var sent = NativeMethods.SendInput((uint)inputs.Length, inputs, size);
        if (sent != inputs.Length)
        {
            var error = Marshal.GetLastWin32Error();
            throw new Win32Exception(
                error,
                error == 0
                    ? "Windows blocked synthesized keyboard input."
                    : $"Windows rejected synthesized keyboard input (error {error}).");
        }
    }
}

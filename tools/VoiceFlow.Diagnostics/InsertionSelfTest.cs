using System.Diagnostics;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Windows;

namespace VoiceFlow.Diagnostics;

/// <summary>
/// Proves real insertion: opens a TextBox, restores its focus, pastes through the production
/// injector and verifies both the pasted text and the restored clipboard.
/// </summary>
internal static class InsertionSelfTest
{
    public sealed record Result(bool Passed, string Detail);

    public static async Task<Result> RunAsync()
    {
        var completion = new TaskCompletionSource<Result>(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                using var form = new Form
                {
                    Text = "VoiceFlow insertion self-test",
                    Width = 560,
                    Height = 200,
                    StartPosition = FormStartPosition.CenterScreen,
                    TopMost = true,
                    ShowInTaskbar = true,
                };

                var box = new TextBox
                {
                    Multiline = true,
                    Dock = DockStyle.Fill,
                    Font = new Font("Segoe UI", 12f),
                    PlaceholderText = "VoiceFlow will paste here…",
                };
                form.Controls.Add(box);
                form.Shown += async (_, _) => await RunOnFormAsync(form, box, completion).ConfigureAwait(true);
                form.FormClosed += (_, _) => completion.TrySetResult(new Result(false, "The test window closed early."));

                Application.Run(form);
            }
            catch (Exception ex)
            {
                completion.TrySetResult(new Result(false, ex.GetType().Name + ": " + ex.Message));
            }
        })
        {
            IsBackground = true,
            Name = "VoiceFlow insertion self-test",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        var finished = await Task.WhenAny(completion.Task, Task.Delay(TimeSpan.FromSeconds(25))).ConfigureAwait(false);
        if (finished != completion.Task)
        {
            return new Result(false, "Timed out waiting for the insertion test.");
        }

        return await completion.Task.ConfigureAwait(false);
    }

    private static async Task RunOnFormAsync(Form form, TextBox box, TaskCompletionSource<Result> completion)
    {
        try
        {
            const string expected = "Prueba de inserción: ñandú, ¡hola! 123 — done.";
            using var clipboard = new StaClipboardService();
            var originalClipboard = await clipboard.GetTextAsync(CancellationToken.None).ConfigureAwait(true);
            const string sentinel = "voiceflow-selftest-sentinel";
            await clipboard.SetTextAsync(sentinel, CancellationToken.None).ConfigureAwait(true);

            form.Activate();
            box.Focus();

            var focus = new Win32WindowFocusService();
            var target = new TargetWindow(
                form.Handle,
                Environment.ProcessId,
                "VoiceFlow.Diagnostics",
                form.Text,
                DateTimeOffset.Now);

            var activated = false;
            for (var attempt = 0; attempt < 50; attempt++)
            {
                if (Win32Focus.GetForegroundWindow() == form.Handle || focus.TryActivate(target, out _))
                {
                    activated = true;
                    break;
                }

                form.Activate();
                box.Focus();
                await Task.Delay(100).ConfigureAwait(true);
            }

            if (!activated || Win32Focus.GetForegroundWindow() != form.Handle)
            {
                completion.TrySetResult(new Result(false, "The test window could not become the foreground window."));
                form.Close();
                return;
            }

            var injector = new ClipboardTextInjector(
                clipboard,
                new SendInputKeystrokeSender(),
                focus);

            var injection = await injector.InjectAsync(target, expected, CancellationToken.None).ConfigureAwait(true);
            await Task.Delay(250).ConfigureAwait(true);

            var pasted = box.Text;
            var restored = await clipboard.GetTextAsync(CancellationToken.None).ConfigureAwait(true);

            var passed = injection.Inserted && pasted.Contains("ñandú", StringComparison.Ordinal) && restored == sentinel;
            var detail =
                $"inserted={injection.Inserted}, error={injection.ErrorCode}, pasted=\"{Trim(pasted)}\", clipboardRestored={restored == sentinel}";
            completion.TrySetResult(new Result(passed, detail));
        }
        catch (Exception ex)
        {
            completion.TrySetResult(new Result(false, ex.GetType().Name + ": " + ex.Message));
        }
        finally
        {
            try
            {
                form.Close();
            }
            catch
            {
                // The form may already be closing.
            }
        }
    }

    private static string Trim(string value) =>
        value.Length <= 120 ? value : value[..120] + "…";

    private static class Win32Focus
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();
    }
}

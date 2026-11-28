using System.Runtime.InteropServices;
using VoiceFlow.Core.Insertion;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class ClipboardTextInjectorTests
{
    private static (ClipboardTextInjector Injector, FakeClipboard Clipboard, FakeKeystrokes Keys, FakeFocus Focus) Create(
        TextInjectorOptions? options = null)
    {
        var clipboard = new FakeClipboard { Text = "before" };
        var keys = new FakeKeystrokes();
        var focus = new FakeFocus();
        var injector = new ClipboardTextInjector(
            clipboard,
            keys,
            focus,
            options,
            delay: (_, _) => Task.CompletedTask);
        return (injector, clipboard, keys, focus);
    }

    [Fact]
    public async Task Success_PastesAndRestoresClipboard()
    {
        var (injector, clipboard, keys, _) = Create();

        var result = await injector.InjectAsync(TestData.Target, "Hola, mundo.", CancellationToken.None);

        Assert.True(result.Inserted);
        Assert.Equal("Hola, mundo.", clipboard.LastSetText);
        Assert.Equal("before", clipboard.Text);
        Assert.Equal(1, clipboard.CaptureCount);
        Assert.Equal(1, clipboard.RestoreCount);
        Assert.Equal(1, keys.PasteCount);
        Assert.Equal(0, keys.TypedCount);
    }

    [Fact]
    public async Task EmptyText_IsRejectedWithoutTouchingClipboardOrKeyboard()
    {
        var (injector, clipboard, keys, _) = Create();

        var result = await injector.InjectAsync(TestData.Target, "   ", CancellationToken.None);

        Assert.False(result.Inserted);
        Assert.Equal(InjectionErrorCode.EmptyText, result.ErrorCode);
        Assert.Equal(0, clipboard.CaptureCount);
        Assert.Equal(0, clipboard.SetCount);
        Assert.Equal(0, keys.PasteCount);
    }

    [Fact]
    public async Task MissingTarget_LeavesTextOnClipboardInsteadOfLosingIt()
    {
        var (injector, clipboard, keys, focus) = Create();
        focus.ExistsResult = false;

        var result = await injector.InjectAsync(TestData.Target, "texto importante", CancellationToken.None);

        Assert.False(result.Inserted);
        Assert.Equal(InjectionErrorCode.TargetUnavailable, result.ErrorCode);
        Assert.True(result.ClipboardFallbackUsed);
        Assert.Equal("texto importante", clipboard.Text);
        Assert.Equal(0, keys.PasteCount);
        Assert.Contains("original window", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FocusRefused_DoesNotPasteAndKeepsTextOnClipboard()
    {
        var (injector, clipboard, keys, focus) = Create();
        focus.ActivateResult = false;

        var result = await injector.InjectAsync(TestData.Target, "texto", CancellationToken.None);

        Assert.Equal(InjectionErrorCode.FocusFailed, result.ErrorCode);
        Assert.True(result.ClipboardFallbackUsed);
        Assert.Equal("texto", clipboard.Text);
        Assert.Equal(0, keys.PasteCount);
    }

    [Fact]
    public async Task NotForeground_DoesNotSendPaste()
    {
        var (injector, clipboard, keys, focus) = Create();
        focus.ForegroundResult = false;

        var result = await injector.InjectAsync(TestData.Target, "texto", CancellationToken.None);

        Assert.Equal(InjectionErrorCode.FocusFailed, result.ErrorCode);
        Assert.Equal(0, keys.PasteCount);
        Assert.Equal("texto", clipboard.Text);
    }

    [Fact]
    public async Task PasteFailure_IsReportedAndTextStaysAvailable()
    {
        var (injector, clipboard, keys, _) = Create();
        keys.ThrowOnPaste = true;

        var result = await injector.InjectAsync(TestData.Target, "texto", CancellationToken.None);

        Assert.Equal(InjectionErrorCode.PasteFailed, result.ErrorCode);
        Assert.True(result.ClipboardFallbackUsed);
        Assert.Equal("texto", clipboard.Text);
    }

    [Fact]
    public async Task ClipboardWriteFailure_SkipsPaste()
    {
        var (injector, clipboard, keys, _) = Create();
        clipboard.ThrowOnSet = true;

        var result = await injector.InjectAsync(TestData.Target, "texto", CancellationToken.None);

        Assert.Equal(InjectionErrorCode.ClipboardFailed, result.ErrorCode);
        Assert.False(result.ClipboardFallbackUsed);
        Assert.Equal(0, keys.PasteCount);
    }

    [Fact]
    public async Task RestoreDisabled_KeepsNewTextOnClipboard()
    {
        var (injector, clipboard, _, _) = Create(new TextInjectorOptions { RestoreClipboard = false });

        var result = await injector.InjectAsync(TestData.Target, "nuevo texto", CancellationToken.None);

        Assert.True(result.Inserted);
        Assert.Equal("nuevo texto", clipboard.Text);
        Assert.Equal(0, clipboard.RestoreCount);
    }

    [Fact]
    public async Task TypeTextMode_SendsUnicodeAndLeavesClipboardAlone()
    {
        var (injector, clipboard, keys, _) = Create(new TextInjectorOptions { Mode = InsertionMode.TypeText });
        const string text = "Ñandú — ¡Hola!\nLínea dos";

        var result = await injector.InjectAsync(TestData.Target, text, CancellationToken.None);

        Assert.True(result.Inserted);
        Assert.Equal(text, keys.TypedText);
        Assert.Equal(0, clipboard.CaptureCount);
        Assert.Equal(0, clipboard.SetCount);
        Assert.Equal("before", clipboard.Text);
    }

    [Fact]
    public async Task SpanishAccentsEnglishPunctuationAndMultiline_ArePreserved()
    {
        var (injector, clipboard, _, _) = Create();
        const string text = "El niño pidió \"jamón\", ¿verdad?\r\nSecond line: it's 42.5% — done!";

        var result = await injector.InjectAsync(TestData.Target, text, CancellationToken.None);

        Assert.True(result.Inserted);
        Assert.Equal(text, clipboard.LastSetText);
    }

    [Fact]
    public async Task RestoreRetriesUntilItSucceeds()
    {
        var (injector, clipboard, _, _) = Create();
        clipboard.RestoreFailuresRemaining = 2;

        var result = await injector.InjectAsync(TestData.Target, "texto", CancellationToken.None);

        Assert.True(result.Inserted);
        Assert.Equal("before", clipboard.Text);
        Assert.Equal(3, clipboard.RestoreCount);
    }

    [Fact]
    public async Task Cancellation_Propagates()
    {
        var clipboard = new FakeClipboard();
        var injector = new ClipboardTextInjector(
            clipboard,
            new FakeKeystrokes(),
            new FakeFocus(),
            delay: (_, token) => Task.Delay(Timeout.Infinite, token));

        using var cancellation = new CancellationTokenSource();
        cancellation.CancelAfter(Timeout.InfiniteTimeSpan);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            injector.InjectAsync(TestData.Target, "texto", cancellation.Token));
    }

    private sealed class FakeClipboard : IClipboardService
    {
        public string? Text { get; set; }

        public string? LastSetText { get; private set; }

        public int CaptureCount { get; private set; }

        public int SetCount { get; private set; }

        public int RestoreCount { get; private set; }

        public bool ThrowOnSet { get; set; }

        public int RestoreFailuresRemaining { get; set; }

        public Task<IClipboardSnapshot?> CaptureAsync(CancellationToken cancellationToken)
        {
            CaptureCount++;
            return Task.FromResult<IClipboardSnapshot?>(new Snapshot(Text));
        }

        public Task SetTextAsync(string text, CancellationToken cancellationToken)
        {
            if (ThrowOnSet)
            {
                throw new ExternalException("clipboard busy");
            }

            SetCount++;
            LastSetText = text;
            Text = text;
            return Task.CompletedTask;
        }

        public Task RestoreAsync(IClipboardSnapshot snapshot, CancellationToken cancellationToken)
        {
            RestoreCount++;
            if (RestoreFailuresRemaining > 0)
            {
                RestoreFailuresRemaining--;
                throw new ExternalException("clipboard busy");
            }

            Text = snapshot.Text;
            return Task.CompletedTask;
        }

        public Task<string?> GetTextAsync(CancellationToken cancellationToken) => Task.FromResult(Text);

        private sealed class Snapshot(string? text) : IClipboardSnapshot
        {
            public string? Text { get; } = text;

            public void Dispose()
            {
            }
        }
    }

    private sealed class FakeKeystrokes : IKeystrokeSender
    {
        public int PasteCount { get; private set; }

        public int CopyCount { get; private set; }

        public string? TypedText { get; private set; }

        public int TypedCount { get; private set; }

        public bool ThrowOnPaste { get; set; }

        public Task SendPasteAsync(CancellationToken cancellationToken)
        {
            if (ThrowOnPaste)
            {
                throw new InvalidOperationException("blocked");
            }

            PasteCount++;
            return Task.CompletedTask;
        }

        public Task SendCopyAsync(CancellationToken cancellationToken)
        {
            CopyCount++;
            return Task.CompletedTask;
        }

        public Task SendUnicodeTextAsync(string text, CancellationToken cancellationToken)
        {
            TypedCount++;
            TypedText = text;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeFocus : IWindowFocusService
    {
        public bool ExistsResult { get; set; } = true;

        public bool ActivateResult { get; set; } = true;

        public bool ForegroundResult { get; set; } = true;

        public bool Exists(TargetWindow window) => ExistsResult;

        public bool TryActivate(TargetWindow window, out string? error)
        {
            error = ActivateResult ? null : "focus refused";
            return ActivateResult;
        }

        public bool IsForeground(TargetWindow window) => ForegroundResult;
    }
}

using VoiceFlow.Core.Abstractions;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Core.Pipeline;
using VoiceFlow.Core.Selection;
using VoiceFlow.Core.Settings;
using VoiceFlow.Core.Speech;

namespace VoiceFlow.Core.Tests;

internal sealed class FakeSettingsService : ISettingsService
{
    public AppSettings Current { get; set; } = SettingsDefaults.Create();

    public event EventHandler<AppSettings>? Changed;

    public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        Current = settings;
        Changed?.Invoke(this, settings);
        return Task.CompletedTask;
    }
}

internal sealed class FakeSpeechRecognizer : ISpeechRecognizer
{
    public SpeechEngineKind Engine { get; set; } = SpeechEngineKind.WhisperLocal;

    public SpeechLanguage Language { get; set; } = SpeechLanguage.EnglishUnitedStates;

    public bool IsRunning { get; private set; }

    public List<string> Utterances { get; } = new();

    public SpeechError? StartError { get; set; }

    public Exception? StartException { get; set; }

    public bool StopThrows { get; set; }

    public int StartCalls { get; private set; }

    public SpeechSessionOptions? LastStartOptions { get; private set; }

    public int StopCalls { get; private set; }

    public int CancelCalls { get; private set; }

    public bool Disposed { get; private set; }

    public event EventHandler<SpeechTextEventArgs>? TextRecognized;

    public event EventHandler<SpeechErrorEventArgs>? ErrorOccurred;

    public Task<SpeechStartResult> StartAsync(SpeechSessionOptions options, CancellationToken cancellationToken)
    {
        StartCalls++;
        LastStartOptions = options;
        if (StartException is not null)
        {
            throw StartException;
        }

        if (StartError is not null)
        {
            return Task.FromResult(new SpeechStartResult(false, Engine, Language, StartError));
        }

        IsRunning = true;
        return Task.FromResult(new SpeechStartResult(true, Engine, Language));
    }

    public Task<string> StopAsync(CancellationToken cancellationToken)
    {
        StopCalls++;
        IsRunning = false;
        if (StopThrows)
        {
            throw new InvalidOperationException("Recognizer stop failed.");
        }

        return Task.FromResult(string.Join(" ", Utterances));
    }

    public Task CancelAsync(CancellationToken cancellationToken)
    {
        CancelCalls++;
        IsRunning = false;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }

    public void EmitFinal(string text) =>
        TextRecognized?.Invoke(this, new SpeechTextEventArgs(text, 0.9, isFinal: true));

    public void EmitPartial(string text) =>
        TextRecognized?.Invoke(this, new SpeechTextEventArgs(text, 0.4, isFinal: false));

    public void EmitError(SpeechError error) =>
        ErrorOccurred?.Invoke(this, new SpeechErrorEventArgs(error));
}

internal sealed class FakeRecognizerFactory : ISpeechRecognizerFactory
{
    public FakeSpeechRecognizer Recognizer { get; } = new();

    public List<SpeechEngineKind> Candidates { get; set; } = [SpeechEngineKind.WhisperLocal];

    public SpeechUnavailableException? CreateException { get; set; }

    public int CreateCalls { get; private set; }

    public IReadOnlyList<SpeechEngineKind> GetCandidateEngines(SpeechEngineKind preference) => Candidates;

    public Task<ISpeechRecognizer> CreateAsync(
        SpeechEngineKind engine,
        SpeechLanguage language,
        CancellationToken cancellationToken)
    {
        CreateCalls++;
        if (CreateException is not null)
        {
            throw CreateException;
        }

        Recognizer.Engine = engine;
        Recognizer.Language = language;
        return Task.FromResult<ISpeechRecognizer>(Recognizer);
    }

    public Task<SpeechAvailabilityReport> GetAvailabilityAsync(CancellationToken cancellationToken) =>
        Task.FromResult(SpeechAvailabilityReport.Unknown);
}

internal sealed class FakeEnhancer(Func<string, string> transform) : ITextEnhancer
{
    public string ProviderId => "fake";

    public string DisplayName => "Fake enhancer";

    public ProviderCapabilities Capabilities { get; set; } = new();

    public Func<string, string> Transform { get; set; } = transform;

    public Exception? Failure { get; set; }

    public EnhancementRequest? LastRequest { get; private set; }

    public int Calls { get; private set; }

    public Task<EnhancementResult> EnhanceAsync(EnhancementRequest request, CancellationToken cancellationToken)
    {
        Calls++;
        LastRequest = request;
        if (Failure is not null)
        {
            return Task.FromException<EnhancementResult>(Failure);
        }

        var text = Transform(ExtractTranscript(request.Text));
        return Task.FromResult(new EnhancementResult(
            text,
            ProviderId,
            "fake-model",
            TimeSpan.Zero,
            request.Text.Length,
            text.Length));
    }

    public Task<ConnectionTestResult> ValidateConnectionAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ConnectionTestResult(true, "ok"));

    public Task<IReadOnlyList<ProviderModel>> GetAvailableModelsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderModel>>(Array.Empty<ProviderModel>());

    private static string ExtractTranscript(string prompt)
    {
        const string open = "<transcript>";
        const string close = "</transcript>";
        var start = prompt.IndexOf(open, StringComparison.Ordinal);
        if (start < 0)
        {
            return prompt;
        }

        start += open.Length;
        var end = prompt.IndexOf(close, start, StringComparison.Ordinal);
        return end < 0 ? prompt[start..] : prompt[start..end];
    }
}

internal sealed class FakeEnhancerFactory : ITextEnhancerFactory
{
    public FakeEnhancer Enhancer { get; set; } = new(text => text);

    public bool ReturnNull { get; set; }

    public Exception? CreateException { get; set; }

    public int CreateCalls { get; private set; }

    public Task<ITextEnhancer?> CreateAsync(AiSettings settings, CancellationToken cancellationToken)
    {
        CreateCalls++;
        if (CreateException is not null)
        {
            return Task.FromException<ITextEnhancer?>(CreateException);
        }

        return Task.FromResult<ITextEnhancer?>(ReturnNull ? null : Enhancer);
    }
}

internal sealed class FakeInjector : ITextInjector
{
    public List<(TargetWindow Target, string Text)> Injections { get; } = new();

    public List<string> Copies { get; } = new();

    public InjectionResult Result { get; set; } = InjectionResult.Success(true);

    public Exception? ThrowOnInject { get; set; }

    public Task<InjectionResult> InjectAsync(TargetWindow target, string text, CancellationToken cancellationToken)
    {
        Injections.Add((target, text));
        if (ThrowOnInject is not null)
        {
            throw ThrowOnInject;
        }

        return Task.FromResult(Result);
    }

    public Task CopyToClipboardAsync(string text, CancellationToken cancellationToken)
    {
        Copies.Add(text);
        return Task.CompletedTask;
    }
}

internal sealed class FakeTargetWindowProvider(TargetWindow? target) : ITargetWindowProvider
{
    public TargetWindow? Target { get; set; } = target;

    public int Calls { get; private set; }

    public TargetWindow? CaptureForeground()
    {
        Calls++;
        return Target;
    }
}

internal sealed class FakeSelectionCaptureService : ISelectionCaptureService
{
    public SelectionCaptureResult Result { get; set; } =
        new("selected text", SelectionCaptureMethod.UiAutomation, TimeSpan.FromMilliseconds(10));

    public int Calls { get; private set; }

    public TargetWindow? LastTarget { get; private set; }

    public TimeSpan? LastTimeout { get; private set; }

    public Task<SelectionCaptureResult> CaptureAsync(
        TargetWindow target,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        Calls++;
        LastTarget = target;
        LastTimeout = timeout;
        return Task.FromResult(Result);
    }
}

internal sealed class FakeUiAutomationSelectionReader : IUiAutomationSelectionReader
{
    public string? Text { get; set; }

    public bool Throw { get; set; }

    public int Calls { get; private set; }

    public bool Supported { get; set; } = true;

    public Task<UiAutomationSelectionResult> TryGetSelectedTextAsync(
        TargetWindow target,
        CancellationToken cancellationToken)
    {
        Calls++;
        if (Throw)
        {
            throw new InvalidOperationException("uia unavailable");
        }

        if (!Supported)
        {
            return Task.FromResult(UiAutomationSelectionResult.Unsupported);
        }

        return Task.FromResult(string.IsNullOrWhiteSpace(Text)
            ? UiAutomationSelectionResult.Empty
            : UiAutomationSelectionResult.Selected(Text));
    }
}

internal sealed class FakeFocus : IWindowFocusService
{
    public bool ExistsResult { get; set; } = true;

    public bool ActivateResult { get; set; } = true;

    public bool ForegroundResult { get; set; } = true;

    public int ActivateCalls { get; private set; }

    public bool Exists(TargetWindow window) => ExistsResult;

    public bool TryActivate(TargetWindow window, out string? error)
    {
        ActivateCalls++;
        error = ActivateResult ? null : "focus refused";
        return ActivateResult;
    }

    public bool IsForeground(TargetWindow window) => ForegroundResult;
}

internal sealed class FakeClipboard : IClipboardService
{
    public string? Text { get; set; }

    public string? LastSetText { get; private set; }

    public int CaptureCount { get; private set; }

    public int SetCount { get; private set; }

    public int RestoreCount { get; private set; }

    public bool ThrowOnSet { get; set; }

    public Task<IClipboardSnapshot?> CaptureAsync(CancellationToken cancellationToken)
    {
        CaptureCount++;
        return Task.FromResult<IClipboardSnapshot?>(new Snapshot(Text));
    }

    public Task SetTextAsync(string text, CancellationToken cancellationToken)
    {
        if (ThrowOnSet)
        {
            throw new InvalidOperationException("clipboard busy");
        }

        SetCount++;
        LastSetText = text;
        Text = text;
        return Task.CompletedTask;
    }

    public Task RestoreAsync(IClipboardSnapshot snapshot, CancellationToken cancellationToken)
    {
        RestoreCount++;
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

internal sealed class FakeKeystrokes : IKeystrokeSender
{
    public int PasteCount { get; private set; }

    public int CopyCount { get; private set; }

    public int TypedCount { get; private set; }

    public Action? OnCopy { get; set; }

    public bool ThrowOnCopy { get; set; }

    public Task SendPasteAsync(CancellationToken cancellationToken)
    {
        PasteCount++;
        return Task.CompletedTask;
    }

    public Task SendCopyAsync(CancellationToken cancellationToken)
    {
        CopyCount++;
        if (ThrowOnCopy)
        {
            throw new InvalidOperationException("blocked");
        }

        OnCopy?.Invoke();
        return Task.CompletedTask;
    }

    public Task SendUnicodeTextAsync(string text, CancellationToken cancellationToken)
    {
        TypedCount++;
        return Task.CompletedTask;
    }
}

internal static class TestData
{
    public static TargetWindow Target { get; } = new(
        (nint)0x1234,
        4242,
        "notepad",
        "Untitled - Notepad",
        DateTimeOffset.Now);
}

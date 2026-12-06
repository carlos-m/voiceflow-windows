using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Core.Pipeline;
using VoiceFlow.Core.Selection;
using VoiceFlow.Core.Settings;
using VoiceFlow.Core.Speech;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class SelectionEditTests
{
    private static (
        SelectionEditController Controller,
        FakeSettingsService Settings,
        FakeRecognizerFactory Speech,
        FakeEnhancerFactory Ai,
        FakeInjector Injector,
        FakeSelectionCaptureService Capture,
        FakeFocus Focus)
        Create(
            string selectedText = "hola mundo",
            bool aiEnabled = true,
            bool hasSelection = true,
            bool missingTarget = false,
            bool aiConfigured = true,
            TranscriptJournal? journal = null)
    {
        var settings = new FakeSettingsService();
        settings.Current.Ai.Enabled = aiEnabled;
        settings.Current.General.SaveTranscripts = journal is not null;

        var speech = new FakeRecognizerFactory();
        var ai = new FakeEnhancerFactory { ReturnNull = !aiConfigured };
        var injector = new FakeInjector();
        var capture = new FakeSelectionCaptureService
        {
            Result = hasSelection
                ? new SelectionCaptureResult(selectedText, SelectionCaptureMethod.UiAutomation, TimeSpan.FromMilliseconds(12))
                : SelectionCaptureResult.None("No text was selected.", TimeSpan.FromMilliseconds(800)),
        };
        var focus = new FakeFocus();
        var controller = new SelectionEditController(
            speech,
            ai,
            injector,
            new FakeTargetWindowProvider(missingTarget ? null : TestData.Target),
            capture,
            focus,
            settings,
            journal: journal);
        return (controller, settings, speech, ai, injector, capture, focus);
    }

    private static async Task RunHappyPathAsync(
        SelectionEditController controller,
        FakeSpeechRecognizer recognizer,
        string instruction = "hazlo mas formal")
    {
        recognizer.Utterances.Add(instruction);
        await controller.ToggleAsync();
        Assert.Equal(DictationState.Listening, controller.State);
        await controller.ToggleAsync();
    }

    [Fact]
    public async Task HappyPath_ReplacesTheSelectionInTheOriginalWindow()
    {
        var (controller, _, speech, ai, injector, capture, _) = Create();
        ai.Enhancer = new FakeEnhancer(_ => "Buenos días, señor.");

        await RunHappyPathAsync(controller, speech.Recognizer);

        Assert.Equal(DictationState.Completed, controller.State);
        var injection = Assert.Single(injector.Injections);
        Assert.Equal(TestData.Target, injection.Target);
        Assert.Equal("Buenos días, señor.", injection.Text);
        Assert.NotNull(controller.LastOutcome);
        Assert.True(controller.LastOutcome!.Succeeded);
        Assert.True(controller.LastOutcome.Replaced);
        Assert.False(controller.LastOutcome.CopiedToClipboard);
        Assert.Equal("hola mundo", controller.LastOutcome.Session.SelectedText);
        Assert.Equal("hazlo mas formal", controller.LastOutcome.Session.Instruction);
        Assert.Equal(SelectionCaptureMethod.UiAutomation, controller.LastOutcome.Session.CaptureMethod);
        Assert.Equal(1, capture.Calls);
        Assert.Equal(TimeSpan.FromMilliseconds(1200), capture.LastTimeout);
    }

    [Fact]
    public async Task StartFromSelection_UsesTheRouterCaptureWithoutCapturingTwice()
    {
        var (controller, _, speech, ai, injector, capture, _) = Create();
        ai.Enhancer = new FakeEnhancer(_ => "Texto editado.");
        var preCaptured = new SelectionCaptureResult(
            "texto seleccionado",
            SelectionCaptureMethod.UiAutomation,
            TimeSpan.FromMilliseconds(90));

        await controller.StartFromSelectionAsync(TestData.Target, preCaptured);
        Assert.Equal(DictationState.Listening, controller.State);
        Assert.Equal(0, capture.Calls);

        speech.Recognizer.Utterances.Add("mejora esto");
        await controller.ToggleAsync();

        Assert.Equal(DictationState.Completed, controller.State);
        Assert.Equal("Texto editado.", Assert.Single(injector.Injections).Text);
    }

    [Fact]
    public async Task VoiceCommandsSetting_DoesNotChangeTheSelectionInstruction()
    {
        var (controller, settings, speech, ai, _, _, _) = Create();
        settings.Current.General.VoiceCommandsEnabled = true;
        ai.Enhancer = new FakeEnhancer(_ => "Texto editado.");
        speech.Recognizer.Utterances.Add("hola punto y aparte mundo");

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Equal(DictationState.Completed, controller.State);
        Assert.Equal("hola punto y aparte mundo", controller.LastOutcome!.Session.Instruction);
        Assert.Contains("hola punto y aparte mundo", ai.Enhancer.LastRequest!.Text);
        Assert.Equal("Texto editado.", controller.LastOutcome.Session.FinalText);
    }

    [Fact]
    public async Task ProcessInstruction_ReturnsResultWithoutOwningTheVisibleState()
    {
        var (controller, _, _, ai, injector, capture, _) = Create();
        ai.Enhancer = new FakeEnhancer(_ => "Buenos días.");
        var selected = new SelectionCaptureResult(
            "hola mundo",
            SelectionCaptureMethod.UiAutomation,
            TimeSpan.FromMilliseconds(700));

        var result = await controller.ProcessInstructionAsync(
            TestData.Target,
            selected,
            "hazlo mas formal",
            SpeechLanguage.SpanishSpain,
            TimeSpan.FromSeconds(3),
            CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.True(result.Replaced);
        Assert.Equal("Buenos días.", result.FinalText);
        Assert.Equal("Buenos días.", Assert.Single(injector.Injections).Text);
        Assert.Equal(DictationState.Ready, controller.State);
        Assert.Equal(0, capture.Calls);
        Assert.Null(controller.LastOutcome);
    }

    [Fact]
    public async Task NoSelection_FailsWithoutRecordingOrPasting()
    {
        var (controller, _, speech, _, injector, capture, _) = Create(hasSelection: false);

        await controller.ToggleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Equal(0, speech.CreateCalls);
        Assert.Equal(0, speech.Recognizer.StartCalls);
        Assert.Empty(injector.Injections);
        Assert.Empty(injector.Copies);
        Assert.NotNull(controller.LastOutcome);
        Assert.False(controller.LastOutcome!.Succeeded);
        Assert.Contains(SelectionEditController.NoSelectionMessage, controller.LastOutcome.Message);
        Assert.Equal(1, capture.Calls);
    }

    [Fact]
    public async Task AiDisabled_FailsBeforeCapturingOrRecording()
    {
        var (controller, settings, speech, _, injector, capture, _) = Create(aiEnabled: false);

        await controller.ToggleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.False(settings.Current.Ai.Enabled);
        Assert.Equal(0, capture.Calls);
        Assert.Equal(0, speech.CreateCalls);
        Assert.Empty(injector.Injections);
        Assert.Empty(injector.Copies);
        Assert.Contains("AI", controller.LastOutcome!.Message);
    }

    [Fact]
    public async Task EmptyAiResponse_LeavesTheSelectionUntouched()
    {
        var (controller, _, speech, ai, injector, _, _) = Create();
        ai.Enhancer = new FakeEnhancer(_ => "   ");

        await RunHappyPathAsync(controller, speech.Recognizer);

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Empty(injector.Injections);
        Assert.Contains("no text", controller.LastOutcome!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProviderWithoutSystemPromptSupport_DoesNotPasteThePrompt()
    {
        var (controller, _, speech, ai, injector, _, _) = Create();
        ai.Enhancer.Capabilities = new ProviderCapabilities(SupportsSystemPrompt: false);

        await RunHappyPathAsync(controller, speech.Recognizer);

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Empty(injector.Injections);
        Assert.Contains("system prompts", controller.LastOutcome!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AiTimeout_LeavesTheSelectionUntouched()
    {
        var (controller, _, speech, ai, injector, _, _) = Create();
        ai.Enhancer.Failure = new OperationCanceledException();

        await RunHappyPathAsync(controller, speech.Recognizer);

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Empty(injector.Injections);
        Assert.Contains("Timed out", controller.LastOutcome!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ChangedWindow_DoesNotPasteAndCopiesTheResult()
    {
        var (controller, _, speech, ai, injector, _, focus) = Create();
        ai.Enhancer = new FakeEnhancer(_ => "Texto editado.");
        focus.ForegroundResult = false;

        await RunHappyPathAsync(controller, speech.Recognizer);

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Empty(injector.Injections);
        Assert.Equal("Texto editado.", Assert.Single(injector.Copies));
        Assert.True(controller.LastOutcome!.CopiedToClipboard);
        Assert.False(controller.LastOutcome.Succeeded);
        Assert.False(controller.LastOutcome.Replaced);
        Assert.Contains("clipboard", controller.LastOutcome.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("original window", controller.LastOutcome.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Escape_CancelsWithoutPasting()
    {
        var (controller, _, speech, _, injector, _, _) = Create();

        await controller.ToggleAsync();
        await controller.CancelAsync();

        Assert.Equal(DictationState.Ready, controller.State);
        Assert.Equal(1, speech.Recognizer.CancelCalls);
        Assert.Empty(injector.Injections);
        Assert.Empty(injector.Copies);
    }

    [Fact]
    public async Task Journal_RecordsSelectionEditKindAndTexts()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voiceflow-selection-journal-{Guid.NewGuid():N}.log");
        try
        {
            var journal = new TranscriptJournal(path);
            var (controller, _, speech, ai, _, _, _) = Create(journal: journal);
            ai.Enhancer = new FakeEnhancer(_ => "Hola, mundo.");

            await RunHappyPathAsync(controller, speech.Recognizer, "hazlo mas corto");

            var text = File.ReadAllText(path);
            Assert.Contains("selection-edit", text);
            Assert.Contains("| app notepad", text);
            Assert.Contains("--- selection", text);
            Assert.Contains("hola mundo", text);
            Assert.Contains("--- instruction", text);
            Assert.Contains("hazlo mas corto", text);
            Assert.Contains("--- request", text);
            Assert.Contains("--- model", text);
            Assert.Contains("Hola, mundo.", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task PromptCarriesSelectionInstructionLocaleAndVocabulary()
    {
        var (controller, settings, speech, ai, _, _, _) = Create(selectedText: "Hola mundo, revisa Contoso");
        settings.Current.Speech.Language = "es-ES";
        settings.Current.Ai.Vocabulary = ["Contoso"];
        ai.Enhancer = new FakeEnhancer(_ => "Hola.");

        await RunHappyPathAsync(controller, speech.Recognizer, "hazlo mas corto");

        var request = Assert.IsType<EnhancementRequest>(ai.Enhancer.LastRequest);
        Assert.Equal(TextEnhancementProfiles.SelectionEditPrompt, request.SystemPrompt);
        Assert.Contains("<selection>", request.Text);
        Assert.Contains("Hola mundo", request.Text);
        Assert.Contains("<instruction>", request.Text);
        Assert.Contains("hazlo mas corto", request.Text);
        Assert.Contains("Contoso", request.Text);
        Assert.Contains("preserve the language and regional variety of the selected text", request.Text);
        Assert.Contains("If the instruction asks to translate", request.Text);
        Assert.Equal("Hola mundo, revisa Contoso", request.Transcript);
    }

    [Fact]
    public async Task ApplicationProfileRules_NeverChangeTheSelectionEditProfile()
    {
        var (controller, settings, speech, ai, _, _, _) = Create();
        settings.Current.Ai.ProfileId = TextEnhancementProfiles.FaithfulId;
        settings.Current.Ai.AppProfiles =
        [
            new AppProfileRule("notepad.exe", TextEnhancementProfiles.MinimalId),
        ];
        ai.Enhancer = new FakeEnhancer(_ => "Hola.");

        await RunHappyPathAsync(controller, speech.Recognizer, "hazlo mas corto");

        var request = Assert.IsType<EnhancementRequest>(ai.Enhancer.LastRequest);
        Assert.Equal(TextEnhancementProfiles.SelectionEditPrompt, request.SystemPrompt);
        Assert.Equal(TextEnhancementProfiles.SelectionEditId, controller.LastOutcome!.Session.ProfileId);
    }

    [Fact]
    public async Task LongSelection_IsRejectedBeforeRecording()
    {
        var (controller, settings, speech, _, injector, _, _) = Create(selectedText: new string('a', 6000));
        settings.Current.Ai.MaxInputCharacters = 4000;

        await controller.ToggleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Equal(0, speech.CreateCalls);
        Assert.Empty(injector.Injections);
        Assert.Contains("too long", controller.LastOutcome!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task VeryLongSelection_IsRejectedEvenWithAGenerousInputLimit()
    {
        var (controller, settings, speech, _, injector, _, _) = Create(selectedText: new string('a', 8000));
        settings.Current.Ai.MaxInputCharacters = 100_000;

        await controller.ToggleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Equal(0, speech.CreateCalls);
        Assert.Empty(injector.Injections);
        Assert.Contains("too long", controller.LastOutcome!.Message, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class SelectionCaptureServiceTests
{
    [Fact]
    public async Task UiAutomation_ReturnsTheSelectionWithoutTouchingTheClipboard()
    {
        var clipboard = new FakeClipboard { Text = "user clipboard" };
        var keys = new FakeKeystrokes();
        var focus = new FakeFocus();
        var uia = new FakeUiAutomationSelectionReader { Text = "texto seleccionado" };
        var service = new SelectionCaptureService(
            clipboard,
            keys,
            focus,
            uia,
            delay: (_, _) => Task.CompletedTask);

        var result = await service.CaptureAsync(TestData.Target, TimeSpan.FromMilliseconds(800), CancellationToken.None);

        Assert.True(result.HasSelection);
        Assert.Equal("texto seleccionado", result.Text);
        Assert.Equal(SelectionCaptureMethod.UiAutomation, result.Method);
        Assert.Equal(0, clipboard.SetCount);
        Assert.Equal(0, keys.CopyCount);
        Assert.Equal("user clipboard", clipboard.Text);
    }

    [Fact]
    public async Task UiAutomation_EmptySelection_DoesNotTouchTheClipboard()
    {
        var clipboard = new FakeClipboard { Text = "user clipboard" };
        var keys = new FakeKeystrokes();
        var service = new SelectionCaptureService(
            clipboard,
            keys,
            new FakeFocus(),
            new FakeUiAutomationSelectionReader { Text = null, Supported = true },
            delay: (_, _) => Task.CompletedTask);

        var result = await service.CaptureAsync(TestData.Target, TimeSpan.FromMilliseconds(800), CancellationToken.None);

        Assert.False(result.HasSelection);
        Assert.False(result.IsFailure);
        Assert.Equal(SelectionCaptureStatus.Empty, result.Status);
        Assert.Equal(0, clipboard.CaptureCount);
        Assert.Equal(0, clipboard.SetCount);
        Assert.Equal(0, keys.CopyCount);
    }

    [Fact]
    public async Task ClipboardFallback_UsesCtrlInsertAndRestoresTheClipboard()
    {
        var clipboard = new FakeClipboard { Text = "user clipboard" };
        var keys = new FakeKeystrokes
        {
            OnCopy = () => clipboard.Text = "texto seleccionado",
        };
        var focus = new FakeFocus();
        var uia = new FakeUiAutomationSelectionReader { Supported = false };
        var service = new SelectionCaptureService(
            clipboard,
            keys,
            focus,
            uia,
            delay: (_, _) => Task.Delay(10));

        var result = await service.CaptureAsync(TestData.Target, TimeSpan.FromMilliseconds(500), CancellationToken.None);

        Assert.True(result.HasSelection);
        Assert.Equal("texto seleccionado", result.Text);
        Assert.Equal(SelectionCaptureMethod.ClipboardCopy, result.Method);
        Assert.Equal(1, keys.CopyCount);
        Assert.Equal("user clipboard", clipboard.Text);
        Assert.Equal(1, clipboard.RestoreCount);
    }

    [Fact]
    public async Task ClipboardFallback_NoChangeMeansNoSelectionAndStillRestores()
    {
        var clipboard = new FakeClipboard { Text = "user clipboard" };
        var keys = new FakeKeystrokes();
        var focus = new FakeFocus();
        var uia = new FakeUiAutomationSelectionReader { Supported = false };
        var service = new SelectionCaptureService(
            clipboard,
            keys,
            focus,
            uia,
            delay: (_, _) => Task.Delay(20));

        var result = await service.CaptureAsync(TestData.Target, TimeSpan.FromMilliseconds(150), CancellationToken.None);

        Assert.False(result.HasSelection);
        Assert.Equal(SelectionCaptureMethod.None, result.Method);
        Assert.Equal(1, keys.CopyCount);
        Assert.Equal("user clipboard", clipboard.Text);
        Assert.Equal(1, clipboard.RestoreCount);
    }

    [Fact]
    public async Task BusyClipboard_DoesNotExceedTheCaptureBudget()
    {
        var clipboard = new BlockingClipboard();
        var keys = new FakeKeystrokes();
        var service = new SelectionCaptureService(
            clipboard,
            keys,
            new FakeFocus(),
            new FakeUiAutomationSelectionReader { Supported = false },
            delay: (_, _) => Task.Delay(10));

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await service.CaptureAsync(TestData.Target, TimeSpan.FromMilliseconds(250), CancellationToken.None);
        watch.Stop();

        Assert.False(result.HasSelection);
        Assert.True(result.IsFailure);
        Assert.True(watch.ElapsedMilliseconds < 2000, $"capture took {watch.ElapsedMilliseconds} ms");
        Assert.True(clipboard.Restored);
    }

    [Fact]
    public async Task ClipboardFallback_RefocusesTheTargetBeforeCopying()
    {
        var clipboard = new FakeClipboard { Text = "user clipboard" };
        var keys = new FakeKeystrokes
        {
            OnCopy = () => clipboard.Text = "seleccion",
        };
        var focus = new FakeFocus { ForegroundResult = false };
        var service = new SelectionCaptureService(
            clipboard,
            keys,
            focus,
            new FakeUiAutomationSelectionReader { Supported = false },
            delay: (_, _) => Task.Delay(10));

        var result = await service.CaptureAsync(TestData.Target, TimeSpan.FromMilliseconds(500), CancellationToken.None);

        Assert.True(result.HasSelection);
        Assert.Equal(1, focus.ActivateCalls);
    }
}

internal sealed class BlockingClipboard : IClipboardService
{
    public bool Restored { get; private set; }

    public Task<IClipboardSnapshot?> CaptureAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IClipboardSnapshot?>(new Snapshot());

    public Task SetTextAsync(string text, CancellationToken cancellationToken) =>
        Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);

    public Task RestoreAsync(IClipboardSnapshot snapshot, CancellationToken cancellationToken)
    {
        Restored = true;
        return Task.CompletedTask;
    }

    public Task<string?> GetTextAsync(CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    private sealed class Snapshot : IClipboardSnapshot
    {
        public string? Text => "original";

        public void Dispose()
        {
        }
    }
}

public sealed class VoiceCommandRouterTests
{
    private static SelectionCaptureResult Selected(string text = "hola") =>
        new(text, SelectionCaptureMethod.UiAutomation, TimeSpan.FromMilliseconds(80));

    private static SelectionCaptureResult Empty() =>
        new(string.Empty, SelectionCaptureMethod.UiAutomation, TimeSpan.FromMilliseconds(80), null, SelectionCaptureStatus.Empty);

    [Fact]
    public void SelectionWithAiEnabled_EditsTheSelection()
    {
        var decision = VoiceCommandRouter.Decide(Selected(), aiEnabled: true);
        Assert.Equal(VoiceCommandMode.SelectionEdit, decision.Mode);
    }

    [Fact]
    public void NoSelection_Dictates()
    {
        var decision = VoiceCommandRouter.Decide(Empty(), aiEnabled: true);
        Assert.Equal(VoiceCommandMode.Dictation, decision.Mode);
    }

    [Fact]
    public void NoSelectionStillDictatesWithAiDisabled()
    {
        var decision = VoiceCommandRouter.Decide(Empty(), aiEnabled: false);
        Assert.Equal(VoiceCommandMode.Dictation, decision.Mode);
    }

    [Fact]
    public void SelectionWithAiDisabled_RefusesToGuess()
    {
        var decision = VoiceCommandRouter.Decide(Selected(), aiEnabled: false);
        Assert.Equal(VoiceCommandMode.Unavailable, decision.Mode);
        Assert.Contains("AI", decision.Message);
    }

    [Fact]
    public void FailedSelectionProbe_DictatesInsteadOfBlocking()
    {
        var decision = VoiceCommandRouter.Decide(
            SelectionCaptureResult.Failure("clipboard busy", TimeSpan.FromMilliseconds(800)),
            aiEnabled: true);

        Assert.Equal(VoiceCommandMode.Dictation, decision.Mode);
    }
}

public sealed class SelectionSettingsTests
{
    [Fact]
    public void SelectionEditPrompt_ContainsTheContractAndIsNotAUserProfile()
    {
        Assert.Contains("Apply only that instruction", TextEnhancementProfiles.SelectionEditPrompt);
        Assert.Contains("Return only the edited text", TextEnhancementProfiles.SelectionEditPrompt);
        Assert.Contains("Preserve all facts, names", TextEnhancementProfiles.SelectionEditPrompt);
        Assert.Contains("smallest useful change", TextEnhancementProfiles.SelectionEditPrompt);
        Assert.Contains("translate", TextEnhancementProfiles.SelectionEditPrompt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("o sea", TextEnhancementProfiles.SelectionEditPrompt);
        Assert.DoesNotContain(
            TextEnhancementProfiles.All,
            profile => profile.Id == TextEnhancementProfiles.SelectionEditId);
    }
}

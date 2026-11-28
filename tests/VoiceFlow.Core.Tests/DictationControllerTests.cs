using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Core.Pipeline;
using VoiceFlow.Core.Speech;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class DictationControllerTests
{
    private static (DictationController Controller, FakeSettingsService Settings, FakeRecognizerFactory Speech, FakeEnhancerFactory Ai, FakeInjector Injector)
        Create(
            TargetWindow? target = null,
            bool aiEnabled = true,
            bool missingTarget = false,
            TranscriptJournal? journal = null)
    {
        var settings = new FakeSettingsService();
        settings.Current.Ai.Enabled = aiEnabled;
        var speech = new FakeRecognizerFactory();
        var ai = new FakeEnhancerFactory();
        var injector = new FakeInjector();
        var controller = new DictationController(
            speech,
            ai,
            injector,
            new FakeTargetWindowProvider(missingTarget ? null : target ?? TestData.Target),
            settings,
            journal: journal);
        return (controller, settings, speech, ai, injector);
    }

    [Fact]
    public async Task FullWorkflow_InsertsCorrectedTextIntoCapturedTarget()
    {
        var (controller, _, speech, ai, injector) = Create();
        speech.Recognizer.Utterances.Add("hola mundo esto es una prueba");
        ai.Enhancer = new FakeEnhancer(text => text.ToUpperInvariant());

        await controller.ToggleAsync();
        Assert.Equal(DictationState.Listening, controller.State);
        Assert.Equal(1, speech.Recognizer.StartCalls);

        await controller.ToggleAsync();

        Assert.Equal(DictationState.Completed, controller.State);
        var injection = Assert.Single(injector.Injections);
        Assert.Equal(TestData.Target, injection.Target);
        Assert.Equal("HOLA MUNDO ESTO ES UNA PRUEBA", injection.Text);
        Assert.Equal("hola mundo esto es una prueba", controller.LastRawText);
        Assert.Equal(1, ai.Enhancer.Calls);
        Assert.True(controller.LastOutcome!.Succeeded);
        Assert.True(controller.LastOutcome.Inserted);
        Assert.Equal(1, speech.Recognizer.StopCalls);
        Assert.True(speech.Recognizer.Disposed);
    }

    [Fact]
    public async Task AiFailure_PreservesAndInsertsRawTranscription()
    {
        var (controller, _, speech, ai, injector) = Create();
        speech.Recognizer.Utterances.Add("texto original");
        ai.Enhancer.Failure = new EnhancementException(
            EnhancementErrorCode.ProviderUnavailable,
            "provider down",
            "fake");

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        var injection = Assert.Single(injector.Injections);
        Assert.Equal("texto original", injection.Text);
        Assert.Equal("texto original", controller.LastRawText);
        Assert.Contains("AI correction failed", controller.LastOutcome!.Session.Warning);
        Assert.Equal(DictationState.Completed, controller.State);
        Assert.True(controller.LastOutcome.Succeeded);
    }

    [Fact]
    public async Task AiDisabled_InsertsRawTextAndSaysSo()
    {
        var (controller, _, speech, _, injector) = Create(aiEnabled: false);
        speech.Recognizer.Utterances.Add("raw only");

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Equal("raw only", Assert.Single(injector.Injections).Text);
        Assert.Contains("AI correction is disabled", controller.LastOutcome!.Session.Warning);
        Assert.False(controller.LastOutcome.Session.EnhancementUsed);
    }

    [Fact]
    public async Task UnconfiguredAi_InsertsRawText()
    {
        var (controller, _, speech, ai, injector) = Create();
        ai.ReturnNull = true;
        speech.Recognizer.Utterances.Add("texto");

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Equal("texto", Assert.Single(injector.Injections).Text);
        Assert.Contains("not configured", controller.LastOutcome!.Session.Warning);
    }

    [Fact]
    public async Task InsertionFailure_CopiesTextToClipboardAndKeepsSessionText()
    {
        var (controller, _, speech, _, injector) = Create();
        speech.Recognizer.Utterances.Add("texto importante");
        injector.Result = InjectionResult.Failed(
            InjectionErrorCode.TargetUnavailable,
            "The original window is gone.",
            textLeftOnClipboard: false);

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Equal("texto importante", Assert.Single(injector.Copies));
        Assert.True(controller.LastOutcome!.CopiedToClipboard);
        Assert.False(controller.LastOutcome.Succeeded);
        Assert.Equal("texto importante", controller.LastFinalText);
        Assert.Contains("clipboard", controller.LastOutcome.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task EnhancementRequest_CarriesTheConfiguredLanguageAndRegion()
    {
        var (controller, settings, speech, ai, _) = Create();
        settings.Current.Speech.Language = "es-ES";
        speech.Recognizer.Utterances.Add("hola, esto es una prueba");

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.NotNull(ai.Enhancer.LastRequest);
        Assert.Contains("Spanish (Spain), es-ES", ai.Enhancer.LastRequest!.Text);
        Assert.Contains("European Spanish", ai.Enhancer.LastRequest.Text);
        Assert.Equal("hola, esto es una prueba", ai.Enhancer.LastRequest.Transcript);
    }

    [Fact]
    public async Task ApplicationRule_SelectsTheProfileForThePromptAndTheJournal()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voiceflow-app-profile-{Guid.NewGuid():N}.log");
        try
        {
            var journal = new TranscriptJournal(path);
            var target = new TargetWindow(
                (nint)0x2222,
                5252,
                "WhatsApp.Root",
                "WhatsApp",
                DateTimeOffset.Now);
            var (controller, settings, speech, ai, _) = Create(target: target, journal: journal);
            settings.Current.General.SaveTranscripts = true;
            settings.Current.Ai.ProfileId = TextEnhancementProfiles.FaithfulId;
            settings.Current.Ai.AppProfiles =
            [
                new AppProfileRule("WhatsApp.Root.exe", TextEnhancementProfiles.ClarityId),
            ];
            speech.Recognizer.Utterances.Add("hola mundo");

            await controller.ToggleAsync();
            await controller.ToggleAsync();

            Assert.Equal(TextEnhancementProfiles.ClarityPrompt, ai.Enhancer.LastRequest!.SystemPrompt);
            var text = File.ReadAllText(path);
            Assert.Contains("| clarity |", text);
            Assert.Contains("| app WhatsApp.Root", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task NoMatchingApplicationRule_UsesTheGlobalProfile()
    {
        var (controller, settings, speech, ai, _) = Create();
        settings.Current.Ai.ProfileId = TextEnhancementProfiles.FaithfulId;
        settings.Current.Ai.AppProfiles =
        [
            new AppProfileRule("WhatsApp.Root", TextEnhancementProfiles.ClarityId),
        ];
        speech.Recognizer.Utterances.Add("hola mundo");

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Equal(TextEnhancementProfiles.FaithfulPrompt, ai.Enhancer.LastRequest!.SystemPrompt);
    }

    [Fact]
    public async Task EmptyTranscription_EntersErrorAndNeverInserts()
    {
        var (controller, _, _, ai, injector) = Create();

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Empty(injector.Injections);
        Assert.Empty(injector.Copies);
        Assert.Equal(string.Empty, controller.LastRawText);
        Assert.Equal(0, ai.Enhancer.Calls);
        Assert.Contains("No speech", controller.LastOutcome!.Message);
    }

    [Fact]
    public async Task FinalizedEventsAreUsedWhenStopReturnsNothing()
    {
        var (controller, _, speech, _, injector) = Create();
        speech.Recognizer.Utterances.Clear();

        await controller.ToggleAsync();
        speech.Recognizer.EmitFinal("texto por eventos");
        speech.Recognizer.EmitFinal("segunda frase");
        await controller.ToggleAsync();

        Assert.Equal("texto por eventos segunda frase", Assert.Single(injector.Injections).Text);
    }

    [Fact]
    public async Task MissingTarget_FailsWithoutStartingRecognition()
    {
        var (controller, _, speech, _, injector) = Create(missingTarget: true);

        await controller.ToggleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Equal(0, speech.Recognizer.StartCalls);
        Assert.Empty(injector.Injections);
    }

    [Fact]
    public async Task SpeechStartFailure_SurfacesGuidanceAndDoesNotInsert()
    {
        var (controller, _, speech, _, injector) = Create();
        speech.Recognizer.StartError = new SpeechError(
            SpeechErrorCode.PrivacyPolicyNotAccepted,
            "policy not accepted",
            "Open Windows speech settings.");

        await controller.ToggleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Empty(injector.Injections);
        Assert.Contains("policy", controller.LastOutcome!.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StopThrowing_UsesPartialTextAndStillInserts()
    {
        var (controller, _, speech, _, injector) = Create();
        speech.Recognizer.StopThrows = true;
        await controller.ToggleAsync();
        speech.Recognizer.EmitFinal("texto parcial");

        await controller.ToggleAsync();

        Assert.Equal("texto parcial", Assert.Single(injector.Injections).Text);
    }

    [Fact]
    public async Task CancelWhileListening_ReturnsToReady()
    {
        var (controller, _, speech, _, injector) = Create();

        await controller.ToggleAsync();
        await controller.CancelAsync();

        Assert.Equal(DictationState.Ready, controller.State);
        Assert.Equal(1, speech.Recognizer.CancelCalls);
        Assert.Empty(injector.Injections);
    }

    [Fact]
    public async Task AutoInsertOff_CopiesInsteadOfInjecting()
    {
        var (controller, settings, speech, _, injector) = Create();
        settings.Current.General.AutoInsert = false;
        speech.Recognizer.Utterances.Add("copiar esto");

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Empty(injector.Injections);
        Assert.Equal("copiar esto", Assert.Single(injector.Copies));
        Assert.Equal(DictationState.Completed, controller.State);
        Assert.True(controller.LastOutcome!.CopiedToClipboard);
    }

    [Fact]
    public async Task SmartHandler_HandlesTheRecordingAsASelectionEditInsteadOfDictating()
    {
        var (controller, _, speech, ai, injector) = Create();
        speech.Recognizer.Utterances.Add("traducir al ingles");
        controller.SelectionEditHandler = (session, instruction, _) =>
        {
            Assert.Equal("traducir al ingles", instruction);
            Assert.NotNull(session.Target);
            return Task.FromResult<SelectionEditResult?>(
                SelectionEditResult.Success("Hello world.", true, TimeSpan.FromMilliseconds(120)));
        };

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Equal(DictationState.Completed, controller.State);
        Assert.Empty(injector.Injections);
        Assert.Equal(0, ai.Enhancer.Calls);
        Assert.True(controller.LastOutcome!.Succeeded);
        Assert.True(controller.LastOutcome.Inserted);
        Assert.Equal("Hello world.", controller.LastFinalText);
        Assert.Equal("traducir al ingles", controller.LastRawText);
    }

    [Fact]
    public async Task SmartHandler_ReturningNullContinuesAsNormalDictation()
    {
        var (controller, _, speech, _, injector) = Create();
        speech.Recognizer.Utterances.Add("hola mundo");
        var calls = 0;
        controller.SelectionEditHandler = (_, _, _) =>
        {
            calls++;
            return Task.FromResult<SelectionEditResult?>(null);
        };

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Equal(1, calls);
        Assert.Equal(DictationState.Completed, controller.State);
        Assert.Equal("hola mundo", Assert.Single(injector.Injections).Text);
        Assert.True(controller.LastOutcome!.Inserted);
    }

    [Fact]
    public async Task SmartHandler_FailureNeverInsertsTheInstructionAsText()
    {
        var (controller, _, speech, _, injector) = Create();
        speech.Recognizer.Utterances.Add("hazlo mas corto");
        controller.SelectionEditHandler = (_, _, _) =>
            Task.FromResult<SelectionEditResult?>(
                SelectionEditResult.Failure("The selection was not changed.", copiedToClipboard: false));

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Equal(DictationState.Error, controller.State);
        Assert.Empty(injector.Injections);
        Assert.Empty(injector.Copies);
        Assert.False(controller.LastOutcome!.Succeeded);
        Assert.Contains("selection was not changed", controller.LastOutcome.Message);
    }

    [Fact]
    public async Task ResetFromCompleted_ReturnsToReady()
    {
        var (controller, _, speech, _, _) = Create();
        speech.Recognizer.Utterances.Add("algo");

        await controller.ToggleAsync();
        await controller.ToggleAsync();
        Assert.Equal(DictationState.Completed, controller.State);

        controller.Reset();
        Assert.Equal(DictationState.Ready, controller.State);
    }

    [Fact]
    public async Task RecognitionOptions_CarryLanguageModeAndFilteredPromptTerms()
    {
        var (controller, settings, speech, _, _) = Create();
        settings.Current.Speech.Language = "es-ES";
        settings.Current.Speech.LanguageMode = SpeechLanguageMode.Mixed;
        settings.Current.Ai.Vocabulary = ["Contoso", "CONTOSO", "commit", "a whole sentence that is not a term"];
        speech.Recognizer.Utterances.Add("voy a hacer commit de los cambios");

        await controller.ToggleAsync();
        var options = speech.Recognizer.LastStartOptions!;

        Assert.Equal(SpeechLanguageMode.Mixed, options.LanguageMode);
        Assert.Contains("Contoso", options.PromptTerms);
        Assert.Contains("commit", options.PromptTerms);
        Assert.Contains("deploy", options.PromptTerms);
        Assert.DoesNotContain("a whole sentence that is not a term", options.PromptTerms);
        Assert.Single(options.PromptTerms, term => string.Equals(term, "commit", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(SpeechLanguageMode.Mixed, controller.CurrentSession!.LanguageMode);
        Assert.Equal(options.PromptTerms, controller.CurrentSession.PromptTerms);

        await controller.ToggleAsync();
    }

    [Fact]
    public async Task VoiceCommands_FormatBeforeTheModelAndKeepWhisperRawInTheJournal()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voiceflow-voice-commands-{Guid.NewGuid():N}.log");
        try
        {
            var journal = new TranscriptJournal(path);
            var (controller, settings, speech, ai, injector) = Create(journal: journal);
            settings.Current.General.SaveTranscripts = true;
            settings.Current.General.VoiceCommandsEnabled = true;
            speech.Recognizer.Utterances.Add("hola punto y aparte mundo");

            await controller.ToggleAsync();
            await controller.ToggleAsync();

            Assert.Equal("hola punto y aparte mundo", controller.LastRawText);
            Assert.Equal("hola\n\nmundo", controller.LastFinalText);
            Assert.Equal("hola\n\nmundo", Assert.Single(injector.Injections).Text);
            Assert.Equal("hola\n\nmundo", ai.Enhancer.LastRequest!.Transcript);

            var text = File.ReadAllText(path);
            Assert.Contains("--- whisper", text);
            Assert.Contains("hola punto y aparte mundo", text);
            Assert.Contains("--- formatted", text);
            Assert.Contains("hola\n\nmundo", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task VoiceCommandsDisabled_LeavesTheTranscriptUntouched()
    {
        var (controller, settings, speech, _, injector) = Create(aiEnabled: false);
        settings.Current.General.VoiceCommandsEnabled = false;
        speech.Recognizer.Utterances.Add("hola punto y aparte mundo");

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        Assert.Equal("hola punto y aparte mundo", Assert.Single(injector.Injections).Text);
    }

    [Fact]
    public async Task ListCommandWithoutAi_KeepsTheTextAndWarnsTheUser()
    {
        var (controller, settings, speech, _, injector) = Create(aiEnabled: false);
        settings.Current.General.VoiceCommandsEnabled = true;
        speech.Recognizer.Utterances.Add("lista con viñetas: manzanas, peras, uvas");

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        var injection = Assert.Single(injector.Injections);
        Assert.Contains("lista con viñetas", injection.Text);
        Assert.Contains("manzanas", injection.Text);
        Assert.Contains("List commands need AI", controller.LastOutcome!.Session.Warning);
        Assert.Contains("List commands need AI", controller.LastOutcome.Session.Notice);
        Assert.False(controller.LastOutcome.Session.EnhancementUsed);
    }

    [Fact]
    public async Task ListCommandWithAi_AddsTheListRuleToTheModelRequest()
    {
        var (controller, settings, speech, ai, injector) = Create();
        settings.Current.General.VoiceCommandsEnabled = true;
        ai.Enhancer = new FakeEnhancer(_ => "- manzanas\n- peras\n- uvas");
        speech.Recognizer.Utterances.Add("lista con viñetas: manzanas, peras, uvas");

        await controller.ToggleAsync();
        await controller.ToggleAsync();

        var request = ai.Enhancer.LastRequest!;
        Assert.Contains("Formatting request", request.Text);
        Assert.Contains("bulleted list", request.Text);
        Assert.Contains("Do not invent", request.Text);
        Assert.Equal("- manzanas\n- peras\n- uvas", Assert.Single(injector.Injections).Text);
        Assert.Null(controller.LastOutcome!.Session.Notice);
    }

    [Fact]
    public async Task Journal_RecordsRecognitionModeAndPromptTermsButNeverAudio()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voiceflow-asr-mode-{Guid.NewGuid():N}.log");
        try
        {
            var journal = new TranscriptJournal(path);
            var (controller, settings, speech, _, _) = Create(journal: journal);
            settings.Current.General.SaveTranscripts = true;
            settings.Current.Speech.Language = "es-ES";
            settings.Current.Speech.LanguageMode = SpeechLanguageMode.Mixed;
            settings.Current.Ai.Vocabulary = ["Contoso"];
            speech.Recognizer.Utterances.Add("vamos a hacer deploy el martes");

            await controller.ToggleAsync();
            await controller.ToggleAsync();

            var text = File.ReadAllText(path);
            Assert.Contains("| asr mixed", text);
            Assert.Contains("| terms ", text);
            Assert.Contains("Contoso", text);
            Assert.Contains("deploy", text);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

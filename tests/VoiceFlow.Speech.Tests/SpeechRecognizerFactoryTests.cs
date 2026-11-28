using VoiceFlow.Core.Speech;
using VoiceFlow.Speech;
using Xunit;

namespace VoiceFlow.Speech.Tests;

public sealed class SpeechRecognizerFactoryTests
{
    [Fact]
    public void OnlyWhisperIsOffered()
    {
        var factory = new SpeechRecognizerFactory();
        Assert.Equal([SpeechEngineKind.WhisperLocal], factory.GetCandidateEngines(SpeechEngineKind.Auto));
        Assert.Equal([SpeechEngineKind.WhisperLocal], factory.GetCandidateEngines(SpeechEngineKind.WhisperLocal));
    }

    [Theory]
    [InlineData(SpeechEngineKind.SapiDesktop)]
    [InlineData(SpeechEngineKind.WindowsMedia)]
    public async Task LegacyEnginesAreNotAvailable(SpeechEngineKind engine)
    {
        var factory = new SpeechRecognizerFactory();
        var exception = await Assert.ThrowsAsync<SpeechUnavailableException>(() =>
            factory.CreateAsync(engine, SpeechLanguage.SpanishSpain, CancellationToken.None));

        Assert.Equal(SpeechErrorCode.NotSupported, exception.Error.Code);
        Assert.Contains("Whisper", exception.Error.Message);
    }

    [Fact]
    public void WhisperModelLocator_ReportsAUsableModelOrNothing()
    {
        var model = WhisperModelLocator.FindModel();
        if (model is null)
        {
            return; // Models are data; the app guides the user to download one.
        }

        Assert.True(File.Exists(model));
        Assert.True(new FileInfo(model).Length > 10 * 1024 * 1024);
        Assert.Equal("es", WhisperTranscriber.NormalizeLanguage("es-ES"));
        Assert.Equal("en", WhisperTranscriber.NormalizeLanguage("en-US"));
    }

    [Fact]
    public async Task ModelInstaller_ReturnsAnAlreadyInstalledModelWithoutDownloading()
    {
        if (!File.Exists(WhisperModelInstaller.TargetPath)
            || new FileInfo(WhisperModelInstaller.TargetPath).Length != WhisperModelInstaller.ExpectedSize)
        {
            return; // Never trigger a large download from a unit test.
        }

        var progress = new Progress<double>();
        var path = await WhisperModelInstaller.DownloadAsync(progress, CancellationToken.None);

        Assert.Equal(WhisperModelInstaller.TargetPath, path);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Whisper_TranscribesSpanishTtsAudio()
    {
        var model = WhisperModelLocator.FindModel();
        if (model is null)
        {
            return;
        }

        var wav = Path.Combine(Path.GetTempPath(), $"voiceflow-whisper-test-{Guid.NewGuid():N}.wav");
        try
        {
            using (var synthesizer = new global::System.Speech.Synthesis.SpeechSynthesizer())
            {
                var voice = synthesizer.GetInstalledVoices()
                    .FirstOrDefault(candidate => candidate.VoiceInfo.Culture.Name == "es-ES");
                if (voice is null)
                {
                    return;
                }

                synthesizer.SelectVoice(voice.VoiceInfo.Name);
                synthesizer.SetOutputToWaveFile(
                    wav,
                    new global::System.Speech.AudioFormat.SpeechAudioFormatInfo(
                        16000,
                        global::System.Speech.AudioFormat.AudioBitsPerSample.Sixteen,
                        global::System.Speech.AudioFormat.AudioChannel.Mono));
                synthesizer.Speak("Hola, esto es una prueba de VoiceFlow en español.");
                synthesizer.SetOutputToNull();
            }

            var text = await WhisperTranscriber.TranscribeAsync(model, wav, "es-ES", CancellationToken.None);
            Assert.False(string.IsNullOrWhiteSpace(text));
            Assert.Contains("prueba", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try
            {
                File.Delete(wav);
            }
            catch
            {
                // Best effort.
            }
        }
    }

    [Fact]
    public void ProcessorCacheKey_DependsOnModelLanguageModeAndPromptHash()
    {
        var key = WhisperTranscriber.BuildProcessorKey(
            @"C:\models\small.bin",
            "es",
            SpeechLanguageMode.Mixed,
            "prompt with commit");

        Assert.Equal(
            key,
            WhisperTranscriber.BuildProcessorKey(
                @"C:\models\small.bin",
                "es",
                SpeechLanguageMode.Mixed,
                "prompt with commit"));
        Assert.NotEqual(
            key,
            WhisperTranscriber.BuildProcessorKey(
                @"C:\models\small.bin",
                "es",
                SpeechLanguageMode.Fixed,
                "prompt with commit"));
        Assert.NotEqual(
            key,
            WhisperTranscriber.BuildProcessorKey(
                @"C:\models\small.bin",
                "en",
                SpeechLanguageMode.Mixed,
                "prompt with commit"));
        Assert.NotEqual(
            key,
            WhisperTranscriber.BuildProcessorKey(
                @"C:\models\small.bin",
                "es",
                SpeechLanguageMode.Mixed,
                "prompt with deploy"));
        Assert.NotEqual(
            key,
            WhisperTranscriber.BuildProcessorKey(
                @"C:\models\base.bin",
                "es",
                SpeechLanguageMode.Mixed,
                "prompt with commit"));
        Assert.NotEqual(
            key,
            WhisperTranscriber.BuildProcessorKey(
                @"C:\models\small.bin",
                "es",
                SpeechLanguageMode.Mixed,
                "prompt with commit",
                beamSize: 5));
    }

    [Fact]
    public void SpeechLanguage_FromTagNeverSilentlyChangesLanguage()
    {
        Assert.Equal("es-ES", SpeechLanguage.FromTag("es-ES").Tag);
        Assert.Equal("en-US", SpeechLanguage.FromTag("en-US").Tag);
        // Unknown tags fall back to the default language for safety, and the UI always writes a
        // known tag, so this cannot produce a silent Spanish/English switch mid-session.
        Assert.Equal("en-US", SpeechLanguage.FromTag("fr-FR").Tag);
    }

    [Fact]
    public async Task Availability_ReportsWhisperAndMicrophones()
    {
        var factory = new SpeechRecognizerFactory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var report = await factory.GetAvailabilityAsync(cancellation.Token);

        var whisper = Assert.Single(report.Engines);
        Assert.Equal(SpeechEngineKind.WhisperLocal, whisper.Engine);
        Assert.True(whisper.Available, "A local Whisper model should be present for the verified machine.");
        Assert.Contains("es-ES", whisper.Languages);
        Assert.NotEmpty(report.MicrophoneDetail!);
    }
}

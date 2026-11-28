using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Speech;
using Windows.Devices.Enumeration;

namespace VoiceFlow.Speech;

/// <summary>
/// Creates the single speech engine VoiceFlow supports: local Whisper (whisper.cpp). Everything runs
/// on this machine; no audio is uploaded.
/// </summary>
public sealed class SpeechRecognizerFactory(IAppLogger? logger = null) : ISpeechRecognizerFactory
{
    private readonly IAppLogger _logger = logger ?? NullAppLogger.Instance;

    public IReadOnlyList<SpeechEngineKind> GetCandidateEngines(SpeechEngineKind preference) =>
        new[] { SpeechEngineKind.WhisperLocal };

    public Task<ISpeechRecognizer> CreateAsync(
        SpeechEngineKind engine,
        SpeechLanguage language,
        CancellationToken cancellationToken)
    {
        if (engine != SpeechEngineKind.WhisperLocal)
        {
            throw new SpeechUnavailableException(new SpeechError(
                SpeechErrorCode.NotSupported,
                "Only local Whisper is available in this version of VoiceFlow."));
        }

        ISpeechRecognizer recognizer = new WhisperSpeechRecognizer(language, _logger);
        return Task.FromResult(recognizer);
    }

    public async Task<SpeechAvailabilityReport> GetAvailabilityAsync(CancellationToken cancellationToken)
    {
        var model = WhisperModelLocator.FindModel();
        var engine = new SpeechEngineStatus(
            SpeechEngineKind.WhisperLocal,
            "Whisper local (whisper.cpp)",
            model is not null,
            model is not null ? new[] { "en-US", "es-ES" } : Array.Empty<string>(),
            model is not null
                ? $"On-device model: {WhisperModelLocator.Describe(model)}. No audio leaves the machine."
                : "No model installed. Download it in Settings > Speech.");

        var microphonePresent = false;
        string? microphoneDetail;
        try
        {
            var devices = await DeviceInformation.FindAllAsync(DeviceClass.AudioCapture)
                .AsTask(cancellationToken)
                .ConfigureAwait(false);
            microphonePresent = devices.Count > 0;
            var names = devices
                .Select(device => string.IsNullOrWhiteSpace(device.Name) ? "(unnamed device)" : device.Name)
                .ToArray();
            microphoneDetail = devices.Count == 0
                ? "Windows reported no audio capture devices."
                : $"{devices.Count} capture device(s): {string.Join(", ", names)}";
        }
        catch (Exception ex)
        {
            microphoneDetail = "Could not enumerate microphones: " + ex.Message;
        }

        return new SpeechAvailabilityReport(
            new[] { engine },
            microphonePresent,
            microphoneDetail,
            "Whisper is fully on-device. No audio is sent to Microsoft or any AI provider.");
    }
}

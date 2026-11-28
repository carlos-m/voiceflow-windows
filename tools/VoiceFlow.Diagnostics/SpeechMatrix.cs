using System.Diagnostics;
using VoiceFlow.Core.Speech;
using VoiceFlow.Speech;

namespace VoiceFlow.Diagnostics;

/// <summary>Records a real microphone window with local Whisper and reports counts and latency only.</summary>
internal static class SpeechMatrix
{
    public static async Task<int> RunAsync()
    {
        using var report = new ReportWriter("whisper-check");
        report.AttachConsole();
        report.Line("# Whisper speech check");
        report.Line();

        var model = WhisperModelLocator.FindModel();
        if (model is null)
        {
            report.Item("FAIL", "whisper.model", "No model installed. Download it in Settings > Speech.");
            return 1;
        }

        report.Item("PASS", "whisper.model", WhisperModelLocator.Describe(model));
        report.Line("Live microphone, 7 seconds. Counts only; no transcript is stored.");
        report.Line();

        var factory = new SpeechRecognizerFactory();
        foreach (var language in SpeechLanguage.All)
        {
            var recognizer = await factory.CreateAsync(SpeechEngineKind.WhisperLocal, language, CancellationToken.None)
                .ConfigureAwait(false);
            var finals = 0;
            var characters = 0;
            recognizer.TextRecognized += (_, args) =>
            {
                if (args.IsFinal)
                {
                    finals++;
                    characters += args.Text.Length;
                }
            };

            var start = await recognizer.StartAsync(
                new SpeechSessionOptions(language, SpeechEngineKind.WhisperLocal),
                CancellationToken.None).ConfigureAwait(false);

            if (!start.Success)
            {
                report.Item("FAIL", $"whisper.{language.Tag}", start.Error?.ToString() ?? "start failed");
                await recognizer.DisposeAsync().ConfigureAwait(false);
                continue;
            }

            await Task.Delay(TimeSpan.FromSeconds(7)).ConfigureAwait(false);
            var stopwatch = Stopwatch.StartNew();
            try
            {
                await recognizer.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                stopwatch.Stop();
                await recognizer.DisposeAsync().ConfigureAwait(false);
            }

            report.Item(
                finals > 0 ? "PASS" : "INFO",
                $"whisper.{language.Tag}",
                $"{finals} final result(s), {characters} character(s), transcription+stop took {stopwatch.ElapsedMilliseconds} ms");
        }

        report.Line();
        report.Line($"Report: `{report.ReportPath}`");
        return 0;
    }
}

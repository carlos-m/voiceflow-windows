using System.Diagnostics;
using System.Speech.Synthesis;
using System.Text;
using VoiceFlow.Core.Speech;
using VoiceFlow.Speech;

namespace VoiceFlow.Diagnostics;

/// <summary>
/// Compares Whisper language handling for a synthetic Spanish sentence full of English technical
/// terms. It uses the installed Spanish SAPI voice (TTS, not a human recording), prints only that
/// authored sentence and stores no audio.
/// </summary>
internal static class AsrMixedBenchmark
{
    private const int SampleRate = 16_000;
    private const int BytesPerSecond = SampleRate * 2;
    private const string Phrase =
        "Voy a hacer commit de los cambios, luego deploy a producción y revisamos el QBR el martes.";
    private const int RunsPerVariant = 3;

    private static readonly string[] EnglishTerms = ["commit", "deploy", "QBR"];

    private static readonly string[] SpanishAnchors = ["cambios", "producción", "martes"];

    private sealed record Variant(
        string Name,
        SpeechLanguage Language,
        SpeechLanguageMode Mode,
        bool IncludeTerms);

    private sealed record Measurement(
        Variant Variant,
        string Text,
        int PreservedTerms,
        int SpanishAnchors,
        double AverageMilliseconds);

    public static async Task<int> RunAsync()
    {
        if (Environment.GetEnvironmentVariable("VOICEFLOW_ASR_CPU") == "1")
        {
            Whisper.net.LibraryLoader.RuntimeOptions.RuntimeLibraryOrder =
                [Whisper.net.LibraryLoader.RuntimeLibrary.Cpu];
        }

        using var report = new ReportWriter("asr-mixed");
        report.AttachConsole();
        report.Line("# Spanish/English technical dictation benchmark");
        report.Line();
        report.Line($"Phrase (synthetic SAPI speech, authored by this benchmark): \"{Phrase}\"");
        report.Line("The voice is text-to-speech, not a human recording. Use it as a first signal only.");
        report.Line();

        var model = WhisperModelLocator.FindModel();
        if (model is null)
        {
            report.Item("FAIL", "whisper.model", "No model installed. Download it in Settings > Speech.");
            return 1;
        }

        report.Item("PASS", "whisper.model", WhisperModelLocator.Describe(model));

        var pcm = Synthesize(Phrase);
        if (pcm is null)
        {
            report.Item("SKIP", "tts.voice", "No Spanish (es-ES) SAPI voice is installed.");
            return 0;
        }

        var wav = Path.Combine(Path.GetTempPath(), $"voiceflow-asr-mixed-{Guid.NewGuid():N}.wav");
        try
        {
            WriteWave(wav, pcm);
            report.Item("INFO", "audio", $"{pcm.Length / (double)BytesPerSecond:0.0} s of 16 kHz mono PCM");

            var terms = SpeechVocabulary.BuildPromptTerms(builtInTerms: SpeechVocabulary.BuiltInTerms);
            report.Item("INFO", "prompt-terms", $"{terms.Count} term(s): {string.Join(", ", terms)}");
            report.Line();

            // Warm the native runtime with the exact first variant.
            var first = new Variant("es + generic", SpeechLanguage.SpanishSpain, SpeechLanguageMode.Fixed, false);
            await RunOnceAsync(model, wav, first, terms, report, "warm-up").ConfigureAwait(false);

            var variants = new[]
            {
                first,
                new Variant("es + terms", SpeechLanguage.SpanishSpain, SpeechLanguageMode.Mixed, true),
                new Variant("auto + terms", SpeechLanguage.SpanishSpain, SpeechLanguageMode.Auto, true),
                new Variant("en reference", SpeechLanguage.EnglishUnitedStates, SpeechLanguageMode.Fixed, false),
            };

            var measurements = new List<Measurement>();
            foreach (var variant in variants)
            {
                var texts = new List<string>();
                var times = new List<long>();

                // The first call after a mode change rebuilds the processor; exclude it from timings.
                await RunOnceAsync(model, wav, variant, terms, report, "processor warm-up").ConfigureAwait(false);

                for (var run = 0; run < RunsPerVariant; run++)
                {
                    var watch = Stopwatch.StartNew();
                    var text = await TranscribeAsync(model, wav, variant, terms).ConfigureAwait(false);
                    watch.Stop();
                    texts.Add(text);
                    times.Add(watch.ElapsedMilliseconds);
                }

                var best = texts
                    .OrderByDescending(text => PreservedTerms(text))
                    .ThenByDescending(text => Anchors(text))
                    .First();
                var measurement = new Measurement(
                    variant,
                    best,
                    PreservedTerms(best),
                    Anchors(best),
                    times.Average());
                measurements.Add(measurement);

                report.Section(variant.Name);
                report.Item(
                    measurement.PreservedTerms == EnglishTerms.Length ? "PASS" : "WARN",
                    "english-terms",
                    $"{measurement.PreservedTerms}/{EnglishTerms.Length} preserved ({string.Join(", ", EnglishTerms)})");
                report.Item(
                    measurement.SpanishAnchors >= 2 ? "PASS" : "WARN",
                    "spanish-anchors",
                    $"{measurement.SpanishAnchors}/{SpanishAnchors.Length} ({string.Join(", ", SpanishAnchors)})");
                report.Item("INFO", "latency", $"{measurement.AverageMilliseconds:0} ms average over {RunsPerVariant} run(s)");
                report.Line();
                report.Line("```text");
                report.Line(best);
                report.Line("```");
            }

            report.Section("Summary");
            report.Line("| Variant | English terms kept | Spanish anchors | Latency |");
            report.Line("| --- | --- | --- | --- |");
            foreach (var measurement in measurements)
            {
                report.Line(
                    $"| {measurement.Variant.Name} | {measurement.PreservedTerms}/{EnglishTerms.Length} | "
                    + $"{measurement.SpanishAnchors}/{SpanishAnchors.Length} | {measurement.AverageMilliseconds:0} ms |");
            }

            report.Line();
            report.Line(
                "Limitation: the audio is synthetic TTS with Spanish phonetics. It does not prove behaviour "
                + "with a human voice, a real accent or a different microphone. Validate with a real recording "
                + "before changing the product default.");
            report.Line();
            report.Line($"Report: `{report.ReportPath}`");
            return 0;
        }
        finally
        {
            TryDelete(wav);
        }
    }

    private static async Task RunOnceAsync(
        string model,
        string wav,
        Variant variant,
        IReadOnlyList<string> terms,
        ReportWriter report,
        string label)
    {
        var watch = Stopwatch.StartNew();
        var text = await TranscribeAsync(model, wav, variant, terms).ConfigureAwait(false);
        watch.Stop();
        report.Item(
            "INFO",
            $"{variant.Name} · {label}",
            $"{watch.ElapsedMilliseconds} ms, {text.Length} characters, {PreservedTerms(text)}/{EnglishTerms.Length} English terms");
    }

    private static Task<string> TranscribeAsync(
        string model,
        string wav,
        Variant variant,
        IReadOnlyList<string> terms) =>
        WhisperTranscriber.TranscribeAsync(
            model,
            wav,
            variant.Language.Tag,
            CancellationToken.None,
            variant.Mode,
            variant.IncludeTerms ? terms : null);

    private static int PreservedTerms(string text)
    {
        var haystack = text.ToLowerInvariant();
        return EnglishTerms.Count(term => ContainsWord(haystack, term.ToLowerInvariant()));
    }

    private static int Anchors(string text)
    {
        var haystack = text.ToLowerInvariant();
        return SpanishAnchors.Count(anchor => ContainsWord(haystack, anchor));
    }

    private static bool ContainsWord(string haystack, string word)
    {
        var index = 0;
        while ((index = haystack.IndexOf(word, index, StringComparison.Ordinal)) >= 0)
        {
            var before = index == 0 || !char.IsLetterOrDigit(haystack[index - 1]);
            var end = index + word.Length;
            var after = end >= haystack.Length || !char.IsLetterOrDigit(haystack[end]);
            if (before && after)
            {
                return true;
            }

            index = end;
        }

        return false;
    }

    private static byte[]? Synthesize(string text)
    {
        using var synthesizer = new SpeechSynthesizer();
        var voice = synthesizer.GetInstalledVoices()
            .FirstOrDefault(candidate => candidate.VoiceInfo.Culture.Name == "es-ES");
        if (voice is null)
        {
            return null;
        }

        synthesizer.SelectVoice(voice.VoiceInfo.Name);
        using var stream = new MemoryStream();
        synthesizer.SetOutputToAudioStream(
            stream,
            new global::System.Speech.AudioFormat.SpeechAudioFormatInfo(
                16000,
                global::System.Speech.AudioFormat.AudioBitsPerSample.Sixteen,
                global::System.Speech.AudioFormat.AudioChannel.Mono));
        synthesizer.Speak(text);
        synthesizer.SetOutputToNull();
        return stream.ToArray();
    }

    private static void WriteWave(string path, byte[] pcm)
    {
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + pcm.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(SampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(pcm.Length);
        writer.Write(pcm);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Best effort.
        }
    }
}

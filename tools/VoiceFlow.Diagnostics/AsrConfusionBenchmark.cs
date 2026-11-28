using System.Diagnostics;
using System.Speech.Synthesis;
using System.Text;
using VoiceFlow.Core.Speech;
using VoiceFlow.Speech;

namespace VoiceFlow.Diagnostics;

/// <summary>
/// Reproduces the "corrigió → corrió" recognition failure on a synthetic Spanish sentence and compares
/// model size and decoding strategy. The audio is TTS plus a deliberately degraded copy (low-pass and
/// noise) that emulates a room microphone; it is a controlled signal, not the user's real voice.
/// </summary>
internal static class AsrConfusionBenchmark
{
    private const int SampleRate = 16_000;
    private const int BytesPerSecond = SampleRate * 2;
    private const int RunsPerVariant = 3;

    private const string Phrase =
        "Sí, revisa el último mensaje y compara lo que dije con lo que se corrigió, con lo que salió.";

    private sealed record Candidate(string Name, string Path);
    private sealed record Measurement(
        string Audio,
        string Model,
        int? BeamSize,
        string Text,
        bool HasCorrigio,
        bool HasCorrio,
        double AverageMilliseconds);

    public static async Task<int> RunAsync(string? wavPath = null)
    {
        if (Environment.GetEnvironmentVariable("VOICEFLOW_ASR_CPU") == "1")
        {
            Whisper.net.LibraryLoader.RuntimeOptions.RuntimeLibraryOrder =
                [Whisper.net.LibraryLoader.RuntimeLibrary.Cpu];
        }

        using var report = new ReportWriter("asr-corrigio");
        report.AttachConsole();
        report.Line("# \"corrigió\" vs \"corrió\" recognition benchmark");
        report.Line();
        report.Line($"Phrase (synthetic SAPI speech, authored by this benchmark): \"{Phrase}\"");
        report.Line("Clean TTS and a degraded copy (low-pass + noise) stand in for a real microphone.");
        report.Line("This does not reproduce the user's voice; it only isolates model size and decoding.");
        report.Line();

        var models = FindModels();
        if (models.Count == 0)
        {
            report.Item("FAIL", "whisper.model", "No model installed. Download one in Settings > Speech.");
            return 1;
        }

        foreach (var model in models)
        {
            report.Item("INFO", "model", WhisperModelLocator.Describe(model.Path));
        }

        var clean = Synthesize(Phrase, rate: 0);
        if (clean is null && wavPath is null)
        {
            report.Item("SKIP", "tts.voice", "No Spanish (es-ES) SAPI voice is installed.");
            return 0;
        }

        // Fast speech is the mechanism that merges "corrigió" /ko.riˈxjo/ into "corrió" /koˈrjo/:
        // the unstressed "i" and the fricative lose energy. Rate 4 pushes the TTS voice that way.
        var fast = Synthesize(Phrase, rate: 4) ?? clean ?? [];
        (string Name, byte[] Pcm)[] audios;
        if (wavPath is not null)
        {
            audios = [("real recording", ReadWavePcm(wavPath))];
        }
        else
        {
            audios =
            [
                ("clean tts", clean!),
                ("fast tts (rate 4)", fast),
                ("fast + degraded (12 dB SNR)", Degrade(fast, snrDb: 12.0)),
            ];
        }

        var terms = SpeechVocabulary.BuildPromptTerms(builtInTerms: SpeechVocabulary.BuiltInTerms);
        report.Item("INFO", "prompt-terms", $"{terms.Count} term(s), mixed mode, es-ES");
        report.Line();

        var measurements = new List<Measurement>();
        foreach (var audio in audios)
        {
            var wav = Path.Combine(Path.GetTempPath(), $"voiceflow-corrigio-{Guid.NewGuid():N}.wav");
            try
            {
                WriteWave(wav, audio.Pcm);
                report.Item("INFO", "audio", $"{audio.Name}, {audio.Pcm.Length / (double)BytesPerSecond:0.0} s");

                foreach (var model in models)
                {
                    foreach (var beam in new int?[] { null, 5 })
                    {
                        var label = $"{Path.GetFileName(model.Path)} · {(beam is null ? "greedy" : $"beam {beam}")}";

                        // The first call builds the processor and the native model; exclude it.
                        await TranscribeAsync(model.Path, wav, terms, beam).ConfigureAwait(false);

                        var texts = new List<string>();
                        var times = new List<long>();
                        for (var run = 0; run < RunsPerVariant; run++)
                        {
                            var watch = Stopwatch.StartNew();
                            texts.Add(await TranscribeAsync(model.Path, wav, terms, beam).ConfigureAwait(false));
                            watch.Stop();
                            times.Add(watch.ElapsedMilliseconds);
                        }

                        var best = texts
                            .OrderByDescending(text => HasWord(text, "corrigió"))
                            .ThenByDescending(text => text.Length)
                            .First();
                        var measurement = new Measurement(
                            audio.Name,
                            Path.GetFileName(model.Path),
                            beam,
                            best,
                            HasWord(best, "corrigió"),
                            HasWord(best, "corrió"),
                            times.Average());
                        measurements.Add(measurement);

                        report.Line();
                        report.Line($"### {audio.Name} · {label}");
                        report.Line();
                        report.Item(
                            measurement.HasCorrigio ? "PASS" : "FAIL",
                            "target-word",
                            $"corrigió={measurement.HasCorrigio}, corrió={measurement.HasCorrio}");
                        report.Item("INFO", "latency", $"{measurement.AverageMilliseconds:0} ms average over {RunsPerVariant} run(s)");
                        report.Item("INFO", "variants", $"{texts.Distinct(StringComparer.Ordinal).Count()} distinct of {texts.Count} run(s)");
                        report.Line("```text");
                        report.Line(best);
                        report.Line("```");
                    }
                }
            }
            finally
            {
                TryDelete(wav);
            }
        }

        report.Section("Summary");
        report.Line("| Audio | Model | Decoding | corrigió | corrió | Latency |");
        report.Line("| --- | --- | --- | --- | --- | --- |");
        foreach (var measurement in measurements)
        {
            report.Line(
                $"| {measurement.Audio} | {measurement.Model} | "
                + $"{(measurement.BeamSize is null ? "greedy" : $"beam {measurement.BeamSize}")} | "
                + $"{(measurement.HasCorrigio ? "yes" : "no")} | {(measurement.HasCorrio ? "yes" : "no")} | "
                + $"{measurement.AverageMilliseconds:0} ms |");
        }

        report.Line();
        report.Line(
            "Limitation: synthetic TTS does not carry the speaker's accent, speed or room noise. "
            + "Use the result to choose a candidate, then validate with a real recording.");
        report.Line();
        report.Line($"Report: `{report.ReportPath}`");
        return measurements.Any(measurement => measurement.HasCorrigio) ? 0 : 1;
    }

    private static List<Candidate> FindModels()
    {
        var candidates = new List<Candidate>();
        var directories = WhisperModelLocator.SearchDirectories().ToArray();
        var overrides = new (string Name, string File)[]
        {
            ("small q5_1", "ggml-small-q5_1.bin"),
            ("medium q5_0", "ggml-medium-q5_0.bin"),
        };

        foreach (var value in overrides)
        {
            foreach (var directory in directories)
            {
                var path = Path.Combine(directory, value.File);
                if (File.Exists(path) && new FileInfo(path).Length > 10 * 1024 * 1024)
                {
                    candidates.Add(new Candidate(value.Name, path));
                    break;
                }
            }
        }

        return candidates;
    }

    private static Task<string> TranscribeAsync(
        string model,
        string wav,
        IReadOnlyList<string> terms,
        int? beamSize) =>
        WhisperTranscriber.TranscribeAsync(
            model,
            wav,
            "es-ES",
            CancellationToken.None,
            SpeechLanguageMode.Mixed,
            terms,
            beamSize);

    private static bool HasWord(string text, string word)
    {
        var haystack = text.ToLowerInvariant();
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

    /// <summary>
    /// Second-order low-pass at ~3.8 kHz plus white noise at the requested SNR. It removes the
    /// high-frequency burst that distinguishes the fricative in "corrigió" and leaves the same
    /// ambiguity a laptop microphone introduces.
    /// </summary>
    private static byte[] Degrade(byte[] pcm, double snrDb)
    {
        var samples = new short[pcm.Length / 2];
        Buffer.BlockCopy(pcm, 0, samples, 0, pcm.Length);

        var filtered = new double[samples.Length];
        const double cutoff = 3800.0;
        var rc = 1.0 / (2 * Math.PI * cutoff);
        var dt = 1.0 / SampleRate;
        var alpha = dt / (rc + dt);
        var x1 = 0.0;
        var x2 = 0.0;
        var y1 = 0.0;
        var y2 = 0.0;
        for (var index = 0; index < samples.Length; index++)
        {
            var x = samples[index] / 32768.0;
            var y = y1 + alpha * (x + x1) - alpha * y2;
            x2 = x1;
            x1 = x;
            y2 = y1;
            y1 = y;
            filtered[index] = y;
        }

        var signalPower = filtered.Sum(value => value * value) / Math.Max(1, filtered.Length);
        var noisePower = signalPower / Math.Pow(10, snrDb / 10.0);
        var noiseAmplitude = Math.Sqrt(noisePower) * 3.0;
        var random = new Random(17);

        var output = new short[samples.Length];
        for (var index = 0; index < samples.Length; index++)
        {
            var noise = (random.NextDouble() * 2 - 1) * noiseAmplitude;
            var value = Math.Clamp(filtered[index] + noise, -1.0, 1.0);
            output[index] = (short)(value * 32767);
        }

        var result = new byte[output.Length * 2];
        Buffer.BlockCopy(output, 0, result, 0, result.Length);
        return result;
    }

    /// <summary>
    /// Reads the PCM payload of a 16 kHz mono 16-bit WAV (the format the recorder writes) and rejects
    /// anything else with a clear message instead of transcribing the wrong bytes.
    /// </summary>
    private static byte[] ReadWavePcm(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length < 44
            || Encoding.ASCII.GetString(bytes, 0, 4) != "RIFF"
            || Encoding.ASCII.GetString(bytes, 8, 4) != "WAVE")
        {
            throw new InvalidDataException("Not a RIFF/WAVE file: " + path);
        }

        var offset = 12;
        var channels = 0;
        var sampleRate = 0;
        var bits = 0;
        while (offset + 8 <= bytes.Length)
        {
            var id = Encoding.ASCII.GetString(bytes, offset, 4);
            var size = BitConverter.ToInt32(bytes, offset + 4);
            var body = offset + 8;
            if (id == "fmt " && size >= 16)
            {
                channels = BitConverter.ToInt16(bytes, body + 2);
                sampleRate = BitConverter.ToInt32(bytes, body + 4);
                bits = BitConverter.ToInt16(bytes, body + 14);
            }
            else if (id == "data")
            {
                if (channels != 1 || sampleRate != SampleRate || bits != 16)
                {
                    throw new InvalidDataException(
                        $"Expected 16 kHz mono 16-bit PCM, found {sampleRate} Hz, {channels} channel(s), {bits}-bit.");
                }

                var length = Math.Min(size, bytes.Length - body);
                var pcm = new byte[length];
                Buffer.BlockCopy(bytes, body, pcm, 0, length);
                return pcm;
            }

            offset = body + size + (size % 2);
        }

        throw new InvalidDataException("No data chunk found: " + path);
    }

    private static byte[]? Synthesize(string text, int rate)
    {
        using var synthesizer = new SpeechSynthesizer();
        var voice = synthesizer.GetInstalledVoices()
            .FirstOrDefault(candidate => candidate.VoiceInfo.Culture.Name == "es-ES");
        if (voice is null)
        {
            return null;
        }

        synthesizer.SelectVoice(voice.VoiceInfo.Name);
        synthesizer.Rate = Math.Clamp(rate, -10, 10);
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

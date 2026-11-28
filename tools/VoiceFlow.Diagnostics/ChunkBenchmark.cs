using System.Diagnostics;
using System.Speech.Synthesis;
using System.Text;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Speech;

namespace VoiceFlow.Diagnostics;

/// <summary>
/// Measures the incremental (chunked) transcription path against one-shot transcription using
/// synthesized speech. Reports timings only; the transcript text is never written anywhere.
/// </summary>
internal static class ChunkBenchmark
{
    private const int SampleRate = 16_000;
    private const int BytesPerSecond = SampleRate * 2;

    public static async Task<int> RunAsync()
    {
        if (Environment.GetEnvironmentVariable("VOICEFLOW_ASR_CPU") == "1")
        {
            Whisper.net.LibraryLoader.RuntimeOptions.RuntimeLibraryOrder =
                [Whisper.net.LibraryLoader.RuntimeLibrary.Cpu];
        }

        using var report = new ReportWriter("chunk-benchmark");
        report.AttachConsole();
        report.Line("# Incremental transcription benchmark");
        report.Line();

        var model = WhisperModelLocator.FindModel();
        if (model is null)
        {
            report.Item("FAIL", "whisper.model", "No model installed. Download it in Settings > Speech.");
            return 1;
        }

        report.Item("PASS", "whisper.model", WhisperModelLocator.Describe(model));

        var speech = Synthesize("Esta es una prueba de dictado largo con VoiceFlow. "
            + "Quiero comprobar que la transcripción por fragmentos no parte palabras y que el texto "
            + "completo se envía después al modelo de corrección. Incluyo números como cuarenta y dos "
            + "y nombres como Barcelona y Madrid.");
        if (speech is null)
        {
            report.Item("SKIP", "tts.voice", "No Spanish SAPI voice is installed.");
            return 0;
        }

        // Three utterances separated by real 1.2 s pauses: every pause is a valid chunk boundary.
        // The trailing 5 s utterance has no pause after it, so the measured "wait after Stop" is the
        // last fragment that a real user would still be speaking when they press the shortcut.
        var silence = new byte[BytesPerSecond * 12 / 10];
        var pcm = new MemoryStream();
        for (var i = 0; i < 3; i++)
        {
            pcm.Write(speech);
            pcm.Write(silence);
        }

        pcm.Write(speech.AsSpan(0, Math.Min(speech.Length, BytesPerSecond * 5)));

        var audio = pcm.ToArray();
        report.Item("INFO", "audio", $"{audio.Length / (double)BytesPerSecond:0.0} s of synthesized speech with 1.2 s pauses");
        report.Line("Warming up the native runtime (this is not measured)...");

        var empty = Path.Combine(Path.GetTempPath(), $"voiceflow-bench-warm-{Guid.NewGuid():N}.wav");
        try
        {
            WriteWave(empty, new byte[BytesPerSecond]);
            await WhisperTranscriber.WarmUpAsync(model, "es-ES", NullAppLogger.Instance, CancellationToken.None)
                .ConfigureAwait(false);
        }
        finally
        {
            TryDelete(empty);
        }

        report.Line();

        // Baseline: one transcription of the whole recording.
        var fullPath = Path.Combine(Path.GetTempPath(), $"voiceflow-bench-full-{Guid.NewGuid():N}.wav");
        var chunkPaths = new List<string>();
        try
        {
            WriteWave(fullPath, audio);
            var oneShot = Stopwatch.StartNew();
            var fullText = await WhisperTranscriber.TranscribeAsync(model, fullPath, "es-ES", CancellationToken.None)
                .ConfigureAwait(false);
            oneShot.Stop();

            // Incremental: the same audio through the real chunker, chunk by chunk.
            var chunker = new AudioChunker();
            var chunks = new List<byte[]>();
            var block = BytesPerSecond / 10;
            for (var offset = 0; offset + block <= audio.Length; offset += block)
            {
                var blockRms = Rms(audio.AsSpan(offset, block));
                chunks.AddRange(chunker.Append(audio.AsSpan(offset, block), blockRms));
            }

            var tail = chunker.Flush();
            var chunkMs = new List<long>();
            var transcript = new StringBuilder();
            foreach (var chunk in chunks)
            {
                var path = Path.Combine(Path.GetTempPath(), $"voiceflow-bench-chunk-{Guid.NewGuid():N}.wav");
                chunkPaths.Add(path);
                WriteWave(path, chunk);
                var watch = Stopwatch.StartNew();
                var text = await WhisperTranscriber
                    .TranscribeAsync(model, path, "es-ES", CancellationToken.None)
                    .ConfigureAwait(false);
                if (transcript.Length > 0)
                {
                    transcript.Append(' ');
                }

                transcript.Append(text);
                chunkMs.Add(watch.ElapsedMilliseconds);
                report.Item("INFO", "chunk", $"{chunk.Length / (double)BytesPerSecond:0.0} s -> {text.Length} characters in {watch.ElapsedMilliseconds} ms");
            }

            long tailMs = 0;
            var tailSeconds = 0.0;
            if (tail is { Length: > 0 })
            {
                var path = Path.Combine(Path.GetTempPath(), $"voiceflow-bench-tail-{Guid.NewGuid():N}.wav");
                chunkPaths.Add(path);
                WriteWave(path, tail);
                var watch = Stopwatch.StartNew();
                var text = await WhisperTranscriber
                    .TranscribeAsync(model, path, "es-ES", CancellationToken.None)
                    .ConfigureAwait(false);
                if (transcript.Length > 0)
                {
                    transcript.Append(' ');
                }

                transcript.Append(text);
                tailMs = watch.ElapsedMilliseconds;
                tailSeconds = tail.Length / (double)BytesPerSecond;
                report.Item("INFO", "tail", $"{tailSeconds:0.0} s -> {text.Length} characters in {tailMs} ms");
            }

            report.Line("## Results (Vulkan if available, CPU otherwise)");
            report.Line();
            report.Line("| Path | Chunks | Time |");
            report.Line("| --- | --- | --- |");
            report.Line($"| One-shot transcription of {audio.Length / (double)BytesPerSecond:0.0} s | 1 | **{oneShot.ElapsedMilliseconds} ms** |");
            report.Line($"| All chunks in the background (total CPU/GPU work) | {chunks.Count} | {chunkMs.Sum()} ms ({string.Join(" + ", chunkMs)} ms) |");
            report.Line($"| **Wait after Stop (last fragment only)** | {chunks.Count} already done | **{tailMs} ms** |");
            report.Line();
            report.Item(
                "INFO",
                "runtime",
                WhisperTranscriber.LoadedRuntime);
            report.Item(
                "INFO",
                "text",
                $"one-shot {fullText.Length} characters, incremental {transcript.Length} characters");

            // Synthetic speech authored by this benchmark, so printing it retains no user data.
            Console.WriteLine("--- Synthetic one-shot transcript ---");
            Console.WriteLine(fullText);
            Console.WriteLine("--- Synthetic incremental transcript ---");
            Console.WriteLine(transcript.ToString());
        }
        finally
        {
            TryDelete(fullPath);
            foreach (var path in chunkPaths)
            {
                TryDelete(path);
            }
        }

        report.Line();
        report.Line($"Report: `{report.ReportPath}`");
        return 0;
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

        // SetOutputToAudioStream writes raw PCM in the requested 16 kHz mono format.
        return stream.ToArray();
    }

    private static double Rms(ReadOnlySpan<byte> pcm)
    {
        double sum = 0;
        var samples = pcm.Length / 2;
        for (var i = 0; i < samples; i++)
        {
            var sample = BitConverter.ToInt16(pcm[(i * 2)..]);
            sum += sample * (double)sample;
        }

        return samples == 0 ? 0 : Math.Sqrt(sum / samples) / 32768.0;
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

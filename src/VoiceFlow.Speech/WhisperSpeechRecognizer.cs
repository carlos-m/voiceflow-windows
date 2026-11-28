using System.Collections.Concurrent;
using System.Text;
using NAudio.Wave;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Speech;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace VoiceFlow.Speech;

/// <summary>
/// Fully on-device Whisper recognition. It records 16 kHz mono PCM with NAudio and, for dictations
/// longer than ~20 s, transcribes completed chunks at natural pauses while the user keeps speaking.
/// The remaining tail is transcribed on stop and the full text goes to the AI stage in one piece.
/// No audio leaves the machine.
/// </summary>
public sealed class WhisperSpeechRecognizer : ISpeechRecognizer, IAudioLevelSource
{
    private readonly SpeechLanguage _language;
    private readonly IAppLogger _logger;
    private readonly string _modelPath;
    private readonly object _gate = new();
    private readonly object _chunkResultsGate = new();
    private readonly Dictionary<int, string> _chunkResults = new();
    private SpeechLanguageMode _languageMode = SpeechLanguageMode.Fixed;
    private IReadOnlyList<string> _promptTerms = Array.Empty<string>();
    private string? _archivePath;

    private WaveInEvent? _waveIn;
    private WaveFileWriter? _writer;
    private string? _tempPath;
    private string? _sessionDirectory;
    private TaskCompletionSource<bool>? _recordingStopped;
    private AudioChunker? _chunker;
    private BlockingCollection<ChunkJob>? _chunkQueue;
    private Task? _chunkWorker;
    private CancellationTokenSource? _chunkWorkerCts;
    private volatile bool _running;
    private volatile bool _chunkFailed;
    private int _chunkIndex;
    private bool _disposed;
    private long _lastLevelTick;

    public WhisperSpeechRecognizer(SpeechLanguage language, IAppLogger? logger = null)
    {
        _language = language ?? throw new ArgumentNullException(nameof(language));
        _logger = logger ?? NullAppLogger.Instance;
        _modelPath = WhisperModelLocator.FindModel() ?? string.Empty;
    }

    public SpeechEngineKind Engine => SpeechEngineKind.WhisperLocal;

    public SpeechLanguage Language => _language;

    public bool IsRunning => _running;

    public event EventHandler<SpeechTextEventArgs>? TextRecognized;

    public event EventHandler<SpeechErrorEventArgs>? ErrorOccurred;

    public event EventHandler<float>? AudioLevelChanged;

    public Task<SpeechStartResult> StartAsync(SpeechSessionOptions options, CancellationToken cancellationToken)
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WhisperSpeechRecognizer));
        }

        _languageMode = options.LanguageMode;
        _promptTerms = options.PromptTerms;
        _archivePath = options.ArchivePath;

        if (string.IsNullOrEmpty(_modelPath))
        {
            return Failure(
                SpeechErrorCode.NotSupported,
                "The local Whisper model is not installed.",
                "Download it in Settings > Speech (about 181 MB).");
        }

        lock (_gate)
        {
            if (_running)
            {
                return Task.FromResult(new SpeechStartResult(
                    false,
                    Engine,
                    _language,
                    new SpeechError(SpeechErrorCode.AlreadyRunning, "Speech recognition is already running.")));
            }
        }

        string? sessionDirectory = null;
        string? tempPath = null;
        WaveInEvent? waveIn = null;
        WaveFileWriter? writer = null;
        BlockingCollection<ChunkJob>? queue = null;
        CancellationTokenSource? workerCts = null;
        Task? worker = null;

        try
        {
            sessionDirectory = Path.Combine(Path.GetTempPath(), "VoiceFlow", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(sessionDirectory);
            tempPath = Path.Combine(sessionDirectory, "session.wav");

            waveIn = new WaveInEvent
            {
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 100,
                NumberOfBuffers = 4,
            };
            writer = new WaveFileWriter(tempPath, waveIn.WaveFormat);
            var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            queue = new BlockingCollection<ChunkJob>();
            workerCts = new CancellationTokenSource();
            var chunker = new AudioChunker();

            waveIn.DataAvailable += (_, args) =>
            {
                if (args.BytesRecorded <= 0)
                {
                    return;
                }

                var rms = CalculateRms(args.Buffer, args.BytesRecorded);
                List<byte[]>? completed = null;

                lock (_gate)
                {
                    _writer?.Write(args.Buffer, 0, args.BytesRecorded);
                    var chunks = chunker.Append(args.Buffer.AsSpan(0, args.BytesRecorded), rms);
                    if (chunks.Count > 0)
                    {
                        completed = chunks.ToList();
                    }
                }

                if (completed is not null)
                {
                    foreach (var chunk in completed)
                    {
                        EnqueueChunk(chunk);
                    }
                }

                var now = Environment.TickCount64;
                if (now - _lastLevelTick >= 50)
                {
                    _lastLevelTick = now;
                    AudioLevelChanged?.Invoke(this, LevelFromRms(rms));
                }
            };
            waveIn.RecordingStopped += (_, args) =>
            {
                if (args.Exception is not null)
                {
                    _logger.Warn("Whisper recording stopped with an error.", args.Exception);
                }

                stopped.TrySetResult(args.Exception is null);
            };

            lock (_gate)
            {
                _waveIn = waveIn;
                _writer = writer;
                _tempPath = tempPath;
                _sessionDirectory = sessionDirectory;
                _recordingStopped = stopped;
                _chunker = chunker;
                _chunkQueue = queue;
                _chunkWorkerCts = workerCts;
                _running = true;
                _chunkFailed = false;
                _chunkIndex = 0;
                lock (_chunkResultsGate)
                {
                    _chunkResults.Clear();
                }

                worker = Task.Run(() => ProcessChunksAsync(queue, workerCts.Token));
                _chunkWorker = worker;
            }

            _logger.Info("Whisper capture opening the default microphone...");
            waveIn.StartRecording();

            // Load the model while the user is speaking so Stop does not pay the load cost.
            _ = PrepareModelAsync();

            _logger.Info(
                $"Whisper capture started for {_language.Tag} ({SpeechVocabulary.ModeName(_languageMode)} mode, "
                + $"{_promptTerms.Count} decoder term(s)) using {WhisperModelLocator.Describe(_modelPath)}.");
            return Task.FromResult(new SpeechStartResult(true, Engine, _language));
        }
        catch (Exception ex)
        {
            try
            {
                workerCts?.Cancel();
                queue?.CompleteAdding();
            }
            catch
            {
                // Best effort.
            }

            lock (_gate)
            {
                _running = false;
                _waveIn = null;
                _writer = null;
                _tempPath = null;
                _sessionDirectory = null;
                _recordingStopped = null;
                _chunker = null;
                _chunkQueue = null;
                _chunkWorker = null;
                _chunkWorkerCts = null;
            }

            waveIn?.Dispose();
            writer?.Dispose();
            TryDeleteDirectory(sessionDirectory);

            var error = MapStartFailure(ex);
            _logger.Warn($"Whisper capture failed to start: {error}", ex);
            return Task.FromResult(new SpeechStartResult(false, Engine, _language, error));
        }
    }

    public async Task<string> StopAsync(CancellationToken cancellationToken)
    {
        WaveInEvent? waveIn;
        WaveFileWriter? writer;
        string? tempPath;
        string? sessionDirectory;
        TaskCompletionSource<bool>? stopped;
        AudioChunker? chunker;

        lock (_gate)
        {
            if (!_running)
            {
                return string.Empty;
            }

            _running = false;
            waveIn = _waveIn;
            writer = _writer;
            tempPath = _tempPath;
            sessionDirectory = _sessionDirectory;
            stopped = _recordingStopped;
            chunker = _chunker;
        }

        try
        {
            waveIn?.StopRecording();
        }
        catch (Exception ex)
        {
            _logger.Debug($"Stopping Whisper capture failed: {ex.GetType().Name}");
        }

        if (stopped is not null)
        {
            await Task.WhenAny(stopped.Task, Task.Delay(TimeSpan.FromSeconds(3), cancellationToken))
                .ConfigureAwait(false);
        }

        // Keep the writer attached until RecordingStopped has fired so the final buffer is not lost.
        lock (_gate)
        {
            if (ReferenceEquals(_waveIn, waveIn))
            {
                _waveIn = null;
                _writer = null;
            }
        }

        waveIn?.Dispose();
        writer?.Dispose();

        var tail = chunker is null ? null : FlushChunker(chunker);
        if (tail is { Length: > 0 })
        {
            EnqueueChunk(tail);
        }

        var queue = _chunkQueue;
        var worker = _chunkWorker;
        queue?.CompleteAdding();
        if (worker is not null)
        {
            try
            {
                await worker.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Cancellation is handled by CancelAsync.
            }
            catch (Exception ex)
            {
                _logger.Warn("A Whisper chunk worker stopped with an error.", ex);
                _chunkFailed = true;
            }
        }

        try
        {
            if (string.IsNullOrEmpty(tempPath) || !File.Exists(tempPath))
            {
                return string.Empty;
            }

            if (new FileInfo(tempPath).Length < 8000)
            {
                return string.Empty;
            }

            ArchiveLastAudio(tempPath);

            string text;
            if (_chunkFailed)
            {
                _logger.Warn("Chunked transcription failed; retrying the full recording once.");
                try
                {
                    text = await WhisperTranscriber
                        .TranscribeAsync(
                            _modelPath,
                            tempPath,
                            _language.Tag,
                            cancellationToken,
                            _languageMode,
                            _promptTerms)
                        .ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.Error("Full-recording fallback failed; keeping completed chunks.", ex);
                    text = JoinChunks();
                }
            }
            else
            {
                text = JoinChunks();
            }

            text = text.Trim();
            if (text.Length > 0)
            {
                _logger.Info(
                    $"Whisper produced {text.Length} character(s) for {_language.Tag} "
                    + $"({SpeechVocabulary.ModeName(_languageMode)} mode) from {Math.Max(1, _chunkIndex)} chunk(s).");
                TextRecognized?.Invoke(this, new SpeechTextEventArgs(text, 1.0, isFinal: true));
            }
            else
            {
                _logger.Info("Whisper produced no text.");
            }

            return text;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error("Whisper transcription failed.", ex);
            ErrorOccurred?.Invoke(this, new SpeechErrorEventArgs(new SpeechError(
                SpeechErrorCode.RecognitionFailed,
                "Local Whisper could not transcribe the audio: " + ex.Message)));
            return string.Empty;
        }
        finally
        {
            TryDeleteDirectory(sessionDirectory);
            lock (_gate)
            {
                _tempPath = null;
                _sessionDirectory = null;
                _recordingStopped = null;
                _chunker = null;
                _chunkQueue = null;
                _chunkWorker = null;
                _chunkWorkerCts?.Dispose();
                _chunkWorkerCts = null;
            }
        }
    }

    public async Task CancelAsync(CancellationToken cancellationToken)
    {
        WaveInEvent? waveIn;
        WaveFileWriter? writer;
        string? sessionDirectory;
        BlockingCollection<ChunkJob>? queue;
        Task? worker;
        CancellationTokenSource? workerCts;

        lock (_gate)
        {
            _running = false;
            waveIn = _waveIn;
            writer = _writer;
            sessionDirectory = _sessionDirectory;
            queue = _chunkQueue;
            worker = _chunkWorker;
            workerCts = _chunkWorkerCts;
            _waveIn = null;
            _writer = null;
            _tempPath = null;
            _sessionDirectory = null;
            _recordingStopped = null;
            _chunker = null;
            _chunkQueue = null;
            _chunkWorker = null;
            _chunkWorkerCts = null;
        }

        try
        {
            waveIn?.StopRecording();
        }
        catch
        {
            // Best effort.
        }

        waveIn?.Dispose();
        writer?.Dispose();

        try
        {
            workerCts?.Cancel();
            queue?.CompleteAdding();
        }
        catch
        {
            // Best effort.
        }

        if (worker is not null)
        {
            try
            {
                await worker.WaitAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                // Cancellation is best effort.
            }
        }

        workerCts?.Dispose();
        TryDeleteDirectory(sessionDirectory);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await CancelAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private byte[]? FlushChunker(AudioChunker chunker)
    {
        lock (_gate)
        {
            return chunker.Flush();
        }
    }

    private void EnqueueChunk(byte[] pcm)
    {
        if (pcm.Length < 8000)
        {
            return;
        }

        var queue = _chunkQueue;
        var directory = _sessionDirectory;
        if (queue is null || directory is null)
        {
            return;
        }

        var index = Interlocked.Increment(ref _chunkIndex) - 1;
        var path = Path.Combine(directory, $"chunk-{index:000}.wav");
        try
        {
            queue.Add(new ChunkJob(index, path, pcm));
            _logger.Debug($"Queued Whisper chunk {index}: {pcm.Length / 32_000.0:0.0} s of audio.");
        }
        catch (Exception ex)
        {
            _chunkFailed = true;
            _logger.Warn($"Could not enqueue Whisper chunk {index}.", ex);
        }
    }

    private async Task ProcessChunksAsync(BlockingCollection<ChunkJob> queue, CancellationToken cancellationToken)
    {
        foreach (var job in queue.GetConsumingEnumerable(cancellationToken))
        {
            try
            {
                WriteWave(job.Path, job.Pcm);
                var text = await WhisperTranscriber
                    .TranscribeAsync(
                        _modelPath,
                        job.Path,
                        _language.Tag,
                        cancellationToken,
                        _languageMode,
                        _promptTerms)
                    .ConfigureAwait(false);

                lock (_chunkResultsGate)
                {
                    _chunkResults[job.Index] = text;
                }

                _logger.Debug($"Whisper chunk {job.Index} produced {text.Length} character(s).");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _chunkFailed = true;
                _logger.Warn($"Whisper chunk {job.Index} failed.", ex);
            }
            finally
            {
                TryDelete(job.Path);
            }
        }
    }

    private string JoinChunks()
    {
        var builder = new StringBuilder();
        var count = Volatile.Read(ref _chunkIndex);

        for (var index = 0; index < count; index++)
        {
            string? text;
            lock (_chunkResultsGate)
            {
                _chunkResults.TryGetValue(index, out text);
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(text.Trim());
        }

        return builder.ToString();
    }

    private Task<SpeechStartResult> Failure(SpeechErrorCode code, string message, string? guidance) =>
        Task.FromResult(new SpeechStartResult(false, Engine, _language, new SpeechError(code, message, guidance)));

    private async Task PrepareModelAsync()
    {
        try
        {
            await WhisperTranscriber.PrepareAsync(
                    _modelPath,
                    _language.Tag,
                    _languageMode,
                    _promptTerms,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Debug($"Whisper model preparation failed: {ex.GetType().Name}");
        }
    }

    private static SpeechError MapStartFailure(Exception ex)
    {
        if (ex is NAudio.MmException or InvalidOperationException)
        {
            return new SpeechError(
                SpeechErrorCode.MicrophoneUnavailable,
                "The microphone could not be opened for local Whisper capture.",
                "Check the default input device and microphone privacy settings.",
                ex.HResult);
        }

        return new SpeechError(
            SpeechErrorCode.RecognitionFailed,
            "Local Whisper capture could not start: " + ex.Message,
            null,
            ex.HResult);
    }

    private static double CalculateRms(byte[] buffer, int bytesRecorded)
    {
        if (bytesRecorded < 2)
        {
            return 0;
        }

        double sum = 0;
        var samples = bytesRecorded / 2;
        for (var i = 0; i < samples; i++)
        {
            var sample = BitConverter.ToInt16(buffer, i * 2);
            sum += sample * (double)sample;
        }

        return Math.Sqrt(sum / samples) / 32768.0;
    }

    private static float LevelFromRms(double rms) =>
        (float)Math.Clamp((rms - 0.002) * 10.0, 0.0, 1.0);

    private static void WriteWave(string path, byte[] pcm)
    {
        const int sampleRate = 16000;
        const short channels = 1;
        const short bitsPerSample = 16;

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + pcm.Length);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * bitsPerSample / 8);
        writer.Write((short)(channels * bitsPerSample / 8));
        writer.Write(bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(pcm.Length);
        writer.Write(pcm);
    }

    /// <summary>
    /// Keeps the session WAV as the single "last dictation" file when the user enabled it. Staged and
    /// renamed so a crash cannot leave a truncated file, and best effort so it never blocks dictation.
    /// </summary>
    private void ArchiveLastAudio(string sourcePath)
    {
        var destination = _archivePath;
        if (string.IsNullOrWhiteSpace(destination))
        {
            return;
        }

        try
        {
            var directory = Path.GetDirectoryName(destination);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var staging = destination + ".tmp";
            File.Copy(sourcePath, staging, overwrite: true);
            File.Move(staging, destination, overwrite: true);
            _logger.Info($"Last dictation audio kept at {destination}.");
        }
        catch (Exception ex)
        {
            _logger.Warn("Could not keep the last dictation audio.", ex);
        }
    }

    private static void TryDelete(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch
        {
            // Temporary audio cleanup is best effort.
        }
    }

    private static void TryDeleteDirectory(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best effort.
        }
    }

    private sealed record ChunkJob(int Index, string Path, byte[] Pcm);
}

/// <summary>
/// Loads the Whisper model once per process and reuses it. Audio is transcribed from a temporary
/// WAV entirely on this machine; nothing is uploaded. Vulkan is preferred when available; a failed
/// native runtime falls back to CPU once.
/// </summary>
public static class WhisperTranscriber
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, WhisperFactory> Factories = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, WhisperProcessor> Processors = new(StringComparer.OrdinalIgnoreCase);
    private static bool _cpuForced;

    public static string LoadedRuntime => RuntimeOptions.LoadedLibrary?.ToString() ?? "unknown";

    /// <summary>Loads the model and language processor ahead of time (for example while recording).</summary>
    public static Task PrepareAsync(
        string modelPath,
        string languageTag,
        CancellationToken cancellationToken) =>
        PrepareAsync(modelPath, languageTag, SpeechLanguageMode.Fixed, null, cancellationToken);

    /// <summary>Loads the processor for one language mode and decoder prompt ahead of time.</summary>
    public static async Task PrepareAsync(
        string modelPath,
        string languageTag,
        SpeechLanguageMode mode,
        IReadOnlyList<string>? terms,
        CancellationToken cancellationToken)
    {
        var language = SpeechVocabulary.ResolveLanguage(languageTag, mode);
        var prompt = SpeechVocabulary.BuildDecoderPrompt(languageTag, mode, terms);
        var key = BuildProcessorKey(modelPath, language, mode, prompt);

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EnsureProcessor(modelPath, key, language, mode, prompt);
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Runs a short silent clip once so the native runtime, model and (on Vulkan) shader pipeline are
    /// ready before the first real dictation. Falls back to CPU if the GPU runtime fails.
    /// </summary>
    public static Task WarmUpAsync(
        string modelPath,
        string languageTag,
        IAppLogger logger,
        CancellationToken cancellationToken) =>
        WarmUpAsync(modelPath, languageTag, SpeechLanguageMode.Fixed, null, logger, cancellationToken);

    /// <summary>Warms up the exact processor that the next dictation will use.</summary>
    public static async Task WarmUpAsync(
        string modelPath,
        string languageTag,
        SpeechLanguageMode mode,
        IReadOnlyList<string>? terms,
        IAppLogger logger,
        CancellationToken cancellationToken)
    {
        var path = Path.Combine(Path.GetTempPath(), $"voiceflow-warmup-{Guid.NewGuid():N}.wav");
        try
        {
            WriteSilenceWave(path, 0.6);
            try
            {
                await TranscribeAsync(modelPath, path, languageTag, cancellationToken, mode, terms)
                    .ConfigureAwait(false);
                logger.Info("Whisper warm-up completed.");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.Warn("Whisper warm-up failed; forcing the CPU runtime.", ex);
                ForceCpu();
                await TranscribeAsync(modelPath, path, languageTag, cancellationToken, mode, terms)
                    .ConfigureAwait(false);
                logger.Info("Whisper warm-up completed on CPU.");
            }
        }
        finally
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

    public static Task<string> TranscribeAsync(
        string modelPath,
        string wavPath,
        string languageTag,
        CancellationToken cancellationToken) =>
        TranscribeAsync(modelPath, wavPath, languageTag, cancellationToken, SpeechLanguageMode.Fixed, null);

    /// <summary>
    /// Transcribes with the processor for the requested mode and prompt. The processor cache is keyed
    /// by model, language, mode and prompt hash so switching mode never reuses a stale prompt.
    /// </summary>
    public static async Task<string> TranscribeAsync(
        string modelPath,
        string wavPath,
        string languageTag,
        CancellationToken cancellationToken,
        SpeechLanguageMode mode,
        IReadOnlyList<string>? terms,
        int? beamSize = null)
    {
        try
        {
            return await TranscribeCoreAsync(modelPath, wavPath, languageTag, cancellationToken, mode, terms, beamSize)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (!_cpuForced && ex is not OperationCanceledException)
        {
            ForceCpu();
            return await TranscribeCoreAsync(modelPath, wavPath, languageTag, cancellationToken, mode, terms, beamSize)
                .ConfigureAwait(false);
        }
    }

    private static async Task<string> TranscribeCoreAsync(
        string modelPath,
        string wavPath,
        string languageTag,
        CancellationToken cancellationToken,
        SpeechLanguageMode mode,
        IReadOnlyList<string>? terms,
        int? beamSize)
    {
        var language = SpeechVocabulary.ResolveLanguage(languageTag, mode);
        var prompt = SpeechVocabulary.BuildDecoderPrompt(languageTag, mode, terms);
        var key = BuildProcessorKey(modelPath, language, mode, prompt, beamSize);

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var processor = EnsureProcessor(modelPath, key, language, mode, prompt, beamSize);
            using var stream = File.OpenRead(wavPath);
            var builder = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(stream)
                               .WithCancellation(cancellationToken)
                               .ConfigureAwait(false))
            {
                builder.Append(segment.Text);
            }

            return builder.ToString().Trim();
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Cache key for one processor. It includes model, effective language, mode and a hash of the
    /// exact decoder prompt, so a vocabulary change builds a different processor.
    /// </summary>
    public static string BuildProcessorKey(
        string modelPath,
        string language,
        SpeechLanguageMode mode,
        string? prompt,
        int? beamSize = null)
    {
        var hash = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(prompt ?? string.Empty)));
        var sampling = beamSize is > 0 ? $"beam{beamSize}" : "greedy";
        return $"{modelPath}|{language}|{SpeechVocabulary.ModeName(mode)}|{sampling}|{hash[..16]}";
    }

    private static WhisperProcessor EnsureProcessor(
        string modelPath,
        string key,
        string language,
        SpeechLanguageMode mode,
        string prompt,
        int? beamSize = null)
    {
        if (!Factories.TryGetValue(modelPath, out var factory))
        {
            factory = WhisperFactory.FromPath(modelPath);
            Factories[modelPath] = factory;
        }

        if (!Processors.TryGetValue(key, out var processor))
        {
            // Only one dictation is active at a time. Releasing the previous processor immediately
            // guarantees a mode or vocabulary change never keeps an old prompt resident.
            DisposeOtherProcessors(key);

            var builder = factory.CreateBuilder();
            if (mode == SpeechLanguageMode.Auto)
            {
                builder.WithLanguageDetection();
            }
            else
            {
                builder.WithLanguage(language);
            }

            if (beamSize is > 0)
            {
                // Beam search explores several token paths; useful for rare verb forms that greedy
                // decoding replaces with a more frequent look-alike.
                builder.WithBeamSearchSamplingStrategy(strategy => strategy.WithBeamSize(beamSize.Value));
            }

            if (!string.IsNullOrWhiteSpace(prompt))
            {
                builder.WithPrompt(prompt);
            }

            processor = builder
                .WithThreads(Math.Max(2, Environment.ProcessorCount))
                .Build();
            Processors[key] = processor;
        }

        return processor;
    }

    private static void DisposeOtherProcessors(string keepKey)
    {
        foreach (var key in Processors.Keys.Where(key => !string.Equals(key, keepKey, StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            if (Processors.Remove(key, out var previous))
            {
                previous.Dispose();
            }
        }
    }

    private static void ForceCpu()
    {
        if (_cpuForced)
        {
            return;
        }

        _cpuForced = true;
        RuntimeOptions.RuntimeLibraryOrder = new List<RuntimeLibrary> { RuntimeLibrary.Cpu };

        Gate.Wait();
        try
        {
            foreach (var processor in Processors.Values)
            {
                processor.Dispose();
            }

            Processors.Clear();

            foreach (var factory in Factories.Values)
            {
                factory.Dispose();
            }

            Factories.Clear();
        }
        finally
        {
            Gate.Release();
        }
    }

    private static void WriteSilenceWave(string path, double seconds)
    {
        const int sampleRate = 16000;
        const short channels = 1;
        const short bitsPerSample = 16;
        var dataSize = (int)(sampleRate * seconds) * channels * (bitsPerSample / 8);

        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));
        writer.Write(36 + dataSize);
        writer.Write(Encoding.ASCII.GetBytes("WAVE"));
        writer.Write(Encoding.ASCII.GetBytes("fmt "));
        writer.Write(16);
        writer.Write((short)1);
        writer.Write(channels);
        writer.Write(sampleRate);
        writer.Write(sampleRate * channels * bitsPerSample / 8);
        writer.Write((short)(channels * bitsPerSample / 8));
        writer.Write(bitsPerSample);
        writer.Write(Encoding.ASCII.GetBytes("data"));
        writer.Write(dataSize);
        writer.Write(new byte[dataSize]);
    }

    public static string NormalizeLanguage(string tag) => SpeechVocabulary.NormalizeLanguage(tag);
}

using System.Net.Http;

namespace VoiceFlow.Speech;

/// <summary>
/// Downloads the optional Whisper model from the official whisper.cpp repository on Hugging Face.
/// It is a one-time data download, not an audio upload; transcription remains local.
/// </summary>
public static class WhisperModelInstaller
{
    public const string FileName = "ggml-small-q5_1.bin";
    public const long ExpectedSize = 190_085_487;

    public const string DownloadUrl =
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small-q5_1.bin";

    public static string TargetDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VoiceFlow",
        "models");

    public static string TargetPath => Path.Combine(TargetDirectory, FileName);

    public static async Task<string> DownloadAsync(
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(TargetDirectory);

        if (File.Exists(TargetPath) && new FileInfo(TargetPath).Length == ExpectedSize)
        {
            progress?.Report(1);
            return TargetPath;
        }

        var temporary = TargetPath + ".download";
        try
        {
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            using var response = await http.GetAsync(
                DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength ?? ExpectedSize;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var destination = File.Create(temporary);

            var buffer = new byte[81920];
            long received = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                received += read;
                if (total > 0)
                {
                    progress?.Report((double)received / total);
                }
            }

            await destination.FlushAsync(cancellationToken).ConfigureAwait(false);

            if (received != ExpectedSize)
            {
                throw new IOException(
                    $"The downloaded model has {received} bytes but {ExpectedSize} were expected.");
            }

            File.Move(temporary, TargetPath, overwrite: true);
            progress?.Report(1);
            return TargetPath;
        }
        catch
        {
            try
            {
                File.Delete(temporary);
            }
            catch
            {
                // Best effort.
            }

            throw;
        }
    }
}

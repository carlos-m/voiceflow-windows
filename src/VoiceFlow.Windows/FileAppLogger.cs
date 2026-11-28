using System.IO;
using System.Text;
using VoiceFlow.Core.Diagnostics;

namespace VoiceFlow.Windows;

/// <summary>
/// Append-only diagnostic log with size-based rotation. Messages are redacted; transcripts are never
/// logged by VoiceFlow, and this logger does not accept them separately.
/// </summary>
public sealed class FileAppLogger : IAppLogger, IDisposable
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private const int MaxFiles = 3;

    private readonly object _gate = new();
    private readonly string _directory;
    private readonly string _path;
    private readonly LogLevel _minimum;
    private bool _disposed;

    public FileAppLogger(string? directory = null, LogLevel minimum = LogLevel.Info)
    {
        _directory = directory ?? AppPaths.LogDirectory;
        _path = Path.Combine(_directory, "voiceflow.log");
        _minimum = minimum;
        try
        {
            Directory.CreateDirectory(_directory);
        }
        catch
        {
            // Logging must never break the application.
            Enabled = false;
        }
    }

    public bool Enabled { get; set; } = true;

    public void Write(LogLevel level, string message, Exception? exception = null)
    {
        if (!Enabled || level < _minimum || _disposed)
        {
            return;
        }

        var builder = new StringBuilder(256);
        builder.Append(DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
        builder.Append(' ');
        builder.Append(level.ToString().ToUpperInvariant().PadRight(5));
        builder.Append(' ');
        builder.Append(LogRedaction.Sanitize(message));

        if (exception is not null)
        {
            builder.Append(" | ");
            builder.Append(exception.GetType().Name);
            builder.Append(": ");
            builder.Append(LogRedaction.Sanitize(exception.Message));
            if (level == LogLevel.Error && exception.StackTrace is not null)
            {
                builder.AppendLine();
                builder.Append(LogRedaction.Sanitize(exception.StackTrace));
            }
        }

        builder.AppendLine();

        lock (_gate)
        {
            try
            {
                RotateIfNeeded();
                File.AppendAllText(_path, builder.ToString(), Encoding.UTF8);
            }
            catch
            {
                // Never let diagnostics break dictation.
            }
        }
    }

    public void Dispose()
    {
        _disposed = true;
    }

    private void RotateIfNeeded()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return;
            }

            var info = new FileInfo(_path);
            if (info.Length < MaxBytes)
            {
                return;
            }

            for (var index = MaxFiles - 1; index >= 1; index--)
            {
                var source = index == 1 ? _path : $"{_path}.{index - 1}";
                var destination = $"{_path}.{index}";
                if (File.Exists(source))
                {
                    File.Move(source, destination, overwrite: true);
                }
            }
        }
        catch
        {
            // Rotation is best effort.
        }
    }
}

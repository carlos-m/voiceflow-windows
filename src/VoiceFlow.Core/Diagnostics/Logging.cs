using System.Text.RegularExpressions;

namespace VoiceFlow.Core.Diagnostics;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3,
}

public interface IAppLogger
{
    void Write(LogLevel level, string message, Exception? exception = null);
}

/// <summary>Convenience methods used throughout VoiceFlow.</summary>
public static class AppLoggerExtensions
{
    public static void Debug(this IAppLogger logger, string message) =>
        logger.Write(LogLevel.Debug, message);

    public static void Info(this IAppLogger logger, string message) =>
        logger.Write(LogLevel.Info, message);

    public static void Warn(this IAppLogger logger, string message, Exception? exception = null) =>
        logger.Write(LogLevel.Warn, message, exception);

    public static void Error(this IAppLogger logger, string message, Exception? exception = null) =>
        logger.Write(LogLevel.Error, message, exception);
}

public sealed class NullAppLogger : IAppLogger
{
    public static readonly NullAppLogger Instance = new();

    private NullAppLogger()
    {
    }

    public void Write(LogLevel level, string message, Exception? exception = null)
    {
    }
}

public sealed class InMemoryAppLogger : IAppLogger
{
    private readonly List<string> _entries = new();
    private readonly object _gate = new();

    public IReadOnlyList<string> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    public void Write(LogLevel level, string message, Exception? exception = null)
    {
        var line = $"{DateTimeOffset.Now:HH:mm:ss.fff} {level,-5} {message}";
        if (exception is not null)
        {
            line += $" | {exception.GetType().Name}: {exception.Message}";
        }

        lock (_gate)
        {
            _entries.Add(LogRedaction.Sanitize(line));
            if (_entries.Count > 500)
            {
                _entries.RemoveAt(0);
            }
        }
    }
}

/// <summary>
/// Defensive redaction for anything that reaches a log file or a diagnostics report.
/// VoiceFlow never logs transcripts, and this strips common secret shapes if one slips through.
/// </summary>
public static class LogRedaction
{
    private static readonly Regex SecretPattern = new(
        @"(?<prefix>\b(?:bearer|api[_-]?key|authorization|x-api-key|x-goog-api-key)\b\s*[:=]?\s*)(?<secret>[A-Za-z0-9_\-\.]{12,})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex KeyShapePattern = new(
        @"\b(?:sk-|oc_sk_|AIza)[A-Za-z0-9_*\-]{4,}\b",
        RegexOptions.Compiled);

    public static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var result = SecretPattern.Replace(value, "${prefix}***");
        return KeyShapePattern.Replace(result, "***");
    }
}

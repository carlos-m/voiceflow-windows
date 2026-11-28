using System.Globalization;
using System.Text;

namespace VoiceFlow.Core.Diagnostics;

/// <summary>
/// Opt-in, local record of what a dictation produced: the raw Whisper transcript, the exact message
/// sent to the correction model and the model's answer (or the error that prevented one). It exists
/// to review and improve recognition and correction; it is off unless the user enables it.
/// </summary>
public sealed class TranscriptJournal
{
    private const long MaxBytes = 2 * 1024 * 1024;

    private readonly object _gate = new();

    public TranscriptJournal(string path)
    {
        Path = path ?? throw new ArgumentNullException(nameof(path));
    }

    public string Path { get; }

    public void Append(TranscriptEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        var builder = new StringBuilder(entry.RawText.Length + (entry.RequestText?.Length ?? 0) + 512);
        builder.Append("=== ");
        builder.Append(entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss"));
        builder.Append(" | ");
        builder.Append(entry.Language);
        builder.Append(" | ");
        builder.Append(entry.ProfileId);
        builder.Append(" | ");
        builder.Append(entry.ProviderId);
        builder.Append('/');
        builder.Append(entry.ModelId);
        builder.Append(" | ");
        builder.Append(entry.Applied ? "corrected" : "raw");
        if (entry.Applied)
        {
            // "corrected" only means the request succeeded. The marker separates the cases where the
            // model actually changed the text from the ones where it returned it untouched.
            builder.Append(entry.Changed ? " (changed)" : " (unchanged)");
        }
        builder.Append(" | ");
        builder.Append(entry.ElapsedMilliseconds);
        builder.Append(" ms | audio ");
        builder.Append(entry.AudioSeconds.ToString("0.0", CultureInfo.InvariantCulture));
        builder.Append(" s | ");
        builder.Append(string.IsNullOrWhiteSpace(entry.Kind) ? TranscriptEntry.DictationKind : entry.Kind);
        if (!string.IsNullOrWhiteSpace(entry.App))
        {
            builder.Append(" | app ");
            builder.Append(entry.App);
        }

        if (!string.IsNullOrWhiteSpace(entry.RecognitionMode))
        {
            builder.Append(" | asr ");
            builder.Append(entry.RecognitionMode);
        }

        if (!string.IsNullOrWhiteSpace(entry.PromptTerms))
        {
            builder.Append(" | terms ");
            builder.Append(entry.PromptTerms);
        }

        builder.AppendLine(" ===");

        var primarySection = string.Equals(entry.Kind, TranscriptEntry.SelectionEditKind, StringComparison.OrdinalIgnoreCase)
            ? "selection"
            : "whisper";
        AppendSection(builder, primarySection, entry.RawText);
        if (!string.IsNullOrWhiteSpace(entry.Instruction))
        {
            AppendSection(builder, "instruction", entry.Instruction);
        }

        if (!string.IsNullOrWhiteSpace(entry.FormattedText))
        {
            AppendSection(builder, "formatted", entry.FormattedText);
        }

        if (!string.IsNullOrWhiteSpace(entry.RequestText))
        {
            AppendSection(builder, "request", entry.RequestText);
        }

        if (!string.IsNullOrWhiteSpace(entry.ResponseText))
        {
            AppendSection(builder, "model", entry.ResponseText);
        }

        if (!string.IsNullOrWhiteSpace(entry.Error))
        {
            builder.AppendLine("--- error");
            builder.AppendLine(entry.Error);
        }

        builder.AppendLine();

        try
        {
            lock (_gate)
            {
                var directory = System.IO.Path.GetDirectoryName(Path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                Rotate();
                File.AppendAllText(Path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
        }
        catch
        {
            // Journaling must never break dictation.
        }
    }

    private void Rotate()
    {
        var info = new FileInfo(Path);
        if (!info.Exists || info.Length < MaxBytes)
        {
            return;
        }

        var previous = Path + ".1";
        File.Delete(previous);
        File.Move(Path, previous);
    }

    private static void AppendSection(StringBuilder builder, string name, string text)
    {
        builder.Append("--- ");
        builder.Append(name);
        builder.Append(" (");
        builder.Append(text.Length);
        builder.AppendLine(" chars)");
        builder.AppendLine(text);
    }
}

public sealed record TranscriptEntry(
    DateTimeOffset Timestamp,
    string Language,
    string ProfileId,
    string ProviderId,
    string ModelId,
    double AudioSeconds,
    long ElapsedMilliseconds,
    bool Applied,
    string RawText,
    string? RequestText,
    string? ResponseText,
    string? Error,
    string Kind = "dictation",
    string? App = null,
    string? Instruction = null,
    string? RecognitionMode = null,
    string? PromptTerms = null,
    string? FormattedText = null)
{
    public const string DictationKind = "dictation";

    public const string SelectionEditKind = "selection-edit";

    /// <summary>
    /// True when the correction request succeeded and its answer differs from the raw transcript.
    /// An applied correction that returns the same text is recorded as "unchanged".
    /// </summary>
    public bool Changed =>
        Applied
        && !string.IsNullOrWhiteSpace(ResponseText)
        && !string.Equals(ResponseText.Trim(), RawText.Trim(), StringComparison.Ordinal);
}

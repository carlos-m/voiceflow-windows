namespace VoiceFlow.Core.Diagnostics;

/// <summary>
/// Keeps a single audio file: the most recent dictation. Each new recording overwrites the previous
/// one, so no history accumulates; a user who never enables the feature keeps no audio at all.
/// The copy is staged next to the destination and renamed, so a crash never leaves a half WAV.
/// </summary>
public sealed class LastAudioArchive
{
    private readonly object _gate = new();
    private readonly IAppLogger _logger;

    public LastAudioArchive(string path, IAppLogger? logger = null)
    {
        Path = path ?? throw new ArgumentNullException(nameof(path));
        _logger = logger ?? NullAppLogger.Instance;
    }

    /// <summary>Full path of the single kept recording.</summary>
    public string Path { get; }

    /// <summary>
    /// Copies <paramref name="source"/> over the kept recording. Best effort: it never throws, because
    /// diagnostics must not interrupt dictation. Returns true when the file was saved.
    /// </summary>
    public bool Keep(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return false;
        }

        try
        {
            if (!File.Exists(source) || new FileInfo(source).Length == 0)
            {
                return false;
            }

            lock (_gate)
            {
                var directory = System.IO.Path.GetDirectoryName(Path);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var staging = Path + ".tmp";
                File.Copy(source, staging, overwrite: true);
                File.Move(staging, Path, overwrite: true);
            }

            _logger.Info($"Last dictation audio saved to {Path}.");
            return true;
        }
        catch (Exception ex)
        {
            _logger.Warn("Could not save the last dictation audio.", ex);
            return false;
        }
    }
}

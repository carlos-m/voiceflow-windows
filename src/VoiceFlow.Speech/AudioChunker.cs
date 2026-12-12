namespace VoiceFlow.Speech;

/// <summary>
/// Splits captured 16 kHz / 16-bit / mono PCM into chunks of about 5 s, cutting inside a pause once
/// one is found, with a hard 10 s ceiling. This lets VoiceFlow transcribe completed chunks while the
/// user keeps speaking, so Stop only pays for the last phrase. Cuts land in silence whenever the
/// recording contains a pause, so words are not split; only completely pause-free audio is cut at the
/// ceiling.
/// </summary>
public sealed class AudioChunker
{
    private const int BytesPerSecond = 16_000 * 2;

    private readonly MemoryStream _buffer = new();
    private readonly int _minimumBytes;
    private readonly int _maximumBytes;
    private readonly int _hangoverBytes;
    private readonly int _silenceTailBytes;
    private readonly int _minimumCutBytes;
    private readonly double _silenceRms;
    private readonly double _speechRms;

    private int _silenceBytes;
    private int _silenceStart = -1;
    private int _lastPauseCut = -1;
    private bool _hasSpeech;

    public AudioChunker(
        int minimumSeconds = 5,
        int maximumSeconds = 10,
        int silenceHangoverMilliseconds = 600,
        int silenceTailMilliseconds = 250,
        double silenceRms = 0.012)
    {
        _minimumBytes = minimumSeconds * BytesPerSecond;
        _maximumBytes = maximumSeconds * BytesPerSecond;
        _hangoverBytes = silenceHangoverMilliseconds * BytesPerSecond / 1000;
        _silenceTailBytes = silenceTailMilliseconds * BytesPerSecond / 1000;
        _minimumCutBytes = Math.Min(_minimumBytes, 10 * BytesPerSecond);
        _silenceRms = silenceRms;
        _speechRms = silenceRms / 2;
    }

    /// <summary>Appends a captured buffer and returns any completed chunks.</summary>
    public IReadOnlyList<byte[]> Append(ReadOnlySpan<byte> data, double rms)
    {
        if (data.Length == 0)
        {
            return Array.Empty<byte[]>();
        }

        var appendedAt = (int)_buffer.Length;
        _buffer.Write(data);
        var length = (int)_buffer.Length;

        if (rms >= _speechRms)
        {
            _hasSpeech = true;
        }

        if (rms < _silenceRms)
        {
            if (_silenceBytes == 0)
            {
                _silenceStart = appendedAt;
            }

            _silenceBytes += data.Length;
        }
        else
        {
            if (_silenceBytes >= _hangoverBytes && _silenceStart >= 0)
            {
                _lastPauseCut = _silenceStart + _silenceTailBytes;
            }

            _silenceBytes = 0;
            _silenceStart = -1;
        }

        var cutBySilence = _silenceBytes >= _hangoverBytes && length >= _minimumBytes;
        var cutByMaximum = length >= _maximumBytes;

        if (!cutBySilence && !cutByMaximum)
        {
            return Array.Empty<byte[]>();
        }

        int cut;
        if (cutBySilence)
        {
            cut = Math.Min(length, _silenceStart + _silenceTailBytes);
            if (cut < _minimumCutBytes)
            {
                // Brief speech followed by a long pause: cut right after the speech instead of
                // sending a mostly silent chunk to Whisper.
                cut = _silenceStart >= BytesPerSecond / 4 ? _silenceStart : length;
            }
        }
        else
        {
            cut = _silenceStart > 0
                ? _silenceStart // Ceiling reached mid-pause: cut there.
                : _lastPauseCut >= _minimumCutBytes
                    ? _lastPauseCut // Ceiling reached after a pause: cut at the last pause.
                    : length;       // Completely pause-free audio: forced cut.
        }

        if (cut <= 0)
        {
            return Array.Empty<byte[]>();
        }

        if (!_hasSpeech)
        {
            // A long stretch without any speech: do not transcribe silence. Keep a short lead-in so a
            // word starting right after the pause is not clipped.
            KeepSilenceTail();
            return Array.Empty<byte[]>();
        }

        var all = _buffer.ToArray();
        var chunk = all[..cut];
        Reset(all.AsSpan(cut));
        return new[] { chunk };
    }

    /// <summary>Returns the remaining audio at the end of the session, if it is worth transcribing.</summary>
    public byte[]? Flush()
    {
        var length = (int)_buffer.Length;
        if (length < BytesPerSecond / 4 || !_hasSpeech)
        {
            // Nothing worth sending to Whisper: no speech was detected above the noise floor.
            Reset(ReadOnlySpan<byte>.Empty);
            return null;
        }

        var all = _buffer.ToArray();
        Reset(ReadOnlySpan<byte>.Empty);
        return all;
    }

    private void KeepSilenceTail()
    {
        var length = (int)_buffer.Length;
        var keep = Math.Min(length, _silenceTailBytes);
        var all = _buffer.ToArray();
        Reset(all.AsSpan(length - keep));
        _silenceBytes = keep;
        _silenceStart = 0;
    }

    private void Reset(ReadOnlySpan<byte> remainder)
    {
        _buffer.SetLength(0);
        if (!remainder.IsEmpty)
        {
            _buffer.Write(remainder);
        }

        _silenceBytes = 0;
        _silenceStart = -1;
        _lastPauseCut = -1;
        _hasSpeech = false;
    }
}

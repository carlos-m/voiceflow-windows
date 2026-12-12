using VoiceFlow.Speech;
using Xunit;

namespace VoiceFlow.Speech.Tests;

public sealed class AudioChunkerTests
{
    private const int BytesPerSecond = 16_000 * 2;
    private const int BlockBytes = BytesPerSecond / 10; // NAudio delivers 100 ms buffers.
    private const float SpeechRms = 0.05f;
    private const float PauseRms = 0.001f;

    [Fact]
    public void ShortDictationIsNotChunked()
    {
        var chunker = LegacyChunker();

        var chunks = Feed(chunker, seconds: 5, SpeechRms);

        Assert.Empty(chunks);
        var tail = chunker.Flush();
        Assert.NotNull(tail);
        Assert.Equal(5 * BytesPerSecond, tail!.Length);
    }

    [Fact]
    public void LongDictationCutsInsideThePauseInsteadOfAtTheCeiling()
    {
        var chunker = LegacyChunker();

        var chunks = Feed(chunker, seconds: 21, SpeechRms);
        chunks.AddRange(Feed(chunker, seconds: 1, PauseRms));

        var chunk = Assert.Single(chunks);
        // 21 s of speech plus the 250 ms silence tail.
        Assert.Equal(21.25, Seconds(chunk), precision: 2);

        // The remainder is only silence; it is not worth a Whisper call at stop.
        Assert.Null(chunker.Flush());
    }

    [Fact]
    public void PauseFreeAudioCutsAtTheThirtySecondCeiling()
    {
        var chunker = LegacyChunker();

        var chunks = Feed(chunker, seconds: 35, SpeechRms);

        var chunk = Assert.Single(chunks);
        Assert.Equal(30, Seconds(chunk), precision: 2);

        var tail = chunker.Flush();
        Assert.NotNull(tail);
        Assert.Equal(5, Seconds(tail!), precision: 2);
    }

    [Fact]
    public void CeilingCutPrefersTheLastPause()
    {
        var chunker = LegacyChunker();

        var chunks = Feed(chunker, seconds: 15, SpeechRms);
        chunks.AddRange(Feed(chunker, seconds: 1, PauseRms));
        chunks.AddRange(Feed(chunker, seconds: 15, SpeechRms));

        var chunk = Assert.Single(chunks);
        // Cut right after the pause at 15 s, not mid-word at the 30 s ceiling.
        Assert.Equal(15.25, Seconds(chunk), precision: 2);

        var tail = chunker.Flush();
        Assert.NotNull(tail);
        Assert.Equal(15.75, Seconds(tail!), precision: 2);
    }

    [Fact]
    public void LongSilenceIsNotSentToWhisper()
    {
        var chunker = LegacyChunker();

        var chunks = Feed(chunker, seconds: 35, PauseRms);

        Assert.Empty(chunks);
        Assert.Null(chunker.Flush());
    }

    [Fact]
    public void BriefSpeechThenALongPauseCutsRightAfterTheSpeech()
    {
        var chunker = LegacyChunker();

        var chunks = Feed(chunker, seconds: 3, SpeechRms);
        chunks.AddRange(Feed(chunker, seconds: 18, PauseRms));

        var chunk = Assert.Single(chunks);
        Assert.Equal(3, Seconds(chunk), precision: 2);
        Assert.Null(chunker.Flush()); // The rest is silence; do not call Whisper for it.
    }

    [Fact]
    public void FlushDiscardsLessThanAQuarterSecond()
    {
        var chunker = LegacyChunker();
        chunker.Append(new byte[BytesPerSecond / 10], SpeechRms);

        Assert.Null(chunker.Flush());
    }

    [Fact]
    public void TwoLongUtterancesProduceTwoChunks()
    {
        var chunker = LegacyChunker();

        var chunks = new List<byte[]>();
        chunks.AddRange(Feed(chunker, seconds: 20, SpeechRms));
        chunks.AddRange(Feed(chunker, seconds: 1, PauseRms));
        chunks.AddRange(Feed(chunker, seconds: 20, SpeechRms));
        chunks.AddRange(Feed(chunker, seconds: 1, PauseRms));

        Assert.Equal(2, chunks.Count);
        Assert.All(chunks, chunk => Assert.InRange(Seconds(chunk), 20.2, 21.3));
        Assert.Null(chunker.Flush());
    }

    [Fact]
    public void DefaultsCutAtTheFirstPauseAfterFiveSeconds()
    {
        var chunker = new AudioChunker();

        var chunks = Feed(chunker, seconds: 6, SpeechRms);
        chunks.AddRange(Feed(chunker, seconds: 1, PauseRms));

        var chunk = Assert.Single(chunks);
        // 6 s of speech plus the 250 ms silence tail: the rest is silence and is not transcribed.
        Assert.Equal(6.25, Seconds(chunk), precision: 2);
        Assert.Null(chunker.Flush());
    }

    [Fact]
    public void DefaultsUseATenSecondCeilingForPauseFreeAudio()
    {
        var chunker = new AudioChunker();

        var chunks = Feed(chunker, seconds: 25, SpeechRms);

        Assert.Equal(2, chunks.Count);
        Assert.All(chunks, chunk => Assert.Equal(10, Seconds(chunk), precision: 2));

        var tail = chunker.Flush();
        Assert.NotNull(tail);
        Assert.Equal(5, Seconds(tail!), precision: 2);
    }

    [Fact]
    public void DefaultsCutABriefPhraseAsSoonAsThePauseIsConfirmed()
    {
        var chunker = new AudioChunker();

        var chunks = Feed(chunker, seconds: 2, SpeechRms);
        chunks.AddRange(Feed(chunker, seconds: 4, PauseRms));

        var chunk = Assert.Single(chunks);
        // The 2 s phrase is emitted cut at the speech end, not with seconds of silence attached.
        Assert.Equal(2, Seconds(chunk), precision: 2);
        Assert.Null(chunker.Flush());
    }

    private static AudioChunker LegacyChunker() => new(
        minimumSeconds: 20,
        maximumSeconds: 30,
        silenceHangoverMilliseconds: 700,
        silenceTailMilliseconds: 250,
        silenceRms: 0.006);

    private static double Seconds(byte[] pcm) => pcm.Length / (double)BytesPerSecond;

    private static List<byte[]> Feed(AudioChunker chunker, int seconds, float rms)
    {
        var blocks = seconds * 10;
        var chunks = new List<byte[]>();
        var block = new byte[BlockBytes];
        for (var i = 0; i < blocks; i++)
        {
            chunks.AddRange(chunker.Append(block, rms));
        }

        return chunks;
    }
}

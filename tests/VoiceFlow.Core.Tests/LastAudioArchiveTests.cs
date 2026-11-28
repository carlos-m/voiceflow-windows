using VoiceFlow.Core.Diagnostics;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class LastAudioArchiveTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "voiceflow-archive-tests",
        Guid.NewGuid().ToString("N"));

    public LastAudioArchiveTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Keep_OverwritesThePreviousRecordingAndLeavesNoStagingFile()
    {
        var destination = Path.Combine(_directory, "audio", "last-dictation.wav");
        var archive = new LastAudioArchive(destination);
        var first = Write("first.wav", [1, 2, 3, 4]);
        var second = Write("second.wav", [9, 8, 7]);

        Assert.True(archive.Keep(first));
        Assert.True(archive.Keep(second));

        Assert.Equal([9, 8, 7], File.ReadAllBytes(destination));
        Assert.False(File.Exists(destination + ".tmp"));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(destination)!));
    }

    [Fact]
    public void Keep_IgnoresMissingOrEmptySources()
    {
        var destination = Path.Combine(_directory, "last-dictation.wav");
        var archive = new LastAudioArchive(destination);
        var empty = Write("empty.wav", []);

        Assert.False(archive.Keep(null));
        Assert.False(archive.Keep(string.Empty));
        Assert.False(archive.Keep(Path.Combine(_directory, "does-not-exist.wav")));
        Assert.False(archive.Keep(empty));
        Assert.False(File.Exists(destination));
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // Best effort.
        }
    }
}

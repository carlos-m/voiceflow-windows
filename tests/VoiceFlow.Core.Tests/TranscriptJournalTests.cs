using VoiceFlow.Core.Diagnostics;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class TranscriptJournalTests
{
    [Fact]
    public void Append_RecordsRawRequestResponseAndError()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voiceflow-journal-{Guid.NewGuid():N}.log");
        try
        {
            var journal = new TranscriptJournal(path);
            journal.Append(new TranscriptEntry(
                new DateTimeOffset(2026, 11, 26, 20, 15, 0, TimeSpan.FromHours(1)),
                "es-ES",
                "clarity",
                "opencode-go",
                "glm-5.3-flash",
                12.5,
                2300,
                Applied: true,
                RawText: "hola mundo esto es una prueba",
                RequestText: "Corrige: hola mundo esto es una prueba",
                ResponseText: "Hola mundo, esto es una prueba.",
                Error: null));

            journal.Append(new TranscriptEntry(
                DateTimeOffset.Now,
                "es-ES",
                "clarity",
                "opencode-go",
                "glm-5.3-flash",
                3,
                0,
                Applied: false,
                RawText: "texto crudo",
                RequestText: null,
                ResponseText: null,
                Error: "Timed out after 30 s."));

            var text = File.ReadAllText(path);

            Assert.Contains("| es-ES | clarity | opencode-go/glm-5.3-flash | corrected (changed) | 2300 ms | audio 12.5 s", text);
            Assert.Contains("--- whisper (29 chars)", text);
            Assert.Contains("hola mundo esto es una prueba", text);
            Assert.Contains("--- request", text);
            Assert.Contains("--- model", text);
            Assert.Contains("Hola mundo, esto es una prueba.", text);
            Assert.Contains("| raw |", text);
            Assert.Contains("--- error", text);
            Assert.Contains("Timed out after 30 s.", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Append_MarksAnAppliedCorrectionThatReturnedTheSameTextAsUnchanged()
    {
        var path = Path.Combine(Path.GetTempPath(), $"voiceflow-journal-{Guid.NewGuid():N}.log");
        try
        {
            var journal = new TranscriptJournal(path);
            journal.Append(new TranscriptEntry(
                DateTimeOffset.Now,
                "es-ES",
                "clarity",
                "opencode-go",
                "glm-5.3-flash",
                4,
                900,
                Applied: true,
                RawText: "No está bien así, si solamente quiero ver.",
                RequestText: "Corrige: No está bien así, si solamente quiero ver.",
                ResponseText: "No está bien así, si solamente quiero ver.",
                Error: null));

            var text = File.ReadAllText(path);

            Assert.Contains("| corrected (unchanged) |", text);
            Assert.DoesNotContain("| corrected (changed) |", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Append_CreatesTheDirectoryAndWritesTheEntry()
    {
        var journal = new TranscriptJournal(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "x", "y.log"));
        var directory = Path.GetDirectoryName(journal.Path)!;

        try
        {
            journal.Append(new TranscriptEntry(
                DateTimeOffset.Now, "en-US", "faithful", "mock", "offline", 1, 1, true, "a", null, "a", null));
            Assert.True(File.Exists(journal.Path));
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch
            {
                // Best effort.
            }
        }
    }
}

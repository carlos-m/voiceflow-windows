namespace VoiceFlow.Core.Ai;

/// <summary>
/// Splits long transcripts at sentence or word boundaries so a provider request never exceeds the
/// configured input limit. No non-whitespace content is dropped.
/// </summary>
public static class TextChunker
{
    public const int MinimumChunkSize = 80;

    public static IReadOnlyList<string> Split(string? text, int maxCharacters)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<string>();
        }

        var limit = Math.Max(maxCharacters, MinimumChunkSize);
        var source = text.Trim();
        if (source.Length <= limit)
        {
            return new[] { source };
        }

        var chunks = new List<string>();
        var start = 0;
        while (start < source.Length)
        {
            while (start < source.Length && char.IsWhiteSpace(source[start]))
            {
                start++;
            }

            if (start >= source.Length)
            {
                break;
            }

            var remaining = source.Length - start;
            if (remaining <= limit)
            {
                Add(chunks, source[start..]);
                break;
            }

            var windowEnd = start + limit;
            var cut = FindBoundary(source, start, windowEnd);
            if (cut <= start)
            {
                cut = windowEnd;
            }

            Add(chunks, source[start..cut]);
            start = cut;
        }

        return chunks;
    }

    private static void Add(List<string> chunks, string candidate)
    {
        var value = candidate.Trim();
        if (value.Length > 0)
        {
            chunks.Add(value);
        }
    }

    private static int FindBoundary(string text, int start, int limit)
    {
        // Search the second half of the window so a boundary near the limit wins, while very early
        // boundaries do not produce many tiny chunks.
        var span = limit - start;
        var floor = start + Math.Max(1, Math.Min(span / 2, span - 1));

        // Prefer the end of a sentence, then a line break.
        for (var i = limit; i > floor; i--)
        {
            var previous = text[i - 1];
            var isSentenceEnd = previous is '.' or '!' or '?' or ';' or ':' or '\n';
            var followedByBreak = i >= text.Length || char.IsWhiteSpace(text[i]);
            if (isSentenceEnd && followedByBreak)
            {
                return i;
            }
        }

        // Fall back to the last whitespace so words are not split.
        for (var i = limit; i > floor; i--)
        {
            if (char.IsWhiteSpace(text[i - 1]))
            {
                return i;
            }
        }

        return limit;
    }
}

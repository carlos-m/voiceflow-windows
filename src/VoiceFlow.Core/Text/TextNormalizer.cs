using System.Text;

namespace VoiceFlow.Core.Text;

/// <summary>Light, deterministic text cleanup applied before and after AI correction.</summary>
public static class TextNormalizer
{
    public static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        var lastWasSpace = false;
        var newlineRun = 0; // allows one blank line ("punto y aparte") but not more

        foreach (var c in text)
        {
            if (c == '\r')
            {
                continue;
            }

            if (c == '\n')
            {
                if (builder.Length > 0)
                {
                    if (newlineRun < 2)
                    {
                        builder.Append('\n');
                    }

                    newlineRun++;
                }

                lastWasSpace = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (newlineRun > 0)
                {
                    continue;
                }

                if (!lastWasSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                lastWasSpace = true;
                continue;
            }

            builder.Append(c);
            newlineRun = 0;
            lastWasSpace = false;
        }

        return builder.ToString().Trim();
    }

    /// <summary>Joins an accumulated list of recognized utterances into one transcript.</summary>
    public static string JoinUtterances(IEnumerable<string> utterances)
    {
        var builder = new StringBuilder();
        foreach (var utterance in utterances)
        {
            var value = Normalize(utterance);
            if (value.Length == 0)
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(value);
        }

        return builder.ToString();
    }
}

using System.Text;
using System.Text.RegularExpressions;

namespace VoiceFlow.Core.Text;

/// <summary>How a spoken list request should be rendered by the correction model.</summary>
public enum VoiceListStyle
{
    None = 0,

    Bulleted = 1,

    Numbered = 2,
}

/// <summary>Result of applying spoken formatting commands to a raw transcription.</summary>
public sealed record VoiceCommandResult(
    string Text,
    bool Changed = false,
    bool ListCommandDetected = false,
    VoiceListStyle ListStyle = VoiceListStyle.None,
    bool CapitalizationChanged = false)
{
    public static VoiceCommandResult None(string text) => new(text ?? string.Empty);
}

/// <summary>
/// Pure, deterministic interpreter for spoken punctuation and formatting commands. It runs on the
/// dictation transcript only: a spoken selection-edit instruction is never passed through it.
///
/// Safety rules:
/// - multi-word commands match on word boundaries, so they work inside a sentence;
/// - one-word commands ("coma", "guion", English "comma", "hyphen"…) are only applied when they are
///   the complete clause. That is what keeps "la coma es un signo" and "un guion largo" intact;
/// - commands inside an existing quotation are left alone (quoted speech is data, not commands).
/// </summary>
public static class VoiceCommandProcessor
{
    private const RegexOptions Options =
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private static readonly Regex UppercaseCommand = new(
        @"(?<![\p{L}\p{N}_])(?:todo\s+en\s+may[uú]sculas|all\s+caps|all\s+uppercase|in\s+all\s+caps)(?![\p{L}\p{N}_])",
        Options);

    private static readonly Regex LowercaseCommand = new(
        @"(?<![\p{L}\p{N}_])(?:todo\s+en\s+min[uú]sculas|all\s+lower\s*case|all\s+lowercase)(?![\p{L}\p{N}_])",
        Options);

    private static readonly Regex BulletedListCommand = new(
        @"(?<![\p{L}\p{N}_])(?:lista\s+con\s+vi[nñ]etas|lista\s+de\s+vi[nñ]etas|bulleted\s+list|bullet\s+list|haz(?:me)?\s+una\s+lista|make\s+a\s+list|create\s+a\s+list)(?![\p{L}\p{N}_])",
        Options);

    private static readonly Regex NumberedListCommand = new(
        @"(?<![\p{L}\p{N}_])(?:numera\s+esto|lista\s+numerada|numbered\s+list|number\s+this)(?![\p{L}\p{N}_])",
        Options);

    private static readonly Regex CapitalizeNextWord = new(
        @"(?<![\p{L}\p{N}_])may[uú]scula(?![\p{L}\p{N}_])\s+(\p{L})",
        Options);

    private static readonly Regex SpacesBeforePunctuation = new(@"[ \t]+([.,;:!?…)\]»”])", Options);

    private static readonly Regex SpacesAfterOpeningPunctuation = new(@"([(\[¿¡«“])[ \t]+", Options);

    private static readonly Regex SpacesBeforeClosingStraightQuote = new(@"[ \t]+""(?=$|[\s.,;:!?…)»”])", Options);

    private static readonly Regex SpacesAroundNewline = new(@"[ \t]*\n[ \t]*", Options);

    private static readonly Regex MultipleSpaces = new(@"[ \t]{2,}", Options);

    private static readonly Regex ClauseSeparators = new(@"([.,;:!?¡¿\n])", Options);

    private static readonly (Regex Pattern, string Replacement)[] SpanishCommands = BuildMultiWordCommands(useGuillemets: true);

    private static readonly (Regex Pattern, string Replacement)[] EnglishCommands = BuildMultiWordCommands(useGuillemets: false);

    /// <summary>
    /// Applies the spoken commands in <paramref name="text"/>. <paramref name="languageTag"/> only
    /// chooses the quote characters (guillemets for Spanish, straight quotes for English); command
    /// phrases from both languages are understood.
    /// </summary>
    public static VoiceCommandResult Process(string? text, string? languageTag = null)
    {
        var original = (text ?? string.Empty).Trim();
        if (original.Length == 0)
        {
            return VoiceCommandResult.None(original);
        }

        var useGuillemets = languageTag is null
            || languageTag.StartsWith("es", StringComparison.OrdinalIgnoreCase);
        var working = ProtectQuotedSpans(original, out var quotedSpans);
        var listStyle = DetectListStyle(working);
        var caseMode = FindCaseMode(working, out var caseCommandFound);
        if (caseCommandFound)
        {
            working = UppercaseCommand.Replace(working, " ");
            working = LowercaseCommand.Replace(working, " ");
        }

        foreach (var (pattern, replacement) in useGuillemets ? SpanishCommands : EnglishCommands)
        {
            working = pattern.Replace(working, replacement);
        }

        working = ApplyCapitalizeNextWord(working);
        working = ApplyOneWordClauseCommands(working);
        working = RestoreQuotedSpans(working, quotedSpans);

        if (caseMode == CaseMode.Upper)
        {
            working = working.ToUpperInvariant();
        }
        else if (caseMode == CaseMode.Lower)
        {
            working = working.ToLowerInvariant();
        }

        working = NormalizeSpacing(working);
        return new VoiceCommandResult(
            working,
            Changed: !string.Equals(original, working, StringComparison.Ordinal),
            ListCommandDetected: listStyle != VoiceListStyle.None,
            ListStyle: listStyle,
            CapitalizationChanged: caseMode != CaseMode.None);
    }

    private static VoiceListStyle DetectListStyle(string text)
    {
        if (NumberedListCommand.IsMatch(text))
        {
            return VoiceListStyle.Numbered;
        }

        return BulletedListCommand.IsMatch(text) ? VoiceListStyle.Bulleted : VoiceListStyle.None;
    }

    private static CaseMode FindCaseMode(string text, out bool found)
    {
        var upper = UppercaseCommand.Matches(text).Cast<Match>().Select(match => match.Index).DefaultIfEmpty(-1).Max();
        var lower = LowercaseCommand.Matches(text).Cast<Match>().Select(match => match.Index).DefaultIfEmpty(-1).Max();
        found = upper >= 0 || lower >= 0;
        if (upper < 0 && lower < 0)
        {
            return CaseMode.None;
        }

        // When both commands are present, the last one spoken wins.
        return upper >= lower ? CaseMode.Upper : CaseMode.Lower;
    }

    private static string ApplyCapitalizeNextWord(string text)
    {
        return CapitalizeNextWord.Replace(text, match =>
        {
            var index = match.Index;
            if (!CanCapitalizeNextWord(text, index))
            {
                return match.Value;
            }

            return match.Groups[1].Value.ToUpperInvariant();
        });
    }

    /// <summary>
    /// "mayúscula" capitalizes the next word. To avoid turning a normal sentence such as "la
    /// mayúscula es importante" into "la Es importante", the token is ignored when it is preceded by
    /// a determiner; at the start of a clause any preceding word is fine.
    /// </summary>
    private static bool CanCapitalizeNextWord(string text, int index)
    {
        for (var i = index - 1; i >= 0; i--)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                continue;
            }

            if (c is '.' or ',' or ';' or ':' or '!' or '?' or '¡' or '¿' or '\n' or '"' or '»' or '”')
            {
                return true;
            }

            var end = i + 1;
            while (i >= 0 && char.IsLetter(text[i]))
            {
                i--;
            }

            var previousWord = text[(i + 1)..end];
            return !IsDeterminer(previousWord);
        }

        return true;
    }

    private static bool IsDeterminer(string word)
    {
        return word.ToLowerInvariant() is
            "el" or "la" or "los" or "las" or "un" or "una" or "unos" or "unas"
            or "este" or "esta" or "estos" or "estas" or "ese" or "esa" or "esos" or "esas"
            or "mi" or "mis" or "tu" or "tus" or "su" or "sus"
            or "the" or "a" or "an" or "this" or "these" or "that" or "those"
            or "my" or "your" or "his" or "her" or "its" or "our" or "their";
    }

    private static string ApplyOneWordClauseCommands(string text)
    {
        var parts = ClauseSeparators.Split(text);
        var builder = new StringBuilder(text.Length);
        foreach (var part in parts)
        {
            if (part.Length == 0)
            {
                continue;
            }

            if (part is "." or "," or ";" or ":" or "!" or "?" or "¡" or "¿" or "\n")
            {
                builder.Append(part);
                continue;
            }

            var trimmed = part.Trim();
            var replacement = SingleWordReplacement(trimmed);
            if (replacement is not null)
            {
                builder.Append(replacement);
                continue;
            }

            builder.Append(part);
        }

        return builder.ToString();
    }

    private static string? SingleWordReplacement(string clause)
    {
        if (clause.Length == 0)
        {
            return null;
        }

        if (clause.Equals("coma", StringComparison.OrdinalIgnoreCase))
        {
            return ", ";
        }

        if (clause.Equals("guion", StringComparison.OrdinalIgnoreCase)
            || clause.Equals("guión", StringComparison.OrdinalIgnoreCase))
        {
            return "- ";
        }

        if (clause.Equals("comma", StringComparison.OrdinalIgnoreCase))
        {
            return ", ";
        }

        if (clause.Equals("period", StringComparison.OrdinalIgnoreCase)
            || clause.Equals("full stop", StringComparison.OrdinalIgnoreCase))
        {
            return ". ";
        }

        if (clause.Equals("colon", StringComparison.OrdinalIgnoreCase))
        {
            return ": ";
        }

        if (clause.Equals("semicolon", StringComparison.OrdinalIgnoreCase))
        {
            return "; ";
        }

        if (clause.Equals("hyphen", StringComparison.OrdinalIgnoreCase))
        {
            return "- ";
        }

        return null;
    }

    private static (Regex Pattern, string Replacement)[] BuildMultiWordCommands(bool useGuillemets)
    {
        // Longest phrases first so "punto y coma" is never partially consumed by a shorter rule.
        return
        [
            Rule(@"punto\s+y\s+aparte", "\n\n"),
            Rule(@"punto\s+y\s+seguido", ". "),
            Rule(@"punto\s+y\s+coma", "; "),
            Rule(@"salto\s+de\s+l[ií]nea", "\n"),
            Rule(@"nueva\s+l[ií]nea", "\n"),
            Rule(@"punto\s+final", ". "),
            Rule(@"dos\s+puntos", ": "),
            Rule(@"abre\s+par[eé]ntesis", "("),
            Rule(@"cierra\s+par[eé]ntesis", ") "),
            Rule(@"abre\s+comillas", useGuillemets ? "«" : "\""),
            Rule(@"cierra\s+comillas", useGuillemets ? "» " : "\" "),
            Rule(@"abre\s+interrogaci[oó]n", "¿"),
            Rule(@"cierra\s+interrogaci[oó]n", "? "),
            Rule(@"abre\s+exclamaci[oó]n", "¡"),
            Rule(@"cierra\s+exclamaci[oó]n", "! "),
            Rule(@"new\s+paragraph", "\n\n"),
            Rule(@"new\s+line", "\n"),
            Rule(@"full\s+stop", ". "),
            Rule(@"question\s+mark", "? "),
            Rule(@"exclamation\s+mark", "! "),
            Rule(@"open\s+parenthes[ie]s", "("),
            Rule(@"close\s+parenthes[ie]s", ") "),
            Rule(@"open\s+quotes?", "\""),
            Rule(@"close\s+quotes?", "\" "),
        ];
    }

    private static (Regex, string) Rule(string phrase, string replacement) =>
        (new Regex(
            @"(?<![\p{L}\p{N}_])" + phrase + @"(?![\p{L}\p{N}_])[ \t]*",
            Options),
            replacement);

    private static string NormalizeSpacing(string text)
    {
        var value = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        value = SpacesAroundNewline.Replace(value, "\n");
        value = SpacesBeforePunctuation.Replace(value, "$1");
        value = SpacesAfterOpeningPunctuation.Replace(value, "$1");
        value = SpacesBeforeClosingStraightQuote.Replace(value, "\"");
        value = MultipleSpaces.Replace(value, " ");
        return value.Trim();
    }

    /// <summary>
    /// Replaces the content of existing quotations with inert placeholders so punctuation words
    /// quoted as examples ("dijo «punto y aparte»") are not interpreted as commands.
    /// </summary>
    private static string ProtectQuotedSpans(string text, out List<string> spans)
    {
        spans = new List<string>();
        var builder = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            var c = text[index];
            if (c is '"' or '“' or '«')
            {
                var close = c switch
                {
                    '"' => '"',
                    '“' => '”',
                    _ => '»',
                };

                var end = text.IndexOf(close, index + 1);
                if (end > index + 1)
                {
                    spans.Add(text[(index + 1)..end]);
                    builder.Append(c);
                    builder.Append('\uE000');
                    builder.Append((char)(0xE100 + (spans.Count - 1)));
                    builder.Append('\uE001');
                    builder.Append(close);
                    index = end + 1;
                    continue;
                }
            }

            builder.Append(c);
            index++;
        }

        return builder.ToString();
    }

    private static string RestoreQuotedSpans(string text, List<string> spans)
    {
        if (spans.Count == 0)
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\uE000' && i + 2 < text.Length && text[i + 2] == '\uE001')
            {
                var spanIndex = text[i + 1] - 0xE100;
                if (spanIndex >= 0 && spanIndex < spans.Count)
                {
                    builder.Append(spans[spanIndex]);
                    i += 2;
                    continue;
                }
            }

            builder.Append(text[i]);
        }

        return builder.ToString();
    }

    private enum CaseMode
    {
        None,
        Upper,
        Lower,
    }
}

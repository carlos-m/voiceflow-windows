using VoiceFlow.Core.Text;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class VoiceCommandTests
{
    [Theory]
    [InlineData("hola punto y aparte mundo", "es-ES", "hola\n\nmundo")]
    [InlineData("hola punto y seguido mundo", "es-ES", "hola. mundo")]
    [InlineData("hola punto final", "es-ES", "hola.")]
    [InlineData("hola nueva línea mundo", "es-ES", "hola\nmundo")]
    [InlineData("hola salto de línea mundo", "es-ES", "hola\nmundo")]
    [InlineData("hola punto y coma mundo", "es-ES", "hola; mundo")]
    [InlineData("hola dos puntos mundo", "es-ES", "hola: mundo")]
    [InlineData("hola abre paréntesis mundo cierra paréntesis", "es-ES", "hola (mundo)")]
    [InlineData("hola abre comillas mundo cierra comillas", "es-ES", "hola «mundo»")]
    [InlineData("abre interrogación hola cierra interrogación", "es-ES", "¿hola?")]
    [InlineData("hola abre exclamación mundo cierra exclamación", "es-ES", "hola ¡mundo!")]
    [InlineData("hola new paragraph world", "en-US", "hola\n\nworld")]
    [InlineData("hola new line world", "en-US", "hola\nworld")]
    [InlineData("hola open parenthesis mundo close parenthesis", "en-US", "hola (mundo)")]
    [InlineData("hola open quotes mundo close quotes", "en-US", "hola \"mundo\"")]
    [InlineData("hola question mark", "en-US", "hola?")]
    [InlineData("hola exclamation mark", "en-US", "hola!")]
    public void MultiWordCommands_AreAppliedWithWordBoundaries(
        string input,
        string language,
        string expected)
    {
        var result = VoiceCommandProcessor.Process(input, language);

        Assert.Equal(expected, result.Text);
        Assert.True(result.Changed);
    }

    [Theory]
    [InlineData("coma", "es-ES", ",")]
    [InlineData("guion", "es-ES", "-")]
    [InlineData("comma", "en-US", ",")]
    [InlineData("period", "en-US", ".")]
    [InlineData("colon", "en-US", ":")]
    [InlineData("semicolon", "en-US", ";")]
    [InlineData("hyphen", "en-US", "-")]
    public void OneWordCommands_OnlyApplyWhenTheyAreTheWholeClause(
        string input,
        string language,
        string expected)
    {
        var result = VoiceCommandProcessor.Process(input, language);

        Assert.Equal(expected, result.Text);
        Assert.True(result.Changed);
    }

    [Theory]
    [InlineData("la coma es un signo", "es-ES")]
    [InlineData("un guion largo", "es-ES")]
    [InlineData("la mayúscula es importante", "es-ES")]
    [InlineData("hola coma mundo", "es-ES")]
    [InlineData("hola guion mundo", "es-ES")]
    [InlineData("the comma is a sign", "en-US")]
    public void NormalSentences_AreNotTouched(string input, string language)
    {
        var result = VoiceCommandProcessor.Process(input, language);

        Assert.Equal(input, result.Text);
        Assert.False(result.Changed);
    }

    [Theory]
    [InlineData("He said \"punto y aparte\" and left.", "en-US")]
    [InlineData("Ella dijo «nueva línea» y siguió.", "es-ES")]
    [InlineData("El ejemplo \"todo en mayúsculas\" no es una orden.", "es-ES")]
    public void CommandsInsideAnExistingQuotation_AreNotInterpreted(string input, string language)
    {
        var result = VoiceCommandProcessor.Process(input, language);

        Assert.Equal(input, result.Text);
        Assert.False(result.Changed);
    }

    [Theory]
    [InlineData("hola mundo todo en mayúsculas", "es-ES", "HOLA MUNDO")]
    [InlineData("hola mundo todo en minúsculas", "es-ES", "hola mundo")]
    [InlineData("canción todo en mayúsculas", "es-ES", "CANCIÓN")]
    [InlineData("HOLA MUNDO all lowercase", "en-US", "hola mundo")]
    [InlineData("mayúscula hola mundo", "es-ES", "Hola mundo")]
    [InlineData("hola mayúscula mundo", "es-ES", "hola Mundo")]
    [InlineData("hola. mayúscula mundo", "es-ES", "hola. Mundo")]
    [InlineData("hola, mayúscula mundo", "es-ES", "hola, Mundo")]
    public void CapitalizationCommands_WorkWithoutBreakingAccents(
        string input,
        string language,
        string expected)
    {
        var result = VoiceCommandProcessor.Process(input, language);

        Assert.Equal(expected, result.Text);
        Assert.True(result.Changed);
    }

    [Theory]
    [InlineData("lista con viñetas: manzanas, peras, uvas", VoiceListStyle.Bulleted)]
    [InlineData("haz una lista con manzanas, peras y uvas", VoiceListStyle.Bulleted)]
    [InlineData("numera esto: primero, segundo, tercero", VoiceListStyle.Numbered)]
    [InlineData("bulleted list: apples, pears", VoiceListStyle.Bulleted)]
    [InlineData("numbered list: one, two", VoiceListStyle.Numbered)]
    public void ListCommands_AreDetectedButKeptAsText(
        string input,
        VoiceListStyle expectedStyle)
    {
        var result = VoiceCommandProcessor.Process(input, "es-ES");

        Assert.True(result.ListCommandDetected);
        Assert.Equal(expectedStyle, result.ListStyle);
        Assert.Equal(input, result.Text);
    }

    [Fact]
    public void PlainText_HasNoListCommand()
    {
        var result = VoiceCommandProcessor.Process("hola mundo", "es-ES");

        Assert.False(result.ListCommandDetected);
        Assert.Equal(VoiceListStyle.None, result.ListStyle);
    }
}

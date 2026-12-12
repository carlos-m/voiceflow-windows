using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Input;
using VoiceFlow.Core.Settings;
using VoiceFlow.Core.Speech;
using VoiceFlow.Core.Text;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class PromptAndChunkingTests
{
    [Fact]
    public void StandardPrompt_ContainsTheMandatoryRules()
    {
        Assert.Contains("Return only the corrected text.", TextEnhancementProfiles.StandardPrompt);
        Assert.Contains("Do not answer questions contained in the transcription.", TextEnhancementProfiles.StandardPrompt);
        Assert.Contains("Preserve the original meaning and intention exactly.", TextEnhancementProfiles.StandardPrompt);
        Assert.Contains("Never translate", TextEnhancementProfiles.StandardPrompt);
        Assert.Equal(TextEnhancementProfiles.StandardId, TextEnhancementProfiles.Get("nonsense").Id);
    }

    [Fact]
    public void ClarityPrompt_RequiresAWholeSentenceCoherenceCheck()
    {
        Assert.Contains("READ FOR SENSE FIRST", TextEnhancementProfiles.ClarityPrompt);
        Assert.Contains("a missing comma can invert a sentence", TextEnhancementProfiles.ClarityPrompt);
        Assert.Contains("No, está bien así", TextEnhancementProfiles.ClarityPrompt);
        Assert.Contains("If both readings are coherent, keep the literal one", TextEnhancementProfiles.ClarityPrompt);
    }

    [Fact]
    public void CorrectionPrompts_NormalizeTheAiAcronymWithoutTouchingThePreposition()
    {
        Assert.Contains("Acronym \"IA\"/\"AI\"", TextEnhancementProfiles.ClarityPrompt);
        Assert.Contains("Acronym \"IA\"/\"AI\"", TextEnhancementProfiles.FaithfulPrompt);
        Assert.Contains("Do not change the ordinary preposition", TextEnhancementProfiles.ClarityPrompt);
        Assert.Contains("Do not change the ordinary preposition", TextEnhancementProfiles.FaithfulPrompt);
    }

    [Fact]
    public void ClarityPrompt_TreatsFalseStartsAsDisfluencyAndForbidsEllipsisPlaceholders()
    {
        Assert.Contains("Disfluency is not a reading", TextEnhancementProfiles.ClarityPrompt);
        Assert.Contains("The marker can also follow a filler", TextEnhancementProfiles.ClarityPrompt);
        Assert.Contains("A tag question after a proposal is also a self-correction", TextEnhancementProfiles.ClarityPrompt);
        Assert.Contains("A plain \"no, mejor <alternative>\" is also a self-correction", TextEnhancementProfiles.ClarityPrompt);
        Assert.Contains("never use an ellipsis or a dash to stand for words you deleted", TextEnhancementProfiles.ClarityPrompt);
    }

    [Fact]
    public void PromptComposer_WrapsTranscriptAsData()
    {
        var profile = TextEnhancementProfiles.Get(TextEnhancementProfiles.StandardId);
        var request = PromptComposer.Create("  hola   mundo  ", profile, 512, 0);

        Assert.Contains("<transcript>", request.Text);
        Assert.Contains("hola   mundo", request.Text);
        Assert.Contains("</transcript>", request.Text);
        Assert.Equal(profile.SystemPrompt, request.SystemPrompt);
        Assert.Equal(512, request.MaxOutputTokens);
        Assert.Equal("hola   mundo", request.Transcript);
    }

    [Fact]
    public void PromptComposer_AddsEuropeanSpanishContext()
    {
        var request = PromptComposer.Create(
            "hola",
            TextEnhancementProfiles.Get(null),
            128,
            0,
            SpeechLanguage.SpanishSpain);

        Assert.Contains("Spanish (Spain), es-ES", request.Text);
        Assert.Contains("European Spanish", request.Text);
        Assert.Contains("do not convert the text to Latin American Spanish", request.Text);
        Assert.Contains("Never invent words", request.Text);
        Assert.Equal("hola", request.Transcript);
        // The reusable system prompt stays provider- and locale-neutral.
        Assert.DoesNotContain("es-ES", request.SystemPrompt);
        Assert.DoesNotContain("European Spanish", request.SystemPrompt);
    }

    [Fact]
    public void PromptComposer_AddsUsEnglishContext()
    {
        var request = PromptComposer.Create(
            "hello",
            TextEnhancementProfiles.Get(null),
            128,
            0,
            SpeechLanguage.EnglishUnitedStates);

        Assert.Contains("English (United States), en-US", request.Text);
        Assert.Contains("US English", request.Text);
    }

    [Fact]
    public void PromptComposer_AddsTheListRuleWithoutInventingItems()
    {
        var profile = TextEnhancementProfiles.Get(null);

        var bulleted = PromptComposer.Create(
            "lista con viñetas: manzanas, peras, uvas",
            profile,
            512,
            0,
            null,
            null,
            VoiceListStyle.Bulleted);
        Assert.Contains("Formatting request", bulleted.Text);
        Assert.Contains("bulleted list", bulleted.Text);
        Assert.Contains("hyphen and a space", bulleted.Text);
        Assert.Contains("Do not invent", bulleted.Text);
        Assert.Contains("Do not repeat the spoken command phrase", bulleted.Text);

        var numbered = PromptComposer.Create(
            "numera esto: uno, dos",
            profile,
            512,
            0,
            null,
            null,
            VoiceListStyle.Numbered);
        Assert.Contains("numbered list", numbered.Text);
        Assert.Contains("number followed by a period", numbered.Text);

        var none = PromptComposer.Create("hola", profile);
        Assert.DoesNotContain("Formatting request", none.Text);
    }

    [Fact]
    public void PromptComposer_AddsTheUserVocabularyOnlyWhenConfigured()
    {
        var profile = TextEnhancementProfiles.Get(null);

        var without = PromptComposer.Create("hola", profile);
        Assert.DoesNotContain("Preferred spelling", without.Text);

        var with = PromptComposer.Create(
            "hola Contoso, revisa Fabrikam",
            profile,
            vocabulary: [" Contoso ", "Fabrikam", "CONTOSO", " "]);

        Assert.Contains("Preferred spelling", with.Text);
        Assert.Contains("Contoso, Fabrikam", with.Text);
        Assert.DoesNotContain("CONTOSO", with.Text);
        Assert.Contains("<transcript>", with.Text);
        Assert.Contains("hola", with.Text);
    }

    [Fact]
    public void PromptComposer_DropsIrrelevantVocabularySoSelfCorrectionsRemain()
    {
        var message = PromptComposer.BuildUserMessage(
            "¿Oye que tal si nos juntamos el martes? No mejor el viernes",
            vocabulary: ["BioCatch", "QBR", "Trust", "Network"]);

        Assert.DoesNotContain("Preferred spelling", message);
        Assert.DoesNotContain("BioCatch", message);
        Assert.DoesNotContain("QBR", message);
    }

    [Fact]
    public void ClarityProfile_RemovesRepetitionAndAllowsALightRewrite()
    {
        var profile = TextEnhancementProfiles.Get(TextEnhancementProfiles.ClarityId);

        Assert.Equal(TextEnhancementProfiles.ClarityId, profile.Id);
        Assert.Contains("Remove repeated ideas", profile.SystemPrompt);
        Assert.Contains("false start", profile.SystemPrompt);
        Assert.Contains("Keep natural discourse connectors", profile.SystemPrompt);
        Assert.Contains("may rewrite lightly for clarity", profile.SystemPrompt);
        Assert.Contains("do not add ideas", profile.SystemPrompt);
        Assert.Contains("Return only the corrected text", profile.SystemPrompt);
        Assert.Equal(4, TextEnhancementProfiles.All.Count);
    }

    [Fact]
    public void FaithfulProfile_CorrectsAsrWithoutRewriting()
    {
        var profile = TextEnhancementProfiles.Get(TextEnhancementProfiles.FaithfulId);

        Assert.Equal(TextEnhancementProfiles.FaithfulId, profile.Id);
        Assert.Contains("Fix clear recognition errors", profile.SystemPrompt);
        Assert.Contains("Do not rewrite for style", profile.SystemPrompt);
        Assert.Contains("do not merge or split sentences", profile.SystemPrompt);
        Assert.Contains("Inserting or deleting such a short word", profile.SystemPrompt);
        Assert.DoesNotContain("Improve sentence structure", profile.SystemPrompt);
        Assert.Contains("Never include notes", profile.SystemPrompt);
        Assert.Contains("Return only the corrected text", profile.SystemPrompt);
    }

    [Theory]
    [InlineData(TextEnhancementProfiles.ClarityId)]
    [InlineData(TextEnhancementProfiles.FaithfulId)]
    public void SelfCorrectionProfiles_KeepOnlyTheFinalVersion(string profileId)
    {
        var prompt = TextEnhancementProfiles.Get(profileId).SystemPrompt;

        Assert.Contains("Self-corrections:", prompt);
        Assert.Contains("\"no, mejor dicho\"", prompt);
        Assert.Contains("\"perdón\"", prompt);
        Assert.Contains("\"quiero decir\"", prompt);
        Assert.Contains("\"en realidad\"", prompt);
        Assert.Contains("keep only the final version", prompt);
        Assert.Contains("delete the abandoned words", prompt);
        Assert.Contains("even in the middle of a sentence", prompt);

        // A real negation must survive, and natural connectors and verb tenses must not change.
        Assert.Contains("real negation", prompt);
        Assert.Contains("No quiero ir el lunes", prompt);
        Assert.Contains("Perdón, llego tarde", prompt);
        Assert.Contains("\"o sea\"", prompt);
        Assert.Contains("never change verb tense or mood", prompt);
    }

    [Theory]
    [InlineData(TextEnhancementProfiles.ClarityId)]
    [InlineData(TextEnhancementProfiles.FaithfulId)]
    public void TechnicalTermProfiles_KeepEnglishTermsInsteadOfTranslatingThem(string profileId)
    {
        var prompt = string.Join(
            ' ',
            TextEnhancementProfiles.Get(profileId).SystemPrompt
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("technical terms that are in English", prompt);
        Assert.Contains("do not translate them", prompt);
        Assert.Contains("do not turn them into Spanish-sounding words", prompt);
        Assert.Contains("\"commit\"", prompt);
        Assert.Contains("\"deploy\"", prompt);
        Assert.Contains("\"QBR\"", prompt);
    }

    [Fact]
    public void SelectionEditPrompt_KeepsEnglishTechnicalTerms()
    {
        var prompt = string.Join(
            ' ',
            TextEnhancementProfiles.SelectionEdit.SystemPrompt
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        Assert.Contains("technical terms that are in English", prompt);
        Assert.Contains("do not translate them", prompt);
        Assert.Contains("Spanish-sounding words", prompt);
    }

    [Fact]
    public void MinimalProfile_DoesNotResolveSelfCorrections()
    {
        var prompt = TextEnhancementProfiles.Get(TextEnhancementProfiles.MinimalId).SystemPrompt;

        Assert.DoesNotContain("Self-corrections", prompt);
        Assert.DoesNotContain("mejor dicho", prompt);
        Assert.DoesNotContain("delete the abandoned words", prompt);
        Assert.DoesNotContain("Spanish-sounding words", prompt);
        // Minimal must still keep natural connectors when it cleans fillers.
        Assert.Contains("\"o sea\"", prompt);
    }

    [Fact]
    public void PromptRules_PreserveTheNaturalConnectorOSeaQue()
    {
        foreach (var profileId in new[]
                 {
                     TextEnhancementProfiles.ClarityId,
                     TextEnhancementProfiles.FaithfulId,
                 })
        {
            var prompt = TextEnhancementProfiles.Get(profileId).SystemPrompt;
            Assert.Contains("\"o sea\"", prompt);
            // The rule protects connectors instead of treating "o sea" as a repairable filler.
            Assert.Contains("natural discourse connectors", prompt);
            Assert.DoesNotContain("Remove natural discourse connectors", prompt);
        }
    }

    [Fact]
    public void DefaultAiProfile_IsFaithful()
    {
        Assert.Equal(TextEnhancementProfiles.FaithfulId, SettingsDefaults.Create().Ai.ProfileId);
    }

    [Fact]
    public async Task ChunkingEnhancer_KeepsTheLocaleHintAndSplitsOnlyTheTranscript()
    {
        var recording = new RecordingEnhancer();
        var enhancer = new ChunkingTextEnhancer(recording, 700);
        var raw = string.Join(" ", Enumerable.Range(1, 120).Select(i => $"frase numero {i}."));
        var request = PromptComposer.Create(
            raw,
            TextEnhancementProfiles.Get(null),
            256,
            0,
            SpeechLanguage.SpanishSpain);

        await enhancer.EnhanceAsync(request, CancellationToken.None);

        Assert.True(recording.Requests.Count > 1);
        foreach (var chunkRequest in recording.Requests)
        {
            Assert.Contains("Spanish (Spain), es-ES", chunkRequest.Text);
            Assert.Contains("<transcript>", chunkRequest.Text);
            Assert.DoesNotContain("Language context", chunkRequest.Transcript);
            Assert.DoesNotContain("<transcript>", chunkRequest.Transcript);
        }

        var reassembled = string.Join(" ", recording.Requests.Select(r => r.Transcript));
        Assert.Contains("frase numero 1.", reassembled);
        Assert.Contains("frase numero 120.", reassembled);
    }

    [Fact]
    public void Chunker_DoesNotLoseContent()
    {
        var text = string.Join(" ", Enumerable.Range(1, 200).Select(i => $"Palabra{i}."));
        var chunks = TextChunker.Split(text, 200);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.True(chunk.Length <= 200, $"chunk too long: {chunk.Length}"));
        Assert.Equal(
            string.Join(" ", text.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            string.Join(" ", chunks.SelectMany(chunk => chunk.Split(' ', StringSplitOptions.RemoveEmptyEntries))));
    }

    [Fact]
    public void Chunker_PrefersSentenceBoundaries()
    {
        var text = "Primera frase corta. Segunda frase algo más larga. Tercera frase para terminar. Cuarta frase final.";
        var chunks = TextChunker.Split(text, 90);

        Assert.True(chunks.Count >= 2);
        Assert.EndsWith(".", chunks[0]);
    }

    [Fact]
    public void Chunker_HandlesShortEmptyAndUnbrokenInput()
    {
        Assert.Single(TextChunker.Split("short", 100));
        Assert.Empty(TextChunker.Split("   ", 100));
        Assert.Empty(TextChunker.Split(null, 100));

        var unbroken = new string('x', 500);
        var chunks = TextChunker.Split(unbroken, 100);
        Assert.Equal(5, chunks.Count);
        Assert.Equal(unbroken, string.Concat(chunks));
    }

    [Fact]
    public async Task ChunkingEnhancer_SplitsLongInputAndJoinsResults()
    {
        var inner = new CountingEnhancer();
        var enhancer = new ChunkingTextEnhancer(inner, 200);
        var text = string.Join(" ", Enumerable.Range(1, 100).Select(i => $"word{i}."));

        var result = await enhancer.EnhanceAsync(
            new EnhancementRequest(text, "system", 256, 0),
            CancellationToken.None);

        Assert.True(inner.Calls > 1);
        Assert.Contains("word1", result.Text);
        Assert.Contains("word100", result.Text);
        Assert.True(result.InputCharacters > 0);
    }

    private sealed class RecordingEnhancer : ITextEnhancer
    {
        public List<EnhancementRequest> Requests { get; } = new();

        public string ProviderId => "recording";

        public string DisplayName => "Recording";

        public ProviderCapabilities Capabilities { get; } = new(MaxInputCharacters: 10_000);

        public Task<EnhancementResult> EnhanceAsync(EnhancementRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(new EnhancementResult(
                "ok",
                ProviderId,
                "recording",
                TimeSpan.Zero,
                request.Text.Length,
                2));
        }

        public Task<ConnectionTestResult> ValidateConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTestResult(true, "ok"));

        public Task<IReadOnlyList<ProviderModel>> GetAvailableModelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderModel>>(Array.Empty<ProviderModel>());
    }

    private sealed class CountingEnhancer : ITextEnhancer    {
        public int Calls { get; private set; }

        public string ProviderId => "counting";

        public string DisplayName => "Counting";

        public ProviderCapabilities Capabilities { get; } = new(MaxInputCharacters: 10_000);

        public Task<EnhancementResult> EnhanceAsync(EnhancementRequest request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new EnhancementResult(
                request.Text,
                ProviderId,
                "counting",
                TimeSpan.Zero,
                request.Text.Length,
                request.Text.Length));
        }

        public Task<ConnectionTestResult> ValidateConnectionAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new ConnectionTestResult(true, "ok"));

        public Task<IReadOnlyList<ProviderModel>> GetAvailableModelsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProviderModel>>(Array.Empty<ProviderModel>());
    }
}

public sealed class SettingsAndFormattingTests
{
    [Fact]
    public void HotkeyFormat_RoundTrips()
    {
        Assert.True(HotkeyFormat.TryParse("Ctrl+Alt+Space", out var gesture));
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt, gesture.Modifiers);
        Assert.Equal(0x20, gesture.VirtualKey);
        Assert.Equal("Ctrl+Alt+Space", HotkeyFormat.Format(gesture));

        Assert.True(HotkeyFormat.TryParse("shift+f9", out var f9));
        Assert.Equal("Shift+F9", HotkeyFormat.Format(f9));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Space")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+NotAKey")]
    public void HotkeyFormat_RejectsInvalidInput(string value)
    {
        Assert.False(HotkeyFormat.TryParse(value, out _));
    }

    [Fact]
    public void HotkeyFormat_SupportsAngleAndOemPunctuationKeys()
    {
        Assert.True(HotkeyFormat.TryParse("Ctrl+<", out var angle));
        Assert.Equal(HotkeyModifiers.Control, angle.Modifiers);
        Assert.Equal(0xE2, angle.VirtualKey);
        Assert.Equal("Ctrl+<", HotkeyFormat.Format(angle));

        Assert.True(HotkeyFormat.TryParse("Ctrl+Shift+,", out var comma));
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Shift, comma.Modifiers);
        Assert.Equal(0xBC, comma.VirtualKey);
        Assert.Equal("Ctrl+Shift+,", HotkeyFormat.Format(comma));

        Assert.True(HotkeyFormat.TryParse("Ctrl+Oem102", out var namedAngle));
        Assert.Equal(angle, namedAngle);
    }

    [Fact]
    public void HotkeyFormat_CanShowARecordedKeyBeforeItHasAModifier()
    {
        var bare = new HotkeyGesture(HotkeyModifiers.None, 0x41);

        Assert.False(bare.IsValid);
        Assert.Equal("None", HotkeyFormat.Format(bare));
        Assert.Equal("A", HotkeyFormat.FormatKeys(bare));
    }

    [Fact]
    public void SettingsNormalize_RepairsInvalidValues()
    {
        var settings = new AppSettings();
        settings.General.Hotkey = "Not+A+Shortcut";
        settings.Speech.Language = "fr-FR";
        settings.Speech.Engine = (VoiceFlow.Core.Speech.SpeechEngineKind)99;
        settings.Ai.MaxInputCharacters = 5;
        settings.Ai.MaxOutputTokens = 10_000;
        settings.Ai.Provider.ProviderId = "  MOCK  ";
        settings.Ai.Provider.CredentialReference = string.Empty;
        settings.Ai.Provider.RequestTimeoutSeconds = 500;
        settings.Ai.Vocabulary = ["  Contoso ", "CONTOSO", "", " Fabrikam "];

        SettingsDefaults.Normalize(settings);

        Assert.Equal("Ctrl+Alt+Space", settings.General.Hotkey);
        Assert.Equal("en-US", settings.Speech.Language);
        Assert.Equal(VoiceFlow.Core.Speech.SpeechEngineKind.WhisperLocal, settings.Speech.Engine);
        Assert.InRange(settings.Ai.MaxInputCharacters, 200, 100_000);
        Assert.InRange(settings.Ai.MaxOutputTokens, 64, 8192);
        Assert.Equal("mock", settings.Ai.Provider.ProviderId);
        Assert.Equal("VoiceFlow/mock", settings.Ai.Provider.CredentialReference);
        Assert.InRange(settings.Ai.Provider.RequestTimeoutSeconds, 5, 120);
        Assert.Equal(["Contoso", "Fabrikam"], settings.Ai.Vocabulary);
    }

    [Fact]
    public void TextNormalizer_PreservesContentAndLineBreaks()
    {
        Assert.Equal("hola (mundo)", TextNormalizer.Normalize("  hola \t  (mundo)  "));
        Assert.Equal("línea uno\n\nlínea dos", TextNormalizer.Normalize("línea uno\r\n\r\n\r\nlínea dos"));
        Assert.Equal("Ñandú, ¿qué tal?", TextNormalizer.Normalize("Ñandú,   ¿qué tal?"));
        Assert.Equal(string.Empty, TextNormalizer.Normalize(null));
        Assert.Equal("a b c", TextNormalizer.JoinUtterances(["a", "  ", "b", "c"]));
    }

    [Fact]
    public void LogRedaction_RemovesSecrets()
    {
        Assert.DoesNotContain("abcdefghijklmnop", LogRedaction.Sanitize("Authorization: Bearer fake-token"));
        Assert.DoesNotContain("1234567890abcdef", LogRedaction.Sanitize("key sk-fake-token-for-tests was rejected"));
        Assert.DoesNotContain("abcdefghij", LogRedaction.Sanitize("oc_sk_abcdefghij leaked"));
        Assert.Contains("***", LogRedaction.Sanitize("x-api-key: abcdefghijklmnop"));

        // Providers often echo a masked key ("sk-test-****0000"); the whole shape must still go.
        var masked = LogRedaction.Sanitize("Incorrect API key provided: sk-test-****************0000. Check your account.");
        Assert.DoesNotContain("sk-test", masked);
        Assert.Contains("Check your account.", masked);
    }
}

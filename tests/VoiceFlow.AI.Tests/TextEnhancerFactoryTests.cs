using VoiceFlow.AI.Adapters;
using VoiceFlow.Core.Ai;
using Xunit;

namespace VoiceFlow.AI.Tests;

public sealed class TextEnhancerFactoryTests
{
    private static AiSettings Settings(string providerId, bool confirmed = false, string model = "test-model") => new()
    {
        Enabled = true,
        MaxInputCharacters = 4000,
        Provider = new ProviderConfig
        {
            ProviderId = providerId,
            ModelId = model,
            HasConfirmedUsageTerms = confirmed,
        },
    };

    [Fact]
    public async Task DisabledAi_ReturnsNull()
    {
        using var factory = new TextEnhancerFactory(_ => "key");
        var settings = Settings(ProviderIds.OpenAi);
        settings.Enabled = false;

        Assert.Null(await factory.CreateAsync(settings, CancellationToken.None));
    }

    [Fact]
    public async Task Mock_NeedsNoKey()
    {
        using var factory = new TextEnhancerFactory(_ => null);
        var enhancer = await factory.CreateAsync(Settings(ProviderIds.Mock, model: "offline-normalizer"), CancellationToken.None);

        Assert.NotNull(enhancer);
        Assert.IsType<MockTextEnhancer>(enhancer);
    }

    [Fact]
    public async Task MissingKey_ReturnsNullSoRawTextIsUsed()
    {
        using var factory = new TextEnhancerFactory(_ => null);
        Assert.Null(await factory.CreateAsync(Settings(ProviderIds.OpenAi), CancellationToken.None));
    }

    [Fact]
    public async Task CredentialsAreLookedUpPerProvider()
    {
        var requested = new List<string>();
        using var factory = new TextEnhancerFactory(target =>
        {
            requested.Add(target);
            return "key";
        });

        await factory.CreateAsync(Settings(ProviderIds.OpenAi), CancellationToken.None);
        await factory.CreateAsync(Settings(ProviderIds.Gemini), CancellationToken.None);

        Assert.Equal(["VoiceFlow/openai", "VoiceFlow/gemini"], requested);
    }

    [Fact]
    public async Task OpenCodeGo_DiagnosticsWorkWithoutAcknowledgementButDictationIsRefused()
    {
        var handler = StubHttpHandler.Responding("""{"data":[{"id":"glm-5.3-flash"}]}""");
        using var factory = new TextEnhancerFactory(_ => "go-key", handlerFactory: () => handler);

        var enhancer = await factory.CreateAsync(Settings(ProviderIds.OpenCodeGo, confirmed: false), CancellationToken.None);
        Assert.NotNull(enhancer);

        var models = await enhancer!.GetAvailableModelsAsync(CancellationToken.None);
        Assert.Single(models);

        var exception = await Assert.ThrowsAsync<EnhancementException>(() =>
            enhancer.EnhanceAsync(
                PromptComposer.Create("texto", TextEnhancementProfiles.Get(null)),
                CancellationToken.None));

        Assert.Equal(EnhancementErrorCode.UsageNotPermitted, exception.Code);
        Assert.Contains("not explicitly approved", exception.Message);
    }

    [Fact]
    public async Task OpenCodeGo_WorksOnlyWithExplicitConfirmation()
    {
        var handler = StubHttpHandler.Responding("""{"choices":[{"message":{"content":"ok"}}]}""");
        using var factory = new TextEnhancerFactory(
            _ => "go-key",
            handlerFactory: () => handler);

        var enhancer = await factory.CreateAsync(Settings(ProviderIds.OpenCodeGo, confirmed: true), CancellationToken.None);
        Assert.NotNull(enhancer);

        await enhancer!.EnhanceAsync(
            PromptComposer.Create("texto", TextEnhancementProfiles.Get(null)),
            CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("voiceflow/0.1", request.Header("User-Agent"));
        Assert.True(request.HasHeader("x-opencode-session"));
    }

    [Fact]
    public async Task LocalProviders_DoNotRequireApiKeys()
    {
        using var factory = new TextEnhancerFactory(_ => null);
        var enhancer = await factory.CreateAsync(Settings(ProviderIds.Ollama, model: "llama"), CancellationToken.None);

        Assert.NotNull(enhancer);
        Assert.Equal(ProviderIds.Ollama, enhancer!.ProviderId);
    }

    [Fact]
    public async Task CustomBaseUrlAndModel_AreUsedWithoutRecompiling()
    {
        var handler = StubHttpHandler.Responding("""{"choices":[{"message":{"content":"ok"}}]}""");
        using var factory = new TextEnhancerFactory(_ => "key", handlerFactory: () => handler);

        var settings = Settings("company-gateway", model: "internal-model");
        settings.Provider.ApiBaseUrl = "https://gateway.internal/v1";

        var enhancer = await factory.CreateAsync(settings, CancellationToken.None);
        await enhancer!.EnhanceAsync(
            PromptComposer.Create("texto", TextEnhancementProfiles.Get(null)),
            CancellationToken.None);

        Assert.Equal("https://gateway.internal/v1/chat/completions", handler.Requests[0].Url);
        Assert.Contains("internal-model", handler.Requests[0].Body);
    }

    [Fact]
    public async Task LongInput_IsChunkedIntoSeveralRequests()
    {
        var handler = StubHttpHandler.Responding("""{"choices":[{"message":{"content":"pieza"}}]}""");
        using var factory = new TextEnhancerFactory(_ => "key", handlerFactory: () => handler);

        var settings = Settings(ProviderIds.OpenAi);
        settings.MaxInputCharacters = 200;
        var enhancer = await factory.CreateAsync(settings, CancellationToken.None);

        var text = string.Join(" ", Enumerable.Range(1, 60).Select(i => $"frase numero {i}."));
        var result = await enhancer!.EnhanceAsync(
            PromptComposer.Create(text, TextEnhancementProfiles.Get(null)),
            CancellationToken.None);

        Assert.True(handler.Requests.Count > 1, $"expected chunking, saw {handler.Requests.Count} request(s)");
        Assert.Contains("pieza", result.Text);
    }

    [Fact]
    public async Task CustomProviderWithoutBaseUrl_FailsWithClearMessage()
    {
        using var factory = new TextEnhancerFactory(_ => "key");
        var settings = Settings(ProviderIds.OpenAiCompatible, model: "m");
        settings.Provider.ApiBaseUrl = string.Empty;

        var exception = await Assert.ThrowsAsync<EnhancementException>(() =>
            factory.CreateAsync(settings, CancellationToken.None));

        Assert.Equal(EnhancementErrorCode.NotConfigured, exception.Code);
        Assert.Contains("base URL", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ConsoleProvider_UsesDocumentedGatewayAndSessionHeader()
    {
        var handler = StubHttpHandler.Responding("""{"choices":[{"message":{"content":"ok"}}]}""");
        using var factory = new TextEnhancerFactory(_ => "console-key", handlerFactory: () => handler);

        var enhancer = await factory.CreateAsync(Settings(ProviderIds.OpenCodeConsole), CancellationToken.None);
        await enhancer!.EnhanceAsync(
            PromptComposer.Create("texto", TextEnhancementProfiles.Get(null)),
            CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://opencode.ai/inference/openai/v1/chat/completions", request.Url);
        Assert.True(request.HasHeader("x-opencode-session"));
        Assert.Equal("Bearer console-key", request.Header("Authorization"));
    }
}

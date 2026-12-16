using System.Net;
using System.Text.Json;
using VoiceFlow.AI.Adapters;
using VoiceFlow.Core.Ai;
using Xunit;

namespace VoiceFlow.AI.Tests;

public sealed class OpenAiCompatibleAdapterTests
{
    private static readonly TextEnhancementProfile Profile =
        TextEnhancementProfiles.Get(TextEnhancementProfiles.StandardId);

    private static OpenAiCompatibleTextEnhancer Create(StubHttpHandler handler, string? key = "secret-key") =>
        new(
            "openai",
            "Test OpenAI",
            new HttpClient(handler, disposeHandler: false),
            "https://api.example.com/v1",
            "test-model",
            key);

    [Fact]
    public async Task Request_HasExpectedShapeAndNoTemperatureByDefault()
    {
        var handler = StubHttpHandler.Responding(
            """{"choices":[{"message":{"content":"Hello, world."}}]}""");
        var enhancer = Create(handler);

        var result = await enhancer.EnhanceAsync(
            PromptComposer.Create("hello world", Profile, 256),
            CancellationToken.None);

        Assert.Equal("Hello, world.", result.Text);
        Assert.Equal("test-model", result.ModelId);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.example.com/v1/chat/completions", request.Url);
        Assert.Equal("Bearer secret-key", request.Header("Authorization"));

        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal("test-model", body.RootElement.GetProperty("model").GetString());
        Assert.Equal(256, body.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.False(body.RootElement.TryGetProperty("temperature", out _));

        var messages = body.RootElement.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal(Profile.SystemPrompt, messages[0].GetProperty("content").GetString());
        Assert.Contains("hello world", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Temperature_IsSentOnlyWhenRequested()
    {
        var handler = StubHttpHandler.Responding(
            """{"choices":[{"message":{"content":"ok"}}]}""");
        var enhancer = Create(handler);

        await enhancer.EnhanceAsync(
            PromptComposer.Create("texto", Profile, 128, temperature: 0.3),
            CancellationToken.None);

        using var body = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.Equal(0.3, body.RootElement.GetProperty("temperature").GetDouble(), 3);
    }

    [Fact]
    public async Task ContentParts_AreJoined()
    {
        var handler = StubHttpHandler.Responding(
            """{"choices":[{"message":{"content":[{"type":"text","text":"Hola "},{"type":"text","text":"mundo."}]}}]}""");
        var result = await Create(handler).EnhanceAsync(
            PromptComposer.Create("hola mundo", Profile),
            CancellationToken.None);

        Assert.Equal("Hola mundo.", result.Text);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, EnhancementErrorCode.NotAuthorized, 401)]
    [InlineData(HttpStatusCode.Forbidden, EnhancementErrorCode.NotAuthorized, 403)]
    [InlineData((HttpStatusCode)429, EnhancementErrorCode.RateLimited, 429)]
    [InlineData(HttpStatusCode.InternalServerError, EnhancementErrorCode.ProviderUnavailable, 500)]
    [InlineData(HttpStatusCode.NotFound, EnhancementErrorCode.Unknown, 404)]
    public async Task HttpErrors_AreMappedAndSanitized(
        HttpStatusCode status,
        EnhancementErrorCode expected,
        int expectedCode)
    {
        var handler = StubHttpHandler.Responding(
            """{"error":{"type":"auth_error","message":"Incorrect API key provided: secret-key"}}""",
            status);

        var exception = await Assert.ThrowsAsync<EnhancementException>(() =>
            Create(handler).EnhanceAsync(PromptComposer.Create("texto", Profile), CancellationToken.None));

        Assert.Equal(expected, exception.Code);
        Assert.Equal(expectedCode, exception.HttpStatusCode);
        Assert.Contains("Incorrect API key provided", exception.Message);
        Assert.DoesNotContain("secret-key", exception.Message);
    }

    [Fact]
    public async Task MalformedJson_IsInvalidResponse()
    {
        var handler = StubHttpHandler.Responding("<html>gateway error</html>");
        var exception = await Assert.ThrowsAsync<EnhancementException>(() =>
            Create(handler).EnhanceAsync(PromptComposer.Create("texto", Profile), CancellationToken.None));
        Assert.Equal(EnhancementErrorCode.InvalidResponse, exception.Code);
    }

    [Fact]
    public async Task EmptyCompletion_IsInvalidResponse()
    {
        var handler = StubHttpHandler.Responding("""{"choices":[{"message":{"content":"   "}}]}""");
        var exception = await Assert.ThrowsAsync<EnhancementException>(() =>
            Create(handler).EnhanceAsync(PromptComposer.Create("texto", Profile), CancellationToken.None));
        Assert.Equal(EnhancementErrorCode.InvalidResponse, exception.Code);
    }

    [Fact]
    public async Task Timeout_IsReportedAsTimeout()
    {
        var handler = new StubHttpHandler(_ => throw new TaskCanceledException("timeout"));
        var exception = await Assert.ThrowsAsync<EnhancementException>(() =>
            Create(handler).EnhanceAsync(PromptComposer.Create("texto", Profile), CancellationToken.None));
        Assert.Equal(EnhancementErrorCode.Timeout, exception.Code);
    }

    [Fact]
    public async Task NetworkFailure_IsReportedAsNetwork()
    {
        var handler = new StubHttpHandler(_ => throw new HttpRequestException("no route"));
        var exception = await Assert.ThrowsAsync<EnhancementException>(() =>
            Create(handler).EnhanceAsync(PromptComposer.Create("texto", Profile), CancellationToken.None));
        Assert.Equal(EnhancementErrorCode.Network, exception.Code);
    }

    [Fact]
    public async Task Cancellation_PropagatesWithoutBecomingTimeout()
    {
        var handler = new StubHttpHandler(_ => throw new TaskCanceledException());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Create(handler).EnhanceAsync(PromptComposer.Create("texto", Profile), cancellation.Token));
    }

    [Fact]
    public async Task EmptyInput_IsRejectedBeforeAnyRequest()
    {
        var handler = StubHttpHandler.Responding("{}");
        var exception = await Assert.ThrowsAsync<EnhancementException>(() =>
            Create(handler).EnhanceAsync(new EnhancementRequest("   ", "system"), CancellationToken.None));

        Assert.Equal(EnhancementErrorCode.EmptyInput, exception.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ModelList_IsParsed()
    {
        var handler = StubHttpHandler.Responding(
            """{"object":"list","data":[{"id":"model-a","name":"Model A"},{"id":"model-b"}]}""");
        var models = await Create(handler).GetAvailableModelsAsync(CancellationToken.None);

        Assert.Equal(2, models.Count);
        Assert.Equal("model-a", models[0].Id);
        Assert.Equal("Model A", models[0].DisplayName);
        Assert.Equal("https://api.example.com/v1/models", handler.Requests[0].Url);
        Assert.Equal("Bearer secret-key", handler.Requests[0].Header("Authorization"));
    }

    [Fact]
    public async Task ValidateConnection_ReportsSuccessAndModels()
    {
        var handler = StubHttpHandler.Responding("""{"data":[{"id":"m1"}]}""");
        var result = await Create(handler).ValidateConnectionAsync(CancellationToken.None);

        Assert.True(result.Success);
        Assert.Single(result.Models!);
    }

    [Fact]
    public async Task ValidateConnection_ReportsAuthFailure()
    {
        var handler = StubHttpHandler.Responding("""{"error":{"message":"bad key"}}""", HttpStatusCode.Unauthorized);
        var result = await Create(handler).ValidateConnectionAsync(CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(401, result.HttpStatusCode);
    }
}

public sealed class AnthropicAndGeminiAdapterTests
{
    private static readonly TextEnhancementProfile Profile =
        TextEnhancementProfiles.Get(TextEnhancementProfiles.StandardId);

    [Fact]
    public async Task Anthropic_UsesMessagesApiAndParsesTextBlocks()
    {
        var handler = StubHttpHandler.Responding(
            """{"content":[{"type":"text","text":"Texto corregido."}],"stop_reason":"end_turn"}""");
        var enhancer = new AnthropicTextEnhancer(
            new HttpClient(handler, disposeHandler: false),
            "https://api.anthropic.com/v1",
            "claude-test",
            "anthropic-key");

        var result = await enhancer.EnhanceAsync(
            PromptComposer.Create("texto", Profile, 300, 0.2),
            CancellationToken.None);

        Assert.Equal("Texto corregido.", result.Text);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://api.anthropic.com/v1/messages", request.Url);
        Assert.Equal("anthropic-key", request.Header("x-api-key"));
        Assert.Equal("2023-06-01", request.Header("anthropic-version"));

        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal("claude-test", body.RootElement.GetProperty("model").GetString());
        Assert.Equal(Profile.SystemPrompt, body.RootElement.GetProperty("system").GetString());
        Assert.Contains("texto", body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Gemini_UsesGenerateContentAndApiKeyHeader()
    {
        var handler = StubHttpHandler.Responding(
            """{"candidates":[{"content":{"parts":[{"text":"Texto limpio."}]}}]}""");
        var enhancer = new GeminiTextEnhancer(
            new HttpClient(handler, disposeHandler: false),
            "https://generativelanguage.googleapis.com/v1beta",
            "gemini-test",
            "gemini-key");

        var result = await enhancer.EnhanceAsync(
            PromptComposer.Create("texto", Profile, 200),
            CancellationToken.None);

        Assert.Equal("Texto limpio.", result.Text);
        var request = Assert.Single(handler.Requests);
        Assert.Contains("/models/gemini-test:generateContent", request.Url);
        Assert.Equal("gemini-key", request.Header("x-goog-api-key"));

        using var body = JsonDocument.Parse(request.Body!);
        Assert.Equal(
            Profile.SystemPrompt,
            body.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString());
        Assert.Equal(
            "texto",
            ExtractTranscript(body.RootElement.GetProperty("contents")[0].GetProperty("parts")[0].GetProperty("text").GetString()!));
    }

    [Fact]
    public async Task Gemini_ModelListStripsModelsPrefix()
    {
        var handler = StubHttpHandler.Responding(
            """{"models":[{"name":"models/gemini-a","displayName":"Gemini A","inputTokenLimit":1000}]}""");
        var enhancer = new GeminiTextEnhancer(
            new HttpClient(handler, disposeHandler: false),
            "https://generativelanguage.googleapis.com/v1beta",
            "gemini-test",
            "gemini-key");

        var models = await enhancer.GetAvailableModelsAsync(CancellationToken.None);
        Assert.Equal("gemini-a", Assert.Single(models).Id);
    }

    [Fact]
    public async Task GeminiBlockedResponse_IsInvalidResponse()
    {
        var handler = StubHttpHandler.Responding(
            """{"promptFeedback":{"blockReason":"SAFETY"},"candidates":[]}""");
        var enhancer = new GeminiTextEnhancer(
            new HttpClient(handler, disposeHandler: false),
            "https://generativelanguage.googleapis.com/v1beta",
            "gemini-test",
            "gemini-key");

        var exception = await Assert.ThrowsAsync<EnhancementException>(() =>
            enhancer.EnhanceAsync(PromptComposer.Create("texto", Profile), CancellationToken.None));
        Assert.Equal(EnhancementErrorCode.InvalidResponse, exception.Code);
        Assert.Contains("SAFETY", exception.Message);
    }

    private static string ExtractTranscript(string prompt)
    {
        const string open = "<transcript>";
        const string close = "</transcript>";
        var start = prompt.IndexOf(open, StringComparison.Ordinal);
        if (start < 0)
        {
            return prompt;
        }

        start += open.Length;
        var end = prompt.IndexOf(close, start, StringComparison.Ordinal);
        return (end < 0 ? prompt[start..] : prompt[start..end]).Trim();
    }
}

public sealed class MockAndOpenCodeTests
{
    [Fact]
    public async Task Mock_NormalizesWithoutNetwork()
    {
        var enhancer = new MockTextEnhancer();
        var result = await enhancer.EnhanceAsync(
            PromptComposer.Create("  hola   hola   mundo  ", TextEnhancementProfiles.Get(null)),
            CancellationToken.None);

        Assert.Equal("Hola mundo", result.Text);
        Assert.Equal("offline-normalizer", result.ModelId);
    }

    [Fact]
    public async Task Mock_CanSimulateFailure()
    {
        var enhancer = new MockTextEnhancer(new MockEnhancerOptions { FailWith = EnhancementErrorCode.ProviderUnavailable });
        var exception = await Assert.ThrowsAsync<EnhancementException>(() =>
            enhancer.EnhanceAsync(PromptComposer.Create("texto", TextEnhancementProfiles.Get(null)), CancellationToken.None));
        Assert.Equal(EnhancementErrorCode.ProviderUnavailable, exception.Code);
    }

    [Fact]
    public async Task OpenCodeGo_UsageParsesPublishedSchema()
    {
        const string json = """
            {
              "usage": {
                "rolling":  { "status": "ok", "percent": 30, "resetsAt": "2026-11-21T15:00:00.000Z" },
                "weekly":   { "status": "rate-limited", "percent": 100, "resetsAt": "2026-11-23T00:00:00.000Z" },
                "monthly":  { "status": "ok", "percent": 50, "resetsAt": "2026-12-01T00:00:00.000Z" }
              }
            }
            """;
        var handler = StubHttpHandler.Responding(json);
        var enhancer = new OpenCodeGoTextEnhancer(
            new HttpClient(handler, disposeHandler: false),
            OpenCodeGoTextEnhancer.DefaultBaseUrl,
            "deepseek-v4.1-flash",
            "go-key",
            "ses_test");

        var usage = await enhancer.GetUsageAsync(CancellationToken.None);

        Assert.Equal(3, usage.Meters.Count);
        Assert.Equal(30, usage.Meters["rolling"].Percent);
        Assert.Equal("rate-limited", usage.Meters["weekly"].Status);
        Assert.Equal("https://opencode.ai/inference/go/v1/usage", handler.Requests[0].Url);
        Assert.Equal("Bearer go-key", handler.Requests[0].Header("Authorization"));
    }

    [Fact]
    public async Task OpenCodeGo_IdentifiesItselfAndSendsSessionHeader()
    {
        var handler = StubHttpHandler.Responding("""{"choices":[{"message":{"content":"ok"}}]}""");
        var enhancer = new OpenCodeGoTextEnhancer(
            new HttpClient(handler, disposeHandler: false),
            OpenCodeGoTextEnhancer.DefaultBaseUrl,
            "glm-5.3-flash",
            "go-key",
            "ses_stable",
            inferenceAcknowledged: true);

        await enhancer.EnhanceAsync(PromptComposer.Create("texto", TextEnhancementProfiles.Get(null)), CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://opencode.ai/inference/go/openai/v1/chat/completions", request.Url);
        Assert.Equal("voiceflow/0.1", request.Header("User-Agent"));
        Assert.Equal("ses_stable", request.Header("x-opencode-session"));
        Assert.Equal("Bearer go-key", request.Header("Authorization"));
    }

    [Fact]
    public async Task OpenCodeGo_ToleratesBaseUrlWithChatPath()
    {
        var handler = StubHttpHandler.Responding("""{"choices":[{"message":{"content":"ok"}}]}""");
        var enhancer = new OpenCodeGoTextEnhancer(
            new HttpClient(handler, disposeHandler: false),
            "https://opencode.ai/inference/go/openai/v1",
            "glm-5.3-flash",
            "go-key",
            "ses_stable",
            inferenceAcknowledged: true);

        await enhancer.EnhanceAsync(PromptComposer.Create("texto", TextEnhancementProfiles.Get(null)), CancellationToken.None);

        Assert.Equal(
            "https://opencode.ai/inference/go/openai/v1/chat/completions",
            Assert.Single(handler.Requests).Url);
    }

    [Fact]
    public async Task OpenCodeGo_DisablesReasoningSoTheModelReturnsText()
    {
        var handler = StubHttpHandler.Responding("""{"choices":[{"message":{"content":"ok"}}]}""");
        var enhancer = new OpenCodeGoTextEnhancer(
            new HttpClient(handler, disposeHandler: false),
            OpenCodeGoTextEnhancer.DefaultBaseUrl,
            "glm-5.3-flash",
            "go-key",
            "ses_stable",
            inferenceAcknowledged: true);

        await enhancer.EnhanceAsync(
            PromptComposer.Create("texto", TextEnhancementProfiles.Get(null)),
            CancellationToken.None);

        using var body = JsonDocument.Parse(Assert.Single(handler.Requests).Body!);
        Assert.Equal("none", body.RootElement.GetProperty("reasoning_effort").GetString());
    }

    [Fact]
    public async Task OpenCodeGo_RetriesWithoutReasoningWhenModelRejectsNone()
    {
        var calls = 0;
        var handler = new StubHttpHandler(_ =>
        {
            calls++;
            if (calls == 1)
            {
                return StubHttpHandler.Json(
                    """{"error":{"message":"Upstream request failed: [invalid_request_error] Model 'iceman-contributor-free' does not support reasoning_effort='none'; supported values: low, medium, high, xhigh, max."}}""",
                    HttpStatusCode.BadRequest);
            }
            return StubHttpHandler.Json("""{"choices":[{"message":{"content":"ok"}}]}""");
        });
        var enhancer = new OpenCodeGoTextEnhancer(
            new HttpClient(handler, disposeHandler: false),
            OpenCodeGoTextEnhancer.DefaultBaseUrl,
            "iceman-contributor-free",
            "go-key",
            "ses_stable",
            inferenceAcknowledged: true);

        var result = await enhancer.EnhanceAsync(
            PromptComposer.Create("texto", TextEnhancementProfiles.Get(null)),
            CancellationToken.None);

        Assert.Equal("ok", result.Text);
        Assert.Equal(2, handler.Requests.Count);
        using var first = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.Equal("none", first.RootElement.GetProperty("reasoning_effort").GetString());
        using var second = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.False(second.RootElement.TryGetProperty("reasoning_effort", out _));
    }

    [Fact]
    public async Task SamePrompt_IsSentToEveryProvider()
    {
        var openAiHandler = StubHttpHandler.Responding("""{"choices":[{"message":{"content":"ok"}}]}""");
        var anthropicHandler = StubHttpHandler.Responding("""{"content":[{"type":"text","text":"ok"}]}""");
        var profile = TextEnhancementProfiles.Get(null);
        var request = PromptComposer.Create("texto de prueba", profile);

        await new OpenAiCompatibleTextEnhancer(
                "openai", "OpenAI", new HttpClient(openAiHandler, false), "https://api.example.com/v1", "m", "k")
            .EnhanceAsync(request, CancellationToken.None);

        await new AnthropicTextEnhancer(
                new HttpClient(anthropicHandler, false), "https://api.anthropic.com/v1", "m", "k")
            .EnhanceAsync(request, CancellationToken.None);

        using var openAiBody = JsonDocument.Parse(openAiHandler.Requests[0].Body!);
        using var anthropicBody = JsonDocument.Parse(anthropicHandler.Requests[0].Body!);
        Assert.Equal(
            profile.SystemPrompt,
            openAiBody.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
        Assert.Equal(
            profile.SystemPrompt,
            anthropicBody.RootElement.GetProperty("system").GetString());
    }

    private static string ExtractTranscript(string prompt)
    {
        const string open = "<transcript>";
        const string close = "</transcript>";
        var start = prompt.IndexOf(open, StringComparison.Ordinal);
        if (start < 0)
        {
            return prompt;
        }

        start += open.Length;
        var end = prompt.IndexOf(close, start, StringComparison.Ordinal);
        return (end < 0 ? prompt[start..] : prompt[start..end]).Trim();
    }
}

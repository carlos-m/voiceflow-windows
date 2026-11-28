using System.Diagnostics;
using System.Text.Json;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;

namespace VoiceFlow.AI.Adapters;

/// <summary>Google Gemini generateContent adapter.</summary>
public sealed class GeminiTextEnhancer : Http.HttpTextEnhancerBase
{
    private readonly string _baseUrl;
    private readonly string _model;
    private readonly string _apiKey;

    public GeminiTextEnhancer(
        HttpClient http,
        string baseUrl,
        string model,
        string apiKey,
        IAppLogger? logger = null)
        : base("gemini", "Google Gemini", http, logger, apiKey)
    {
        _baseUrl = (string.IsNullOrWhiteSpace(baseUrl)
            ? "https://generativelanguage.googleapis.com/v1beta"
            : baseUrl).TrimEnd('/');
        _model = model.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? model["models/".Length..] : model;
        _apiKey = apiKey;
    }

    public override ProviderCapabilities Capabilities { get; } = new(
        SupportsModelListing: true,
        SupportsTemperature: true,
        MaxInputCharacters: 200_000,
        MaxOutputTokens: 8192,
        RequiresApiKey: true);

    public override async Task<EnhancementResult> EnhanceAsync(EnhancementRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            throw new EnhancementException(EnhancementErrorCode.EmptyInput, "There is no text to correct.", ProviderId);
        }

        if (string.IsNullOrWhiteSpace(_model))
        {
            throw new EnhancementException(EnhancementErrorCode.NotConfigured, "No model is selected for this provider.", ProviderId);
        }

        var generationConfig = new Dictionary<string, object?>
        {
            ["maxOutputTokens"] = Math.Clamp(request.MaxOutputTokens, 16, 32_000),
        };
        if (request.Temperature > 0)
        {
            generationConfig["temperature"] = request.Temperature;
        }

        var payload = new Dictionary<string, object?>
        {
            ["systemInstruction"] = new Dictionary<string, object?>
            {
                ["parts"] = new object[] { new Dictionary<string, string> { ["text"] = request.SystemPrompt } },
            },
            ["contents"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["role"] = "user",
                    ["parts"] = new object[] { new Dictionary<string, string> { ["text"] = request.Text } },
                },
            },
            ["generationConfig"] = generationConfig,
        };

        var url = $"{_baseUrl}/models/{_model}:generateContent";
        var stopwatch = Stopwatch.StartNew();
        using var document = await PostJsonAsync(url, payload, ApplyHeaders, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        var text = ExtractText(document.RootElement);
        if (string.IsNullOrWhiteSpace(text))
        {
            var reason = document.RootElement.TryGetProperty("promptFeedback", out var feedback)
                         && feedback.TryGetProperty("blockReason", out var block)
                ? $" (blocked: {block})"
                : string.Empty;
            throw new EnhancementException(
                EnhancementErrorCode.InvalidResponse,
                $"Google Gemini returned an empty correction{reason}.",
                ProviderId);
        }

        return new EnhancementResult(text, ProviderId, _model, stopwatch.Elapsed, request.Text.Length, text.Length);
    }

    public override async Task<ConnectionTestResult> ValidateConnectionAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var models = await GetAvailableModelsAsync(cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();
            return new ConnectionTestResult(
                true,
                $"Connected to Google Gemini. {models.Count} model(s) available.",
                200,
                stopwatch.Elapsed,
                models);
        }
        catch (EnhancementException ex)
        {
            return FailedConnectionTest(stopwatch, ex);
        }
    }

    public override async Task<IReadOnlyList<ProviderModel>> GetAvailableModelsAsync(CancellationToken cancellationToken)
    {
        using var document = await GetAsync(_baseUrl + "/models?pageSize=200", ApplyHeaders, cancellationToken)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("models", out var modelsElement)
            || modelsElement.ValueKind != JsonValueKind.Array)
        {
            throw new EnhancementException(
                EnhancementErrorCode.InvalidResponse,
                "Google Gemini returned an unexpected model list.",
                ProviderId);
        }

        var models = new List<ProviderModel>();
        foreach (var item in modelsElement.EnumerateArray())
        {
            if (!item.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var name = nameElement.GetString();
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var id = name.StartsWith("models/", StringComparison.OrdinalIgnoreCase) ? name["models/".Length..] : name;
            string? display = null;
            if (item.TryGetProperty("displayName", out var displayElement) && displayElement.ValueKind == JsonValueKind.String)
            {
                display = displayElement.GetString();
            }

            int? context = null;
            if (item.TryGetProperty("inputTokenLimit", out var limit) && limit.TryGetInt32(out var limitValue))
            {
                context = limitValue;
            }

            models.Add(new ProviderModel(id, display, context));
        }

        return models;
    }

    private void ApplyHeaders(HttpRequestMessage message)
    {
        message.Headers.TryAddWithoutValidation("x-goog-api-key", _apiKey);
    }

    private static string? ExtractText(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var candidates)
            || candidates.ValueKind != JsonValueKind.Array
            || candidates.GetArrayLength() == 0)
        {
            return null;
        }

        if (!candidates[0].TryGetProperty("content", out var content)
            || !content.TryGetProperty("parts", out var parts)
            || parts.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var builder = new List<string>();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
            {
                builder.Add(text.GetString() ?? string.Empty);
            }
        }

        return string.Concat(builder);
    }
}

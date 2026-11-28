using System.Diagnostics;
using System.Text.Json;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;

namespace VoiceFlow.AI.Adapters;

/// <summary>Anthropic Messages API adapter.</summary>
public sealed class AnthropicTextEnhancer : Http.HttpTextEnhancerBase
{
    public const string ApiVersion = "2023-06-01";

    private readonly string _baseUrl;
    private readonly string _model;
    private readonly string _apiKey;

    public AnthropicTextEnhancer(
        HttpClient http,
        string baseUrl,
        string model,
        string apiKey,
        IAppLogger? logger = null)
        : base("anthropic", "Anthropic Claude", http, logger, apiKey)
    {
        _baseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? "https://api.anthropic.com/v1" : baseUrl).TrimEnd('/');
        _model = model;
        _apiKey = apiKey;
    }

    public override ProviderCapabilities Capabilities { get; } = new(
        SupportsModelListing: true,
        SupportsTemperature: true,
        MaxInputCharacters: 180_000,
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

        var payload = new Dictionary<string, object?>
        {
            ["model"] = _model,
            ["max_tokens"] = Math.Clamp(request.MaxOutputTokens, 16, 32_000),
            ["system"] = request.SystemPrompt,
            ["messages"] = new object[]
            {
                new Dictionary<string, string> { ["role"] = "user", ["content"] = request.Text },
            },
        };

        if (request.Temperature > 0)
        {
            payload["temperature"] = request.Temperature;
        }

        var stopwatch = Stopwatch.StartNew();
        using var document = await PostJsonAsync(_baseUrl + "/messages", payload, ApplyHeaders, cancellationToken)
            .ConfigureAwait(false);
        stopwatch.Stop();

        var text = ExtractText(document.RootElement);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new EnhancementException(
                EnhancementErrorCode.InvalidResponse,
                "Anthropic Claude returned an empty correction.",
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
                $"Connected to Anthropic. {models.Count} model(s) available.",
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
        using var document = await GetAsync(_baseUrl + "/models?limit=100", ApplyHeaders, cancellationToken)
            .ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            throw new EnhancementException(
                EnhancementErrorCode.InvalidResponse,
                "Anthropic returned an unexpected model list.",
                ProviderId);
        }

        var models = new List<ProviderModel>();
        foreach (var item in data.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idElement) || idElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var id = idElement.GetString();
            if (string.IsNullOrWhiteSpace(id))
            {
                continue;
            }

            string? name = null;
            if (item.TryGetProperty("display_name", out var displayElement) && displayElement.ValueKind == JsonValueKind.String)
            {
                name = displayElement.GetString();
            }

            models.Add(new ProviderModel(id, name));
        }

        return models;
    }

    private void ApplyHeaders(HttpRequestMessage message)
    {
        message.Headers.TryAddWithoutValidation("x-api-key", _apiKey);
        message.Headers.TryAddWithoutValidation("anthropic-version", ApiVersion);
    }

    private static string? ExtractText(JsonElement root)
    {
        if (!root.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind == JsonValueKind.Object
                && block.TryGetProperty("type", out var type)
                && type.GetString() == "text"
                && block.TryGetProperty("text", out var textElement)
                && textElement.ValueKind == JsonValueKind.String)
            {
                parts.Add(textElement.GetString() ?? string.Empty);
            }
        }

        return string.Concat(parts);
    }
}

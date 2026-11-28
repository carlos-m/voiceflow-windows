using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;

namespace VoiceFlow.AI.Adapters;

/// <summary>
/// Adapter for any OpenAI-compatible Chat Completions endpoint: OpenAI, OpenCode Console,
/// Ollama, LM Studio, vLLM, OpenRouter and custom gateways.
/// </summary>
public sealed class OpenAiCompatibleTextEnhancer : Http.HttpTextEnhancerBase
{
    private readonly string _chatCompletionsUrl;
    private readonly string? _modelsUrl;
    private readonly string? _apiKey;
    private readonly string _model;
    private readonly Action<HttpRequestMessage>? _extraHeaders;
    private readonly ProviderCapabilities _capabilities;

    public OpenAiCompatibleTextEnhancer(
        string providerId,
        string displayName,
        HttpClient http,
        string baseUrl,
        string model,
        string? apiKey,
        string? modelsUrl = null,
        Action<HttpRequestMessage>? extraHeaders = null,
        ProviderCapabilities? capabilities = null,
        IAppLogger? logger = null)
        : base(providerId, displayName, http, logger, apiKey)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new ArgumentException("A base URL is required for an OpenAI-compatible provider.", nameof(baseUrl));
        }

        var normalized = baseUrl.TrimEnd('/');
        _chatCompletionsUrl = normalized.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
            ? normalized
            : normalized + "/chat/completions";
        _modelsUrl = string.IsNullOrWhiteSpace(modelsUrl) ? normalized + "/models" : modelsUrl.TrimEnd('/');
        _model = model;
        _apiKey = apiKey;
        _extraHeaders = extraHeaders;
        _capabilities = capabilities ?? new ProviderCapabilities(
            SupportsModelListing: true,
            MaxInputCharacters: 24_000,
            MaxOutputTokens: 4096,
            RequiresApiKey: true);
    }

    public override ProviderCapabilities Capabilities => _capabilities;

    public override async Task<EnhancementResult> EnhanceAsync(EnhancementRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            throw new EnhancementException(EnhancementErrorCode.EmptyInput, "There is no text to correct.", ProviderId);
        }

        if (string.IsNullOrWhiteSpace(_model))
        {
            throw new EnhancementException(
                EnhancementErrorCode.NotConfigured,
                "No model is selected for this provider.",
                ProviderId);
        }

        var payload = new Dictionary<string, object?>
        {
            ["model"] = _model,
            ["messages"] = new object[]
            {
                new Dictionary<string, string> { ["role"] = "system", ["content"] = request.SystemPrompt },
                new Dictionary<string, string> { ["role"] = "user", ["content"] = request.Text },
            },
            ["max_tokens"] = Math.Clamp(request.MaxOutputTokens, 16, 32_000),
            ["stream"] = false,
        };

        // Reasoning models reject temperature=0 with HTTP 400. VoiceFlow only sends it when the
        // user opted into a non-zero value, otherwise the provider default is used.
        if (request.Temperature > 0 && _capabilities.SupportsTemperature)
        {
            payload["temperature"] = request.Temperature;
        }

        var stopwatch = Stopwatch.StartNew();
        using var document = await PostJsonAsync(_chatCompletionsUrl, payload, ApplyHeaders, cancellationToken)
            .ConfigureAwait(false);
        stopwatch.Stop();

        var text = ExtractMessageContent(document.RootElement);
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new EnhancementException(
                EnhancementErrorCode.InvalidResponse,
                $"{DisplayName} returned an empty correction.",
                ProviderId);
        }

        return new EnhancementResult(
            text,
            ProviderId,
            _model,
            stopwatch.Elapsed,
            request.Text.Length,
            text.Length);
    }

    public override async Task<ConnectionTestResult> ValidateConnectionAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var models = await GetAvailableModelsAsync(cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();
            var message = models.Count > 0
                ? $"Connected to {DisplayName}. {models.Count} model(s) available."
                : $"Connected to {DisplayName}.";
            return new ConnectionTestResult(true, message, 200, stopwatch.Elapsed, models);
        }
        catch (EnhancementException ex)
        {
            return FailedConnectionTest(stopwatch, ex);
        }
    }

    public override async Task<IReadOnlyList<ProviderModel>> GetAvailableModelsAsync(CancellationToken cancellationToken)
    {
        if (_modelsUrl is null || !_capabilities.SupportsModelListing)
        {
            return Array.Empty<ProviderModel>();
        }

        using var document = await GetAsync(_modelsUrl, ApplyHeaders, cancellationToken).ConfigureAwait(false);
        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            throw new EnhancementException(
                EnhancementErrorCode.InvalidResponse,
                $"{DisplayName} returned an unexpected model list.",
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
            if (item.TryGetProperty("name", out var nameElement) && nameElement.ValueKind == JsonValueKind.String)
            {
                name = nameElement.GetString();
            }

            int? context = null;
            if (item.TryGetProperty("context_length", out var contextElement) && contextElement.TryGetInt32(out var contextValue))
            {
                context = contextValue;
            }

            models.Add(new ProviderModel(id, name, context));
        }

        return models;
    }

    private void ApplyHeaders(HttpRequestMessage message)
    {
        if (!string.IsNullOrWhiteSpace(_apiKey))
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        }

        _extraHeaders?.Invoke(message);
    }

    private static string? ExtractMessageContent(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0)
        {
            return null;
        }

        var choice = choices[0];
        if (!choice.TryGetProperty("message", out var message))
        {
            return null;
        }

        if (!message.TryGetProperty("content", out var content))
        {
            return null;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString();
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var part in content.EnumerateArray())
        {
            if (part.ValueKind == JsonValueKind.String)
            {
                parts.Add(part.GetString() ?? string.Empty);
            }
            else if (part.ValueKind == JsonValueKind.Object
                     && part.TryGetProperty("text", out var textElement)
                     && textElement.ValueKind == JsonValueKind.String)
            {
                parts.Add(textElement.GetString() ?? string.Empty);
            }
        }

        return string.Concat(parts);
    }
}

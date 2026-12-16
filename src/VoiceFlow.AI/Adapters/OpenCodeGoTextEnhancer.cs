using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;

namespace VoiceFlow.AI.Adapters;

public sealed record OpenCodeUsageMeter(string Status, int? Percent, DateTimeOffset? ResetsAt);

public sealed record OpenCodeUsage(IReadOnlyDictionary<string, OpenCodeUsageMeter> Meters)
{
    public string Describe()
    {
        if (Meters.Count == 0)
        {
            return "No usage meters were returned.";
        }

        var parts = new List<string>();
        foreach (var (name, meter) in Meters)
        {
            var percent = meter.Percent is null ? "?" : meter.Percent.Value.ToString(CultureInfo.InvariantCulture) + "%";
            var reset = meter.ResetsAt is null ? string.Empty : $", resets {meter.ResetsAt:yyyy-MM-dd HH:mm} UTC";
            parts.Add($"{name}: {meter.Status} {percent}{reset}");
        }

        return string.Join("; ", parts);
    }
}

/// <summary>
/// OpenCode Go adapter. OpenCode's published policy describes Go as being for OpenCode and other
/// coding agents that send comparable coding-agent traffic; a dictation correction workload is not
/// that. This adapter therefore refuses to run unless the user has recorded explicit confirmation
/// that their use is permitted (ProviderConfig.HasConfirmedUsageTerms), and it never disguises the
/// client: it identifies itself as voiceflow/0.1 and sends the documented x-opencode-session header.
/// </summary>
public sealed class OpenCodeGoTextEnhancer : Http.HttpTextEnhancerBase
{
    public const string ProviderKey = "opencode-go";
    public const string DefaultBaseUrl = "https://opencode.ai/inference/go";
    public const string UserAgent = "voiceflow/0.1";

    public const string UsageNotice =
        "OpenCode Go is documented for OpenCode and other coding agents that send coding-agent traffic. " +
        "Using it from VoiceFlow for dictation is not explicitly approved by OpenCode. VoiceFlow identifies " +
        "itself honestly as voiceflow/0.1 and sends the documented x-opencode-session header, and OpenCode " +
        "monitors traffic for abuse and may rate-limit or restrict this use. Enable dictation only if you " +
        "accept that responsibility for your own subscription.";

    private readonly string _baseUrl;
    private readonly string _model;
    private readonly string _apiKey;
    private readonly string _sessionId;
    private readonly bool _inferenceAcknowledged;

    public OpenCodeGoTextEnhancer(
        HttpClient http,
        string baseUrl,
        string model,
        string apiKey,
        string sessionId,
        bool inferenceAcknowledged = false,
        IAppLogger? logger = null)
        : base(ProviderKey, "OpenCode Go", http, logger, apiKey)
    {
        _baseUrl = (string.IsNullOrWhiteSpace(baseUrl) ? DefaultBaseUrl : baseUrl).TrimEnd('/');
        // Tolerate a base URL copied from the Chat Completions path; this adapter appends API paths itself.
        if (_baseUrl.EndsWith("/openai/v1", StringComparison.OrdinalIgnoreCase))
        {
            _baseUrl = _baseUrl[..^"/openai/v1".Length];
        }

        _model = model;
        _apiKey = apiKey;
        _sessionId = string.IsNullOrWhiteSpace(sessionId) ? "ses_" + Guid.NewGuid().ToString("N") : sessionId;
        _inferenceAcknowledged = inferenceAcknowledged;
    }

    public override ProviderCapabilities Capabilities { get; } = new(
        SupportsModelListing: true,
        SupportsSystemPrompt: true,
        SupportsTemperature: true,
        SupportsCustomBaseUrl: true,
        MaxInputCharacters: 32_000,
        MaxOutputTokens: 4096,
        RequiresApiKey: true,
        Notes: "Only enabled when Go usage is confirmed as permitted.");

    public override async Task<EnhancementResult> EnhanceAsync(EnhancementRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_inferenceAcknowledged)
        {
            throw new EnhancementException(EnhancementErrorCode.UsageNotPermitted, UsageNotice, ProviderId);
        }

        if (string.IsNullOrWhiteSpace(request.Text))
        {
            throw new EnhancementException(EnhancementErrorCode.EmptyInput, "There is no text to correct.", ProviderId);
        }

        if (string.IsNullOrWhiteSpace(_model))
        {
            throw new EnhancementException(EnhancementErrorCode.NotConfigured, "No model is selected for this provider.", ProviderId);
        }

        if (string.IsNullOrWhiteSpace(_apiKey))
        {
            throw new EnhancementException(EnhancementErrorCode.NotConfigured, "An OpenCode Go API key is required.", ProviderId);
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
            // The Go models are reasoning models. Without this they can spend the whole token
            // budget thinking and return "content": null, which used to surface as an empty
            // correction and silently fell back to the raw transcript.
            ["reasoning_effort"] = "none",
        };

        if (request.Temperature > 0)
        {
            payload["temperature"] = request.Temperature;
        }

        var stopwatch = Stopwatch.StartNew();
        JsonDocument? document = null;
        try
        {
            document = await PostJsonAsync(
                    _baseUrl + "/openai/v1/chat/completions",
                    payload,
                    ApplyHeaders,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (EnhancementException ex) when (
            ex.HttpStatusCode == 400 && IsReasoningRejection(ex.Message))
        {
            // Some Go models (e.g. iceman-contributor-free) do not allow disabling reasoning.
            // Drop the field and retry once so those models still work instead of failing every
            // dictation.
            Logger.Warn("OpenCode Go rejected reasoning_effort='none'; retrying without it.");
            payload.Remove("reasoning_effort");
            document = await PostJsonAsync(
                    _baseUrl + "/openai/v1/chat/completions",
                    payload,
                    ApplyHeaders,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        stopwatch.Stop();

        string text = string.Empty;
        try
        {
            text = ExtractContent(document!.RootElement) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new EnhancementException(
                    EnhancementErrorCode.InvalidResponse,
                    "OpenCode Go returned an empty correction.",
                    ProviderId);
            }
        }
        finally
        {
            document?.Dispose();
        }

        return new EnhancementResult(text, ProviderId, _model, stopwatch.Elapsed, request.Text.Length, text.Length);
    }

    public override async Task<ConnectionTestResult> ValidateConnectionAsync(CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var usage = await GetUsageAsync(cancellationToken).ConfigureAwait(false);
            var models = await GetAvailableModelsAsync(cancellationToken).ConfigureAwait(false);
            stopwatch.Stop();
            return new ConnectionTestResult(
                true,
                $"Connected to OpenCode Go. {usage.Describe()} ({models.Count} models listed.)",
                200,
                stopwatch.Elapsed,
                models);
        }
        catch (EnhancementException ex) when (ex.HttpStatusCode == 403)
        {
            stopwatch.Stop();
            Logger.Warn("OpenCode Go usage check was refused with 403.");
            return new ConnectionTestResult(
                false,
                ex.Message +
                " The key is valid, but its workspace has no active Go plan. Create a personal API key in the OpenCode Console workspace that shows the Go subscription.",
                ex.HttpStatusCode,
                stopwatch.Elapsed);
        }
        catch (EnhancementException ex)
        {
            return FailedConnectionTest(stopwatch, ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stopwatch.Stop();
            Logger.Warn("OpenCode Go connection test failed.", ex);
            return new ConnectionTestResult(false, "The OpenCode Go connection test failed.", null, stopwatch.Elapsed);
        }
    }

    public async Task<OpenCodeUsage> GetUsageAsync(CancellationToken cancellationToken)
    {
        using var document = await GetAsync(_baseUrl + "/v1/usage", ApplyHeaders, cancellationToken).ConfigureAwait(false);
        var meters = new Dictionary<string, OpenCodeUsageMeter>(StringComparer.OrdinalIgnoreCase);

        if (!document.RootElement.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return new OpenCodeUsage(meters);
        }

        foreach (var meter in usage.EnumerateObject())
        {
            var status = "unknown";
            int? percent = null;
            DateTimeOffset? resetsAt = null;

            if (meter.Value.ValueKind == JsonValueKind.Object)
            {
                if (meter.Value.TryGetProperty("status", out var statusElement) && statusElement.ValueKind == JsonValueKind.String)
                {
                    status = statusElement.GetString() ?? status;
                }

                if (meter.Value.TryGetProperty("percent", out var percentElement)
                    && percentElement.ValueKind == JsonValueKind.Number
                    && percentElement.TryGetInt32(out var percentValue))
                {
                    percent = percentValue;
                }

                if (meter.Value.TryGetProperty("resetsAt", out var resetsElement)
                    && resetsElement.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(resetsElement.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed))
                {
                    resetsAt = parsed.ToUniversalTime();
                }
            }

            meters[meter.Name] = new OpenCodeUsageMeter(status, percent, resetsAt);
        }

        return new OpenCodeUsage(meters);
    }

    public override async Task<IReadOnlyList<ProviderModel>> GetAvailableModelsAsync(CancellationToken cancellationToken)
    {
        // The Go model list is public; a key is still sent when available so entitlements can apply.
        using var document = await GetAsync(_baseUrl + "/v1/models", message =>
        {
            message.Headers.UserAgent.ParseAdd(UserAgent);
            if (!string.IsNullOrWhiteSpace(_apiKey))
            {
                message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            }
        }, cancellationToken).ConfigureAwait(false);

        if (!document.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            throw new EnhancementException(
                EnhancementErrorCode.InvalidResponse,
                "OpenCode Go returned an unexpected model list.",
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

            models.Add(new ProviderModel(id, name));
        }

        return models;
    }

    private void ApplyHeaders(HttpRequestMessage message)
    {
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        message.Headers.UserAgent.ParseAdd(UserAgent);
        message.Headers.TryAddWithoutValidation("x-opencode-session", _sessionId);
    }

    private static string? ExtractContent(JsonElement root)
    {
        if (!root.TryGetProperty("choices", out var choices)
            || choices.ValueKind != JsonValueKind.Array
            || choices.GetArrayLength() == 0
            || !choices[0].TryGetProperty("message", out var message))
        {
            return null;
        }

        if (message.TryGetProperty("content", out var content)
            && content.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(content.GetString()))
        {
            return content.GetString();
        }

        // Some reasoning models leave "content" null even when reasoning is allowed. Fall back to
        // reasoning_content so the correction is not silently dropped.
        if (message.TryGetProperty("reasoning_content", out var reasoning)
            && reasoning.ValueKind == JsonValueKind.String)
        {
            return reasoning.GetString();
        }

        return null;
    }

    private static bool IsReasoningRejection(string? message) =>
        !string.IsNullOrWhiteSpace(message)
        && (message.Contains("reasoning_effort", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Thinking cannot be disabled", StringComparison.OrdinalIgnoreCase)
            || message.Contains("thinking", StringComparison.OrdinalIgnoreCase));
}

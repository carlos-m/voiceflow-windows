using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;

namespace VoiceFlow.AI.Http;

/// <summary>
/// Shared HTTP plumbing for provider adapters: cancellation, timeouts, status code mapping and
/// response parsing. Adapters only describe their own request/response format.
/// </summary>
public abstract class HttpTextEnhancerBase : ITextEnhancer
{
    protected HttpTextEnhancerBase(
        string providerId,
        string displayName,
        HttpClient http,
        IAppLogger? logger = null,
        string? secret = null)
    {
        ProviderId = providerId;
        DisplayName = displayName;
        Http = http ?? throw new ArgumentNullException(nameof(http));
        Logger = logger ?? NullAppLogger.Instance;
        Secret = secret;
    }

    public string ProviderId { get; }

    public string DisplayName { get; }

    public abstract ProviderCapabilities Capabilities { get; }

    protected HttpClient Http { get; }

    protected IAppLogger Logger { get; }

    /// <summary>The active API key, used only to scrub provider error text before it reaches logs or the UI.</summary>
    protected string? Secret { get; }

    public abstract Task<EnhancementResult> EnhanceAsync(EnhancementRequest request, CancellationToken cancellationToken);

    public abstract Task<ConnectionTestResult> ValidateConnectionAsync(CancellationToken cancellationToken);

    public virtual Task<IReadOnlyList<ProviderModel>> GetAvailableModelsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderModel>>(Array.Empty<ProviderModel>());

    protected async Task<JsonDocument> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        string body;

        try
        {
            response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EnhancementException(
                EnhancementErrorCode.Timeout,
                $"{DisplayName} did not respond before the request timeout.",
                ProviderId,
                innerException: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new EnhancementException(
                EnhancementErrorCode.Network,
                $"VoiceFlow could not reach {DisplayName}.",
                ProviderId,
                innerException: ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var code = ProviderErrors.Map(response.StatusCode);
                throw new EnhancementException(
                    code,
                    ProviderErrors.Describe(response.StatusCode, body, DisplayName, Secret),
                    ProviderId,
                    (int)response.StatusCode);
            }

            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException ex)
            {
                throw new EnhancementException(
                    EnhancementErrorCode.InvalidResponse,
                    $"{DisplayName} returned a response that was not valid JSON.",
                    ProviderId,
                    (int)response.StatusCode,
                    ex);
            }
        }
    }

    protected async Task<JsonDocument> GetAsync(
        string url,
        Action<HttpRequestMessage>? configure,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        configure?.Invoke(request);
        return await SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    protected async Task<JsonDocument> PostJsonAsync(
        string url,
        object payload,
        Action<HttpRequestMessage>? configure,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(payload),
        };
        configure?.Invoke(request);
        return await SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    protected ConnectionTestResult FailedConnectionTest(Stopwatch stopwatch, EnhancementException exception)
    {
        stopwatch.Stop();
        Logger.Warn($"{DisplayName} connection test failed: {exception.Code} {exception.Message}");
        return new ConnectionTestResult(false, exception.Message, exception.HttpStatusCode, stopwatch.Elapsed);
    }
}

internal static class ProviderErrors
{
    public static EnhancementErrorCode Map(HttpStatusCode status) => (int)status switch
    {
        401 or 403 => EnhancementErrorCode.NotAuthorized,
        408 => EnhancementErrorCode.Timeout,
        429 => EnhancementErrorCode.RateLimited,
        >= 500 => EnhancementErrorCode.ProviderUnavailable,
        _ => EnhancementErrorCode.Unknown,
    };

    public static string Describe(HttpStatusCode status, string? body, string displayName, string? secret = null)
    {
        var code = (int)status;
        var summary = code switch
        {
            401 => "the API key was rejected",
            403 => "this account is not allowed to use the model",
            404 => "the endpoint or model was not found",
            408 => "the provider timed out",
            429 => "the provider rate limit was reached",
            >= 500 => "the provider is temporarily unavailable",
            _ => "the request was rejected",
        };

        var detail = Scrub(ExtractDetail(body), secret);
        return $"{displayName} returned HTTP {code} ({summary})" +
               (detail is null ? "." : $": {detail}");
    }

    private static string? Scrub(string? detail, string? secret)
    {
        if (string.IsNullOrEmpty(detail))
        {
            return detail;
        }

        if (!string.IsNullOrWhiteSpace(secret) && secret.Length >= 6)
        {
            detail = detail.Replace(secret, "***", StringComparison.Ordinal);
        }

        return LogRedaction.Sanitize(detail);
    }

    private static string? ExtractDetail(string? body)
    {
        if (string.IsNullOrWhiteSpace(body) || body.Length > 200_000)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.Object
                    && error.TryGetProperty("message", out var message)
                    && message.ValueKind == JsonValueKind.String)
                {
                    return Trim(message.GetString());
                }

                if (error.ValueKind == JsonValueKind.String)
                {
                    return Trim(error.GetString());
                }
            }

            if (root.TryGetProperty("message", out var rootMessage) && rootMessage.ValueKind == JsonValueKind.String)
            {
                return Trim(rootMessage.GetString());
            }
        }
        catch (JsonException)
        {
            return null;
        }

        return null;
    }

    private static string? Trim(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var singleLine = value.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return singleLine.Length <= 240 ? singleLine : singleLine[..240] + "...";
    }
}

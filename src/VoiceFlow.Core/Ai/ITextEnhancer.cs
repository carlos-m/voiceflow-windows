namespace VoiceFlow.Core.Ai;

/// <summary>Provider-neutral description of what an adapter can do.</summary>
public sealed record ProviderCapabilities(
    bool SupportsModelListing = false,
    bool SupportsSystemPrompt = true,
    bool SupportsTemperature = true,
    bool SupportsCustomBaseUrl = true,
    int MaxInputCharacters = 8000,
    int MaxOutputTokens = 2048,
    bool SupportsStreaming = false,
    bool RequiresApiKey = true,
    string? Notes = null);

public sealed record ProviderModel(
    string Id,
    string? DisplayName = null,
    int? ContextLength = null,
    string? Description = null);

/// <summary>
/// A provider-neutral request. Text is the exact user message sent to the model; Transcript keeps the
/// raw text so long dictations can be chunked without cutting the instructions, and LanguageHint
/// carries the locale guidance into every chunk.
/// </summary>
public sealed record EnhancementRequest(
    string Text,
    string SystemPrompt,
    int MaxOutputTokens = 1024,
    double Temperature = 0.0,
    string? Transcript = null,
    string? LanguageHint = null);

public sealed record EnhancementResult(
    string Text,
    string ProviderId,
    string ModelId,
    TimeSpan Elapsed,
    int InputCharacters,
    int OutputCharacters);

public sealed record ConnectionTestResult(
    bool Success,
    string Message,
    int? HttpStatusCode = null,
    TimeSpan Elapsed = default,
    IReadOnlyList<ProviderModel>? Models = null);

public enum EnhancementErrorCode
{
    None = 0,
    NotConfigured,
    NotAuthorized,
    RateLimited,
    Timeout,
    Network,
    ProviderUnavailable,
    InvalidResponse,
    EmptyInput,
    InputTooLong,
    Cancelled,
    UnsupportedProvider,
    UsageNotPermitted,
    Unknown,
}

/// <summary>A sanitized enhancement failure. Messages never contain credentials or transcripts.</summary>
public sealed class EnhancementException : Exception
{
    public EnhancementException(
        EnhancementErrorCode code,
        string message,
        string providerId,
        int? httpStatusCode = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        ProviderId = providerId;
        HttpStatusCode = httpStatusCode;
    }

    public EnhancementErrorCode Code { get; }

    public string ProviderId { get; }

    public int? HttpStatusCode { get; }
}

/// <summary>
/// Stage 2 of VoiceFlow: corrects raw transcription text. Implementations are provider adapters;
/// they receive text only, never audio, and never see speech or insertion implementation details.
/// </summary>
public interface ITextEnhancer
{
    string ProviderId { get; }

    string DisplayName { get; }

    ProviderCapabilities Capabilities { get; }

    Task<EnhancementResult> EnhanceAsync(EnhancementRequest request, CancellationToken cancellationToken);

    Task<ConnectionTestResult> ValidateConnectionAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<ProviderModel>> GetAvailableModelsAsync(CancellationToken cancellationToken);
}

public interface ITextEnhancerFactory
{
    /// <summary>Returns the configured enhancer, or null when AI enhancement is disabled/unconfigured.</summary>
    Task<ITextEnhancer?> CreateAsync(AiSettings settings, CancellationToken cancellationToken);
}

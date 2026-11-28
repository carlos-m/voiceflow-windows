using VoiceFlow.AI.Adapters;
using VoiceFlow.Core.Abstractions;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;

namespace VoiceFlow.AI;

/// <summary>
/// Builds the configured provider adapter. Core only sees ITextEnhancer; everything OpenAI-,
/// Anthropic-, Gemini- or OpenCode-specific stays inside this project.
/// </summary>
public sealed class TextEnhancerFactory : ITextEnhancerFactory, IDisposable
{
    private readonly Func<string, string?> _credentialResolver;
    private readonly IProviderCatalog _catalog;
    private readonly IAppLogger _logger;
    private readonly Func<HttpMessageHandler>? _handlerFactory;
    private readonly string _sessionId;
    private readonly Dictionary<int, HttpClient> _clients = new();

    public TextEnhancerFactory(
        Func<string, string?> credentialResolver,
        IProviderCatalog? catalog = null,
        Func<HttpMessageHandler>? handlerFactory = null,
        IAppLogger? logger = null,
        string? sessionId = null)
    {
        _credentialResolver = credentialResolver ?? throw new ArgumentNullException(nameof(credentialResolver));
        _catalog = catalog ?? ProviderCatalog.Default;
        _logger = logger ?? NullAppLogger.Instance;
        _handlerFactory = handlerFactory;
        _sessionId = string.IsNullOrWhiteSpace(sessionId) ? "ses_" + Guid.NewGuid().ToString("N") : sessionId;
    }

    public IProviderCatalog Catalog => _catalog;

    public Task<ITextEnhancer?> CreateAsync(AiSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!settings.Enabled)
        {
            return Task.FromResult<ITextEnhancer?>(null);
        }

        var provider = settings.Provider ?? new ProviderConfig();
        var descriptor = _catalog.Get(provider.ProviderId);

        if (string.Equals(provider.ProviderId, ProviderIds.Mock, StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<ITextEnhancer?>(new MockTextEnhancer());
        }

        var apiKey = descriptor.RequiresApiKey ? _credentialResolver(provider.ResolveCredentialReference()) : null;
        if (descriptor.RequiresApiKey && string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.Info($"No API key stored for {provider.ProviderId}; AI correction will be skipped.");
            return Task.FromResult<ITextEnhancer?>(null);
        }

        if (string.IsNullOrWhiteSpace(provider.ModelId) && !string.Equals(provider.ProviderId, ProviderIds.Mock, StringComparison.OrdinalIgnoreCase))
        {
            _logger.Debug("No model selected yet; the adapter will report this when a request is made.");
        }

        var http = CreateClient(provider.RequestTimeoutSeconds);
        var baseUrl = string.IsNullOrWhiteSpace(provider.ApiBaseUrl) ? descriptor.DefaultBaseUrl : provider.ApiBaseUrl;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            throw new EnhancementException(
                EnhancementErrorCode.NotConfigured,
                $"The provider '{descriptor.DisplayName}' needs an API base URL, for example https://api.openai.com/v1.",
                provider.ProviderId);
        }

        ITextEnhancer adapter = provider.ProviderId.ToLowerInvariant() switch
        {
            ProviderIds.Anthropic => new AnthropicTextEnhancer(http, baseUrl, provider.ModelId, apiKey!, _logger),
            ProviderIds.Gemini => new GeminiTextEnhancer(http, baseUrl, provider.ModelId, apiKey!, _logger),
            ProviderIds.OpenCodeGo => new OpenCodeGoTextEnhancer(
                http,
                string.IsNullOrWhiteSpace(provider.ApiBaseUrl) ? OpenCodeGoTextEnhancer.DefaultBaseUrl : provider.ApiBaseUrl,
                provider.ModelId,
                apiKey ?? string.Empty,
                _sessionId,
                provider.HasConfirmedUsageTerms,
                _logger),
            ProviderIds.OpenCodeConsole => new OpenAiCompatibleTextEnhancer(
                provider.ProviderId,
                descriptor.DisplayName,
                http,
                baseUrl,
                provider.ModelId,
                apiKey,
                modelsUrl: "https://opencode.ai/inference/v1/models",
                extraHeaders: message =>
                {
                    message.Headers.TryAddWithoutValidation("x-opencode-session", _sessionId);
                },
                logger: _logger),
            ProviderIds.Ollama or ProviderIds.LmStudio => new OpenAiCompatibleTextEnhancer(
                provider.ProviderId,
                descriptor.DisplayName,
                http,
                baseUrl,
                provider.ModelId,
                apiKey,
                capabilities: new ProviderCapabilities(
                    SupportsModelListing: true,
                    MaxInputCharacters: 12_000,
                    MaxOutputTokens: 2048,
                    RequiresApiKey: false),
                logger: _logger),
            _ => new OpenAiCompatibleTextEnhancer(
                provider.ProviderId,
                descriptor.DisplayName,
                http,
                baseUrl,
                provider.ModelId,
                apiKey,
                logger: _logger),
        };

        if (string.Equals(provider.ProviderId, ProviderIds.OpenCodeGo, StringComparison.OrdinalIgnoreCase))
        {
            _logger.Info(
                "OpenCode Go adapter created. " +
                (provider.HasConfirmedUsageTerms
                    ? "The user acknowledged the usage notice; dictation requests are enabled and identify as voiceflow/0.1."
                    : "The usage notice has not been acknowledged; usage and models are available but dictation requests will be refused."));
        }

        ITextEnhancer enhancer = new ChunkingTextEnhancer(adapter, Math.Max(settings.MaxInputCharacters, TextChunker.MinimumChunkSize));
        return Task.FromResult<ITextEnhancer?>(enhancer);
    }

    public void Dispose()
    {
        foreach (var client in _clients.Values)
        {
            client.Dispose();
        }

        _clients.Clear();
    }

    private HttpClient CreateClient(int timeoutSeconds)
    {
        var seconds = Math.Clamp(timeoutSeconds, 5, 120);
        if (_clients.TryGetValue(seconds, out var existing))
        {
            return existing;
        }

        var client = _handlerFactory is null
            ? new HttpClient()
            : new HttpClient(_handlerFactory(), disposeHandler: true);

        client.Timeout = TimeSpan.FromSeconds(seconds);
        client.DefaultRequestHeaders.UserAgent.ParseAdd("voiceflow/0.1");
        _clients[seconds] = client;
        return client;
    }
}

using System.Text;
using VoiceFlow.Core.Ai;

namespace VoiceFlow.AI.Adapters;

public sealed record MockEnhancerOptions
{
    /// <summary>Artificial latency, useful for exercising the Processing state.</summary>
    public TimeSpan Delay { get; init; } = TimeSpan.Zero;

    /// <summary>When set, every enhancement throws this instead of returning text.</summary>
    public EnhancementErrorCode? FailWith { get; init; }

    public string? ReturnText { get; init; }

    public string? ReturnModel { get; init; }
}

/// <summary>
/// Fully offline normalizer used for the default workflow and integration tests. It never touches
/// the network, so no dictation text leaves the machine.
/// </summary>
public sealed class MockTextEnhancer(MockEnhancerOptions? options = null) : ITextEnhancer
{
    private readonly MockEnhancerOptions _options = options ?? new MockEnhancerOptions();

    public string ProviderId => Core.Ai.ProviderIds.Mock;

    public string DisplayName => "Offline normalizer";

    public ProviderCapabilities Capabilities { get; } = new(
        SupportsModelListing: false,
        SupportsSystemPrompt: false,
        SupportsTemperature: false,
        SupportsCustomBaseUrl: false,
        MaxInputCharacters: 200_000,
        MaxOutputTokens: 8192,
        RequiresApiKey: false,
        Notes: "Local only. Demonstrates the workflow without sending text anywhere.");

    public async Task<EnhancementResult> EnhanceAsync(EnhancementRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            throw new EnhancementException(EnhancementErrorCode.EmptyInput, "There is no text to correct.", ProviderId);
        }

        if (_options.Delay > TimeSpan.Zero)
        {
            await Task.Delay(_options.Delay, cancellationToken).ConfigureAwait(false);
        }

        if (_options.FailWith is { } failure)
        {
            throw new EnhancementException(failure, "The mock provider was configured to fail.", ProviderId);
        }

        var transcript = ExtractTranscript(request.Text);
        var text = _options.ReturnText ?? Normalize(transcript);
        return new EnhancementResult(
            text,
            ProviderId,
            _options.ReturnModel ?? "offline-normalizer",
            TimeSpan.Zero,
            request.Text.Length,
            text.Length);
    }

    public Task<ConnectionTestResult> ValidateConnectionAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new ConnectionTestResult(
            true,
            "Offline normalizer is always available. No data leaves this machine.",
            200,
            TimeSpan.Zero));

    public Task<IReadOnlyList<ProviderModel>> GetAvailableModelsAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ProviderModel>>(new[] { new ProviderModel("offline-normalizer", "Offline normalizer") });

    internal static string ExtractTranscript(string prompt)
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
        return end < 0 ? prompt[start..] : prompt[start..end];
    }

    internal static string Normalize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var builder = new List<string>(words.Length);
        foreach (var word in words)
        {
            if (builder.Count > 0 && string.Equals(builder[^1], word, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            builder.Add(word);
        }

        var result = string.Join(' ', builder);
        if (result.Length == 0)
        {
            return string.Empty;
        }

        var characters = new StringBuilder(result);
        characters[0] = char.ToUpperInvariant(characters[0]);
        return characters.ToString();
    }
}

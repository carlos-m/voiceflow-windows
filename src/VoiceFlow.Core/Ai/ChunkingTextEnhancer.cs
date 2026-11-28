using System.Diagnostics;
using System.Text;

namespace VoiceFlow.Core.Ai;

/// <summary>
/// Decorator that enforces VoiceFlow's configured maximum input length for any provider adapter.
/// Chunks are enhanced sequentially and joined with the original line structure preserved.
/// </summary>
public sealed class ChunkingTextEnhancer(
    ITextEnhancer inner,
    int maxInputCharacters) : ITextEnhancer
{
    private readonly ITextEnhancer _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public string ProviderId => _inner.ProviderId;

    public string DisplayName => _inner.DisplayName;

    public ProviderCapabilities Capabilities => _inner.Capabilities;

    public async Task<EnhancementResult> EnhanceAsync(EnhancementRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var providerLimit = _inner.Capabilities.MaxInputCharacters <= 0
            ? int.MaxValue
            : _inner.Capabilities.MaxInputCharacters;
        var effectiveLimit = Math.Max(TextChunker.MinimumChunkSize, Math.Min(maxInputCharacters, providerLimit));

        // Leave room for the instructions and the locale hint the adapter sends around the transcript.
        var transcriptLimit = Math.Max(TextChunker.MinimumChunkSize, effectiveLimit - 600);
        var hasTranscript = !string.IsNullOrWhiteSpace(request.Transcript);
        var source = hasTranscript ? request.Transcript! : request.Text;
        var chunks = TextChunker.Split(source, transcriptLimit);
        if (chunks.Count <= 1)
        {
            return await _inner.EnhanceAsync(request, cancellationToken).ConfigureAwait(false);
        }

        var stopwatch = Stopwatch.StartNew();
        var output = new StringBuilder();
        var modelId = string.Empty;
        var totalInput = 0;

        foreach (var chunk in chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunkRequest = hasTranscript
                ? request with
                {
                    Text = PromptComposer.BuildUserMessage(chunk, request.LanguageHint),
                    Transcript = chunk,
                }
                : request with { Text = chunk };
            var result = await _inner.EnhanceAsync(chunkRequest, cancellationToken).ConfigureAwait(false);
            totalInput += chunk.Length;
            modelId = result.ModelId;

            var piece = result.Text.Trim();
            if (piece.Length == 0)
            {
                continue;
            }

            if (output.Length > 0)
            {
                output.Append(piece.Contains('\n') || chunk.Contains('\n') ? "\n" : " ");
            }

            output.Append(piece);
        }

        stopwatch.Stop();
        return new EnhancementResult(
            output.ToString(),
            _inner.ProviderId,
            modelId,
            stopwatch.Elapsed,
            totalInput,
            output.Length);
    }

    public Task<ConnectionTestResult> ValidateConnectionAsync(CancellationToken cancellationToken) =>
        _inner.ValidateConnectionAsync(cancellationToken);

    public Task<IReadOnlyList<ProviderModel>> GetAvailableModelsAsync(CancellationToken cancellationToken) =>
        _inner.GetAvailableModelsAsync(cancellationToken);
}

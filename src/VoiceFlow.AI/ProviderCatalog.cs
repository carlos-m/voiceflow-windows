using VoiceFlow.Core.Abstractions;
using VoiceFlow.Core.Ai;

namespace VoiceFlow.AI;

/// <summary>Built-in provider knowledge. No network access and no model identifiers are guessed.</summary>
public sealed class ProviderCatalog : IProviderCatalog
{
    public static ProviderCatalog Default { get; } = new();

    private static readonly ProviderDescriptor[] BuiltIn =
    [
        new(
            ProviderIds.Mock,
            "Offline normalizer (no network)",
            "Local cleanup only. Use it to test the full workflow without any API key or data transmission.",
            string.Empty,
            SupportsModelListing: false,
            SupportsCustomBaseUrl: false,
            RequiresApiKey: false,
            PermittedForVoiceFlow: true,
            "Default. No text leaves this machine."),
        new(
            ProviderIds.OpenAi,
            "OpenAI",
            "OpenAI Chat Completions API.",
            "https://api.openai.com/v1",
            SupportsModelListing: true,
            SupportsCustomBaseUrl: true,
            RequiresApiKey: true,
            PermittedForVoiceFlow: true,
            "Billed by OpenAI to your account. Model availability and data terms are set by OpenAI."),
        new(
            ProviderIds.Anthropic,
            "Anthropic Claude",
            "Anthropic Messages API.",
            "https://api.anthropic.com/v1",
            SupportsModelListing: true,
            SupportsCustomBaseUrl: true,
            RequiresApiKey: true,
            PermittedForVoiceFlow: true,
            "Billed by Anthropic to your account."),
        new(
            ProviderIds.Gemini,
            "Google Gemini",
            "Google Gemini generateContent API.",
            "https://generativelanguage.googleapis.com/v1beta",
            SupportsModelListing: true,
            SupportsCustomBaseUrl: true,
            RequiresApiKey: true,
            PermittedForVoiceFlow: true,
            "Billed by Google to your account."),
        new(
            ProviderIds.OpenAiCompatible,
            "Custom OpenAI-compatible endpoint",
            "Any endpoint that implements OpenAI Chat Completions, such as vLLM, OpenRouter or a company gateway.",
            string.Empty,
            SupportsModelListing: true,
            SupportsCustomBaseUrl: true,
            RequiresApiKey: true,
            PermittedForVoiceFlow: true,
            "Configure the base URL, model and key yourself."),
        new(
            ProviderIds.Ollama,
            "Ollama (local)",
            "Local Ollama server using its OpenAI-compatible API.",
            "http://localhost:11434/v1",
            SupportsModelListing: true,
            SupportsCustomBaseUrl: true,
            RequiresApiKey: false,
            PermittedForVoiceFlow: true,
            "Runs on this machine. No cloud data transmission."),
        new(
            ProviderIds.LmStudio,
            "LM Studio (local)",
            "Local LM Studio server using its OpenAI-compatible API.",
            "http://localhost:1234/v1",
            SupportsModelListing: true,
            SupportsCustomBaseUrl: true,
            RequiresApiKey: false,
            PermittedForVoiceFlow: true,
            "Runs on this machine. No cloud data transmission."),
        new(
            ProviderIds.OpenCodeConsole,
            "OpenCode Console (pay-as-you-go)",
            "OpenCode's OpenAI-compatible gateway billed to your Console workspace.",
            "https://opencode.ai/inference/openai/v1",
            SupportsModelListing: true,
            SupportsCustomBaseUrl: true,
            RequiresApiKey: true,
            PermittedForVoiceFlow: true,
            "Paid usage: requests are billed to your OpenCode Console workspace. VoiceFlow sends a request only when you dictate with AI enabled or press Test connection."),
        new(
            ProviderIds.OpenCodeGo,
            "OpenCode Go (subscription)",
            "OpenCode Go subscription gateway. Documented for coding agents; dictation is an opt-in grey area. Read the notice before enabling dictation.",            "https://opencode.ai/inference/go",
            SupportsModelListing: true,
            SupportsCustomBaseUrl: true,
            RequiresApiKey: true,
            PermittedForVoiceFlow: false,
            Adapters.UsageNoticeText.Value),
    ];

    public IReadOnlyList<ProviderDescriptor> Providers => BuiltIn;

    public ProviderDescriptor Get(string providerId)
    {
        foreach (var descriptor in BuiltIn)
        {
            if (string.Equals(descriptor.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
            {
                return descriptor;
            }
        }

        return new ProviderDescriptor(
            providerId,
            providerId,
            "Custom provider.",
            string.Empty,
            SupportsModelListing: true,
            SupportsCustomBaseUrl: true,
            RequiresApiKey: true,
            PermittedForVoiceFlow: true,
            "Configure the base URL and model.");
    }

    public ProviderConfig CreateDefaultConfig(string providerId)
    {
        var descriptor = Get(providerId);
        return new ProviderConfig
        {
            ProviderId = descriptor.ProviderId,
            DisplayName = descriptor.DisplayName,
            ApiBaseUrl = descriptor.DefaultBaseUrl,
            ModelId = descriptor.ProviderId == ProviderIds.Mock ? "offline-normalizer" : string.Empty,
            CredentialReference = ProviderIds.CredentialTarget(descriptor.ProviderId),
            Enabled = true,
            RequestTimeoutSeconds = 20,
            HasConfirmedUsageTerms = false,
        };
    }
}

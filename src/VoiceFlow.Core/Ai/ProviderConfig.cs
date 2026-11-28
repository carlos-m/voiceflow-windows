namespace VoiceFlow.Core.Ai;

/// <summary>
/// Provider-neutral provider configuration. Secrets are never stored here; only a credential
/// reference (Windows Credential Manager target name) is persisted.
/// </summary>
public sealed class ProviderConfig
{
    public string ProviderId { get; set; } = ProviderIds.Mock;

    public string DisplayName { get; set; } = "Offline normalizer";

    public string ApiBaseUrl { get; set; } = string.Empty;

    public string ModelId { get; set; } = string.Empty;

    public string CredentialReference { get; set; } = string.Empty;

    public bool Enabled { get; set; } = true;

    public int RequestTimeoutSeconds { get; set; } = 20;

    /// <summary>
    /// Only set to true after the user has written confirmation from the provider that this
    /// dictation use case is permitted (required for OpenCode Go).
    /// </summary>
    public bool HasConfirmedUsageTerms { get; set; }

    public Dictionary<string, string>? CustomParameters { get; set; }

    public ProviderConfig Clone() => new()
    {
        ProviderId = ProviderId,
        DisplayName = DisplayName,
        ApiBaseUrl = ApiBaseUrl,
        ModelId = ModelId,
        CredentialReference = CredentialReference,
        Enabled = Enabled,
        RequestTimeoutSeconds = RequestTimeoutSeconds,
        HasConfirmedUsageTerms = HasConfirmedUsageTerms,
        CustomParameters = CustomParameters is null ? null : new Dictionary<string, string>(CustomParameters, StringComparer.OrdinalIgnoreCase),
    };

    public string ResolveCredentialReference() =>
        string.IsNullOrWhiteSpace(CredentialReference) ? ProviderIds.CredentialTarget(ProviderId) : CredentialReference;
}

public sealed class AiSettings
{
    public bool Enabled { get; set; } = true;

    public string ProfileId { get; set; } = TextEnhancementProfiles.FaithfulId;

    public ProviderConfig Provider { get; set; } = new();

    /// <summary>Maximum characters sent in a single provider request; longer text is split at sentence boundaries.</summary>
    public int MaxInputCharacters { get; set; } = 4000;

    public int MaxOutputTokens { get; set; } = 1024;

    public double Temperature { get; set; } = 0.0;

    /// <summary>
    /// Names, brands, products and technical terms the corrector should write exactly when a
    /// similar-sounding word appears. This is how a user teaches VoiceFlow names like "Contoso".
    /// </summary>
    public List<string> Vocabulary { get; set; } = [];

    /// <summary>
    /// Per-application overrides for dictation. The global <see cref="ProfileId"/> applies when no
    /// rule matches. Selection editing never uses these rules.
    /// </summary>
    public List<AppProfileRule> AppProfiles { get; set; } = [];

    public AiSettings Clone() => new()
    {
        Enabled = Enabled,
        ProfileId = ProfileId,
        Provider = Provider.Clone(),
        MaxInputCharacters = MaxInputCharacters,
        MaxOutputTokens = MaxOutputTokens,
        Temperature = Temperature,
        Vocabulary = Vocabulary is null ? [] : new List<string>(Vocabulary),
        AppProfiles = AppProfiles is null
            ? []
            : AppProfiles.Where(rule => rule is not null).Select(rule => rule.Clone()).ToList(),
    };
}

/// <summary>Well-known, provider-neutral identifiers. Base URLs live in the AI adapters.</summary>
public static class ProviderIds
{
    public const string Mock = "mock";
    public const string OpenAi = "openai";
    public const string Anthropic = "anthropic";
    public const string Gemini = "gemini";
    public const string OpenAiCompatible = "openai-compatible";
    public const string Ollama = "ollama";
    public const string LmStudio = "lmstudio";
    public const string OpenCodeConsole = "opencode-console";
    public const string OpenCodeGo = "opencode-go";

    public static string CredentialTarget(string providerId) => "VoiceFlow/" + providerId;
}

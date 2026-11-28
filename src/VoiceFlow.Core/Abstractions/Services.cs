using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Settings;

namespace VoiceFlow.Core.Abstractions;

public interface ISettingsService
{
    AppSettings Current { get; }

    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);

    event EventHandler<AppSettings>? Changed;
}

/// <summary>Secure per-provider credential storage (Windows Credential Manager in the app).</summary>
public interface ICredentialStore
{
    Task<string?> GetAsync(string target, CancellationToken cancellationToken = default);

    Task SetAsync(string target, string secret, string accountName, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(string target, CancellationToken cancellationToken = default);

    bool Exists(string target);
}

/// <summary>Metadata that is safe to show in diagnostics and support reports.</summary>
public sealed record ProviderDescriptor(
    string ProviderId,
    string DisplayName,
    string Description,
    string DefaultBaseUrl,
    bool SupportsModelListing,
    bool SupportsCustomBaseUrl,
    bool RequiresApiKey,
    bool PermittedForVoiceFlow,
    string? UsageNote = null);

/// <summary>Static knowledge about built-in providers. No network access.</summary>
public interface IProviderCatalog
{
    IReadOnlyList<ProviderDescriptor> Providers { get; }

    ProviderDescriptor Get(string providerId);

    ProviderConfig CreateDefaultConfig(string providerId);
}

namespace VoiceFlow.Core.Ai;

/// <summary>
/// One per-application correction profile: when the foreground process matches <see cref="Process"/>,
/// dictation uses <see cref="ProfileId"/> instead of the global profile. Matching ignores case and a
/// trailing <c>.exe</c>; it applies to dictation only, never to selection edits.
/// </summary>
public sealed class AppProfileRule
{
    public AppProfileRule()
    {
    }

    public AppProfileRule(string process, string profileId)
    {
        Process = process;
        ProfileId = profileId;
    }

    /// <summary>Process name as reported by Windows, with or without <c>.exe</c>.</summary>
    public string Process { get; set; } = string.Empty;

    /// <summary>Id of a user-selectable profile in <see cref="TextEnhancementProfiles.All"/>.</summary>
    public string ProfileId { get; set; } = TextEnhancementProfiles.FaithfulId;

    public AppProfileRule Clone() => new(Process, ProfileId);
}

/// <summary>
/// Pure, allocation-light profile selection for the dictation pipeline. It deliberately knows nothing
/// about settings storage or Win32 so it can be tested in isolation.
/// </summary>
public static class AppProfileResolver
{
    /// <summary>
    /// Returns the profile for <paramref name="processName"/>, or <paramref name="defaultProfileId"/>
    /// when the process is unknown, empty or the rule list is empty. Profile ids are always
    /// canonicalized through <see cref="TextEnhancementProfiles.Get"/>, so an invalid default falls
    /// back to the first profile instead of breaking dictation.
    /// </summary>
    public static string Resolve(
        string? processName,
        string defaultProfileId,
        IEnumerable<AppProfileRule>? appProfiles = null)
    {
        var fallback = TextEnhancementProfiles.Get(defaultProfileId).Id;
        var process = NormalizeProcess(processName);
        if (process.Length == 0 || appProfiles is null)
        {
            return fallback;
        }

        foreach (var rule in appProfiles)
        {
            if (rule is null)
            {
                continue;
            }

            if (string.Equals(NormalizeProcess(rule.Process), process, StringComparison.Ordinal))
            {
                return TextEnhancementProfiles.Get(rule.ProfileId).Id;
            }
        }

        return fallback;
    }

    /// <summary>Trims, lowercases and removes a single trailing <c>.exe</c>.</summary>
    public static string NormalizeProcess(string? processName)
    {
        var value = (processName ?? string.Empty).Trim();
        if (value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^4].TrimEnd();
        }

        return value.ToLowerInvariant();
    }
}

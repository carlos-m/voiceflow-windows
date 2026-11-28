using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Input;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Core.Speech;

namespace VoiceFlow.Core.Settings;

public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    public GeneralSettings General { get; set; } = new();

    public SpeechSettings Speech { get; set; } = new();

    public AiSettings Ai { get; set; } = new();

    public AppSettings Clone() => new()
    {
        SchemaVersion = SchemaVersion,
        General = General.Clone(),
        Speech = Speech.Clone(),
        Ai = Ai.Clone(),
    };
}

public sealed class GeneralSettings
{
    /// <summary>
    /// The single global shortcut. With text selected it edits the selection by voice; with no
    /// selection it dictates.
    /// </summary>
    public string Hotkey { get; set; } = "Ctrl+Alt+Space";

    /// <summary>
    /// How the global shortcut starts and stops dictation. Toggle is the old behaviour; Hold is
    /// push-to-talk; HoldOrDoubleTap adds a hands-free session after two quick presses.
    /// </summary>
    public HotkeyMode HotkeyMode { get; set; } = HotkeyMode.Toggle;

    /// <summary>
    /// Maximum time between the release of a quick press and a second press for it to count as a
    /// double tap. Normalized to 200–600 ms.
    /// </summary>
    public int DoubleTapWindowMs { get; set; } = 400;

    /// <summary>
    /// A press shorter than this is a tap (candidate for a double tap), not a hold. Normalized to
    /// 100–400 ms.
    /// </summary>
    public int MinimumHoldMs { get; set; } = 150;

    /// <summary>
    /// Set after the first selection edit so the notice explaining that only the selected text is
    /// sent to the configured provider is shown exactly once.
    /// </summary>
    public bool SelectionEditNoticeShown { get; set; }

    /// <summary>
    /// Opt-in: interpret spoken formatting commands while dictating ("punto y aparte", "nueva
    /// línea", "todo en mayúsculas"…). List commands need AI correction; the switch only enables
    /// the deterministic punctuation and capitalization commands. Off by default.
    /// </summary>
    public bool VoiceCommandsEnabled { get; set; }

    public bool StartMinimized { get; set; } = true;

    public bool AutoInsert { get; set; } = true;

    public bool ShowFloatingIndicator { get; set; } = true;

    public bool RestoreClipboard { get; set; } = true;

    public bool CopyOnFailure { get; set; } = true;

    public bool EnableDiagnosticLogging { get; set; } = true;

    /// <summary>
    /// Opt-in: write the raw and corrected transcript to transcripts.log for review. Off by default
    /// because dictation content is private.
    /// </summary>
    public bool SaveTranscripts { get; set; }

    /// <summary>
    /// Keep the most recent dictation as a local WAV (last-dictation.wav), overwritten on every new
    /// recording, so recognition can be compared afterwards without storing a history. Audio is
    /// sensitive, so this is the only recording that survives the session and it can be turned off.
    /// </summary>
    public bool SaveLastAudio { get; set; } = true;

    public InsertionMode InsertionMode { get; set; } = InsertionMode.Paste;

    public GeneralSettings Clone() => (GeneralSettings)MemberwiseClone();
}

public sealed class SpeechSettings
{
    /// <summary>Legacy field kept for settings compatibility. VoiceFlow now always uses local Whisper.</summary>
    public SpeechEngineKind Engine { get; set; } = SpeechEngineKind.WhisperLocal;

    public string Language { get; set; } = "en-US";

    /// <summary>
    /// Fixed keeps today's behaviour; Mixed forces the configured language and adds English technical
    /// terms to the decoder prompt; Auto lets Whisper detect the language per recording.
    /// </summary>
    public SpeechLanguageMode LanguageMode { get; set; } = SpeechLanguageMode.Fixed;

    /// <summary>
    /// Optional confidence floor for engines that report confidence (SAPI). 0 accepts everything,
    /// which is the right default because discarding dictation is worse than correcting it.
    /// </summary>
    public double MinimumConfidence { get; set; } = 0.0;

    public SpeechSettings Clone() => (SpeechSettings)MemberwiseClone();
}

public static class SettingsDefaults
{
    /// <summary>Upper bound for per-application rules; it keeps settings and the UI manageable.</summary>
    public const int MaxAppProfileRules = 50;

    public static AppSettings Create() => new();

    /// <summary>Repairs values loaded from disk or edited by hand. Never throws.</summary>
    public static void Normalize(AppSettings? settings)
    {
        if (settings is null)
        {
            return;
        }

        settings.SchemaVersion = Math.Max(1, settings.SchemaVersion);
        settings.General ??= new GeneralSettings();
        settings.Speech ??= new SpeechSettings();
        settings.Ai ??= new AiSettings();
        settings.Ai.Provider ??= new ProviderConfig();

        var general = settings.General;
        if (!HotkeyFormat.TryParse(general.Hotkey, out var gesture))
        {
            general.Hotkey = HotkeyFormat.Format(HotkeyFormat.Default);
        }
        else
        {
            general.Hotkey = HotkeyFormat.Format(gesture);
        }

        if (!Enum.IsDefined(general.HotkeyMode))
        {
            general.HotkeyMode = HotkeyMode.Toggle;
        }

        general.DoubleTapWindowMs = Math.Clamp(
            general.DoubleTapWindowMs,
            HotkeyGestureStateMachine.MinDoubleTapWindowMs,
            HotkeyGestureStateMachine.MaxDoubleTapWindowMs);
        general.MinimumHoldMs = Math.Clamp(
            general.MinimumHoldMs,
            HotkeyGestureStateMachine.MinHoldMs,
            HotkeyGestureStateMachine.MaxHoldMs);

        if (!Enum.IsDefined(general.InsertionMode))
        {
            general.InsertionMode = InsertionMode.Paste;
        }

        var speech = settings.Speech;
        // Only local Whisper is supported now; legacy engine values are mapped to it.
        speech.Engine = SpeechEngineKind.WhisperLocal;

        speech.Language = SpeechLanguage.FromTag(speech.Language).Tag;
        if (!Enum.IsDefined(speech.LanguageMode))
        {
            speech.LanguageMode = SpeechLanguageMode.Fixed;
        }

        speech.MinimumConfidence = Math.Clamp(speech.MinimumConfidence, 0.0, 0.95);

        var ai = settings.Ai;
        ai.ProfileId = TextEnhancementProfiles.Get(ai.ProfileId).Id;
        ai.MaxInputCharacters = Math.Clamp(ai.MaxInputCharacters, 200, 100_000);
        ai.MaxOutputTokens = Math.Clamp(ai.MaxOutputTokens, 64, 8192);
        ai.Temperature = Math.Clamp(ai.Temperature, 0.0, 1.0);
        ai.Vocabulary = (ai.Vocabulary ?? [])
            .Select(term => (term ?? string.Empty).Trim())
            .Where(term => term.Length > 0)
            .Select(term => term.Length > 64 ? term[..64] : term)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(200)
            .ToList();

        ai.AppProfiles = NormalizeAppProfiles(ai.AppProfiles);

        var provider = ai.Provider;
        if (string.IsNullOrWhiteSpace(provider.ProviderId))
        {
            provider.ProviderId = ProviderIds.Mock;
        }

        provider.ProviderId = provider.ProviderId.Trim().ToLowerInvariant();
        provider.RequestTimeoutSeconds = Math.Clamp(provider.RequestTimeoutSeconds, 5, 120);
        provider.DisplayName = string.IsNullOrWhiteSpace(provider.DisplayName) ? provider.ProviderId : provider.DisplayName.Trim();
        provider.ApiBaseUrl = (provider.ApiBaseUrl ?? string.Empty).Trim();
        provider.ModelId = (provider.ModelId ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(provider.ModelId) && string.Equals(provider.ProviderId, Ai.ProviderIds.Mock, StringComparison.OrdinalIgnoreCase))
        {
            provider.ModelId = "offline-normalizer";
        }
        if (string.IsNullOrWhiteSpace(provider.CredentialReference))
        {
            provider.CredentialReference = ProviderIds.CredentialTarget(provider.ProviderId);
        }
    }

    /// <summary>
    /// Repairs per-application rules: valid profile only, normalized process, first rule wins for a
    /// duplicated process, at most <see cref="MaxAppProfileRules"/> entries.
    /// </summary>
    private static List<AppProfileRule> NormalizeAppProfiles(IEnumerable<AppProfileRule>? rules)
    {
        var normalized = new List<AppProfileRule>();
        if (rules is null)
        {
            return normalized;
        }

        var seenProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in rules)
        {
            if (rule is null)
            {
                continue;
            }

            var process = AppProfileResolver.NormalizeProcess(rule.Process);
            if (process.Length == 0)
            {
                continue;
            }

            var requestedProfile = (rule.ProfileId ?? string.Empty).Trim();
            if (requestedProfile.Length == 0)
            {
                continue;
            }

            var profile = TextEnhancementProfiles.Get(requestedProfile);
            if (!string.Equals(profile.Id, requestedProfile, StringComparison.OrdinalIgnoreCase))
            {
                // Get falls back to Standard for unknown ids; only explicit, valid ids are kept.
                continue;
            }

            if (!seenProcesses.Add(process))
            {
                continue;
            }

            normalized.Add(new AppProfileRule(process, profile.Id));
            if (normalized.Count >= MaxAppProfileRules)
            {
                break;
            }
        }

        return normalized;
    }
}

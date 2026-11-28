using VoiceFlow.Core.Ai;

namespace VoiceFlow.AI.Adapters;

/// <summary>Single place for the OpenCode Go usage notice so the UI and docs cannot drift.</summary>
public static class UsageNoticeText
{
    public const string Value = OpenCodeGoTextEnhancer.UsageNotice;

    public static string Short =>
        "OpenCode Go is for coding agents. Dictation correction is not an approved use, so this provider stays disabled.";
}

using VoiceFlow.Core.Selection;

namespace VoiceFlow.Core.Pipeline;

public enum VoiceCommandMode
{
    /// <summary>No selection: the recognized speech is dictated text.</summary>
    Dictation = 0,

    /// <summary>Selected text: the recognized speech is an instruction to edit it.</summary>
    SelectionEdit = 1,

    /// <summary>The mode cannot be chosen safely; nothing should be recorded.</summary>
    Unavailable = 2,
}

public sealed record VoiceCommandDecision(VoiceCommandMode Mode, string? Message = null)
{
    public static VoiceCommandDecision Dictation() => new(VoiceCommandMode.Dictation);

    public static VoiceCommandDecision SelectionEdit() => new(VoiceCommandMode.SelectionEdit);

    public static VoiceCommandDecision Unavailable(string message) =>
        new(VoiceCommandMode.Unavailable, message);
}

/// <summary>
/// Chooses what one smart shortcut should do. A selection means the user wants an operation on it;
/// no selection means dictation. If the selection probe failed, recording is refused rather than
/// guessing and inserting a spoken instruction as text.
/// </summary>
public static class VoiceCommandRouter
{
    public static VoiceCommandDecision Decide(SelectionCaptureResult selection, bool aiEnabled)
    {
        if (selection.IsFailure)
        {
            // The selection could not be checked (usually another app is holding the clipboard).
            // Dictation must keep working: treat it as no selection. If the user really had text
            // selected, the speech replaces it as normal dictation and can be undone in the app.
            return VoiceCommandDecision.Dictation();
        }

        if (!selection.HasSelection)
        {
            return VoiceCommandDecision.Dictation();
        }

        if (!aiEnabled)
        {
            return VoiceCommandDecision.Unavailable(
                "Text is selected, but voice editing needs AI correction. Turn it on in Settings > AI correction. The selection was not changed.");
        }

        return VoiceCommandDecision.SelectionEdit();
    }
}

namespace VoiceFlow.Speech;

/// <summary>
/// Finds the local Whisper model. Models are data, not shipped in git: download one with
/// build/Get-WhisperModels.ps1. No network access happens at runtime.
/// </summary>
public static class WhisperModelLocator
{
    private static readonly string[] PreferredModels =
    [
        // Medium first: with real dictation it fixed recognitions that small got wrong at the start of
        // a sentence ("No, está bien así" vs "No está bien así"). Small stays as the fallback for
        // installations that only downloaded the smaller model.
        "ggml-medium-q5_0.bin",
        "ggml-small-q5_1.bin",
        "ggml-small.bin",
        "ggml-base-q5_1.bin",
        "ggml-base.bin",
    ];

    public static string? FindModel()
    {
        var overridePath = Environment.GetEnvironmentVariable("VOICEFLOW_WHISPER_MODEL");
        if (!string.IsNullOrWhiteSpace(overridePath) && IsUsable(overridePath))
        {
            return overridePath;
        }

        foreach (var directory in SearchDirectories())
        {
            foreach (var model in PreferredModels)
            {
                var candidate = Path.Combine(directory, model);
                if (IsUsable(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    public static IEnumerable<string> SearchDirectories()
    {
        yield return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VoiceFlow",
            "models");

        yield return Path.Combine(AppContext.BaseDirectory, "models");
        yield return Path.Combine(AppContext.BaseDirectory, "whisper", "models");
    }

    public static string Describe(string modelPath) =>
        $"{Path.GetFileName(modelPath)} ({new FileInfo(modelPath).Length / (1024 * 1024)} MB)";

    private static bool IsUsable(string path)
    {
        try
        {
            // A truncated or placeholder file must not be treated as a model.
            return File.Exists(path) && new FileInfo(path).Length > 10 * 1024 * 1024;
        }
        catch
        {
            return false;
        }
    }
}

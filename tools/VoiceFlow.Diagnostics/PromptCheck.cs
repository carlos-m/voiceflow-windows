using System.Diagnostics;
using System.Text;
using VoiceFlow.AI.Adapters;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Speech;
using VoiceFlow.Windows;

namespace VoiceFlow.Diagnostics;

/// <summary>
/// Sends one transcript through the configured OpenCode Go provider to compare correction prompts.
/// The transcript is read from a file supplied by the caller and the result is written next to it;
/// this tool never stores transcripts anywhere else. Intended for prompt development.
/// </summary>
internal static class PromptCheck
{
    public const string CredentialTarget = "VoiceFlow/opencode-go";

    public static async Task<int> RunAsync(string path, string? model)
    {
        var outputPath = path + ".out.txt";
        if (!File.Exists(path))
        {
            File.WriteAllText(outputPath, $"File not found: {path}");
            return 2;
        }

        var raw = File.ReadAllText(path).Trim();
        var store = new WindowsCredentialStore();
        var key = await store.GetAsync(CredentialTarget).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key))
        {
            File.WriteAllText(outputPath, $"No credential stored under {CredentialTarget}.");
            return 2;
        }

        var selectedModel = string.IsNullOrWhiteSpace(model) ? "glm-5.3-flash" : model;
        var profile = TextEnhancementProfiles.Get(
            Environment.GetEnvironmentVariable("VF_PROFILE") ?? TextEnhancementProfiles.FaithfulId);

        // Raw request so the response shape can be inspected when an adapter reports an empty
        // correction. This is a diagnostic path; the corrected text still goes through the adapter.
        var userMessage = PromptComposer.BuildUserMessage(
            raw,
            PromptComposer.BuildLanguageHint(SpeechLanguage.SpanishSpain),
            vocabulary: ParseVocabulary(Environment.GetEnvironmentVariable("VF_VOCAB")));

        var payload = new Dictionary<string, object?>
        {
            ["model"] = selectedModel,
            ["messages"] = new object[]
            {
                new Dictionary<string, string> { ["role"] = "system", ["content"] = profile.SystemPrompt },
                new Dictionary<string, string> { ["role"] = "user", ["content"] = userMessage },
            },
            ["max_tokens"] = 1024,
            ["stream"] = false,
            ["reasoning_effort"] = "none",
        };

        var reasoningMode = Environment.GetEnvironmentVariable("VF_REASONING");
        var maxTokens = 1024;
        if (reasoningMode is "effort")
        {
            payload["reasoning_effort"] = "none";
        }
        else if (reasoningMode is "thinking")
        {
            payload["thinking"] = new Dictionary<string, string> { ["type"] = "disabled" };
        }
        else if (reasoningMode is "low")
        {
            payload["reasoning_effort"] = "low";
            maxTokens = 2048;
            payload["max_tokens"] = maxTokens;
        }
        else if (reasoningMode is "low4k")
        {
            payload["reasoning_effort"] = "low";
            maxTokens = 4096;
            payload["max_tokens"] = maxTokens;
        }
        else if (reasoningMode is "full4k")
        {
            maxTokens = 4096;
            payload["max_tokens"] = maxTokens;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            OpenCodeGoTextEnhancer.DefaultBaseUrl.TrimEnd('/') + "/openai/v1/chat/completions");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        message.Headers.UserAgent.ParseAdd("voiceflow/0.1");
        message.Headers.TryAddWithoutValidation("x-opencode-session", "ses_voiceflow_prompt_check");
        message.Content = new StringContent(
            System.Text.Json.JsonSerializer.Serialize(payload),
            Encoding.UTF8,
            "application/json");

        var watch = Stopwatch.StartNew();
        using var response = await http.SendAsync(message, CancellationToken.None).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(CancellationToken.None).ConfigureAwait(false);
        watch.Stop();

        var builder = new StringBuilder();
        builder.AppendLine($"# Prompt check ({selectedModel}, {watch.ElapsedMilliseconds} ms, HTTP {(int)response.StatusCode})");
        builder.AppendLine();
        builder.AppendLine("## Input");
        builder.AppendLine(raw);
        builder.AppendLine();
        builder.AppendLine("## Raw response");
        builder.AppendLine(body);
        File.WriteAllText(outputPath, builder.ToString());
        return response.IsSuccessStatusCode ? 0 : 1;
    }

    public static async Task<int> ListModelsAsync(string outputPath)
    {
        var store = new WindowsCredentialStore();
        var key = await store.GetAsync(CredentialTarget).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key))
        {
            File.WriteAllText(outputPath, $"No credential stored under {CredentialTarget}.");
            return 2;
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var message = new HttpRequestMessage(
            HttpMethod.Get,
            OpenCodeGoTextEnhancer.DefaultBaseUrl.TrimEnd('/') + "/v1/models");
        message.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        message.Headers.UserAgent.ParseAdd("voiceflow/0.1");
        using var response = await http.SendAsync(message, CancellationToken.None).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(CancellationToken.None).ConfigureAwait(false);
        File.WriteAllText(outputPath, body);
        return response.IsSuccessStatusCode ? 0 : 1;
    }

    private static IReadOnlyList<string> ParseVocabulary(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Array.Empty<string>();
        }

        return value.Split(
            ',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

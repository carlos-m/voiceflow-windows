using VoiceFlow.AI.Adapters;
using VoiceFlow.Core.Ai;
using VoiceFlow.Windows;

namespace VoiceFlow.Diagnostics;

/// <summary>
/// Read-only verification of the OpenCode Go account using the credential VoiceFlow already stores.
/// It never prints the key and never sends an inference request, so it consumes no allowance.
/// </summary>
internal static class OpenCodeGoCheck
{
    public const string CredentialTarget = "VoiceFlow/opencode-go";

    public static async Task<int> RunAsync()
    {
        using var report = new ReportWriter("opencode-go-check");
        report.AttachConsole();
        report.Line("# OpenCode Go account check");
        report.Line();
        report.Line("Read-only: `/v1/models` and `/v1/usage` only. **No inference request is sent and no allowance is consumed.**");
        report.Line();

        var store = new WindowsCredentialStore();
        string? key;
        try
        {
            key = await store.GetAsync(CredentialTarget).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            report.Item("FAIL", "credential read", ex.GetType().Name + ": " + ex.Message);
            return 2;
        }

        if (string.IsNullOrWhiteSpace(key))
        {
            report.Item("FAIL", "credential", $"No credential is stored under {CredentialTarget}.");
            return 2;
        }

        report.Item("PASS", "credential", "A Go API key is stored in Windows Credential Manager (value not printed).");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        var enhancer = new OpenCodeGoTextEnhancer(
            http,
            OpenCodeGoTextEnhancer.DefaultBaseUrl,
            "glm-5.3-flash",
            key,
            "ses_voiceflow_account_check");

        var failures = 0;
        try
        {
            var usage = await enhancer.GetUsageAsync(CancellationToken.None).ConfigureAwait(false);
            report.Item("PASS", "GET /v1/usage", usage.Describe());
        }
        catch (EnhancementException ex)
        {
            failures++;
            report.Item("FAIL", "GET /v1/usage", $"{ex.Code}: {ex.Message}" + (ex.HttpStatusCode is null ? string.Empty : $" (HTTP {ex.HttpStatusCode})"));
            if (ex.HttpStatusCode == 403)
            {
                report.Item(
                    "INFO",
                    "guidance",
                    "The key authenticates but its workspace has no active Go plan. Open https://opencode.ai/console, select the workspace with Go, then Account > Personal API keys > Add API key and store that key in VoiceFlow.");
            }
        }
        catch (Exception ex)
        {
            failures++;
            report.Item("FAIL", "GET /v1/usage", ex.GetType().Name + ": " + ex.Message);
        }

        try
        {
            var models = await enhancer.GetAvailableModelsAsync(CancellationToken.None).ConfigureAwait(false);
            var ids = models.Select(model => model.Id).Where(id => !string.IsNullOrWhiteSpace(id)).ToArray();
            report.Item("PASS", "GET /v1/models", $"{ids.Length} models listed");
            foreach (var wanted in new[] { "glm-5.3-flash", "deepseek-v4.1-flash", "mimo-v2.6-flash" })
            {
                report.Item(
                    ids.Contains(wanted, StringComparer.OrdinalIgnoreCase) ? "PASS" : "INFO",
                    $"model {wanted}",
                    ids.Contains(wanted, StringComparer.OrdinalIgnoreCase) ? "available" : "not listed for this account");
            }
        }
        catch (EnhancementException ex)
        {
            failures++;
            report.Item("FAIL", "GET /v1/models", $"{ex.Code}: {ex.Message}");
        }
        catch (Exception ex)
        {
            failures++;
            report.Item("FAIL", "GET /v1/models", ex.GetType().Name + ": " + ex.Message);
        }

        report.Line();
        report.Line(failures == 0
            ? "Account access works. Inference was not tested; use Settings → AI → **Send test correction** to make one explicit request."
            : $"{failures} read-only check(s) failed.");
        report.Line();
        report.Line($"Report: `{report.ReportPath}`");
        return failures == 0 ? 0 : 1;
    }
}

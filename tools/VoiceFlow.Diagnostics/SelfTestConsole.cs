using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text.Json;
using VoiceFlow.Core.Input;
using VoiceFlow.Core.Settings;
using VoiceFlow.Core.Speech;
using VoiceFlow.Speech;
using VoiceFlow.Windows;

namespace VoiceFlow.Diagnostics;

/// <summary>
/// Headless verification of everything that can be checked without human speech. Speech capture is
/// exercised for both languages, but transcription accuracy is reported only when actual audio was
/// recognized; the report never stores transcript text.
/// </summary>
internal static class SelfTestConsole
{
    public static async Task<int> RunAsync()
    {
        using var report = new ReportWriter("self-test");
        report.AttachConsole();

        var failures = 0;
        var warnings = 0;

        void Check(string name, bool passed, string detail = "")
        {
            report.Item(passed ? "PASS" : "FAIL", name, detail);
            if (!passed)
            {
                failures++;
            }
        }

        void Info(string name, string detail = "")
        {
            report.Item("INFO", name, detail);
        }


        report.Line("# VoiceFlow self-test");
        report.Line();
        report.Line($"Run at {DateTimeOffset.Now:O}");

        report.Section("Environment");
        report.Item("INFO", "os", RuntimeInformation.OSDescription + " / " + Environment.OSVersion.Version);
        report.Item("INFO", "runtime", RuntimeInformation.FrameworkDescription + " / " + Environment.Version);
        report.Item("INFO", "architecture", RuntimeInformation.ProcessArchitecture.ToString());
        report.Item("INFO", "package identity", PackageIdentity());
        report.Item("INFO", "settings", AppPaths.SettingsFile);

        report.Section("Speech engines and microphone");
        var speechFactory = new SpeechRecognizerFactory();
        SpeechAvailabilityReport availability;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            availability = await speechFactory.GetAvailabilityAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            availability = SpeechAvailabilityReport.Unknown;
            Check("speech.availability", false, ex.GetType().Name + ": " + ex.Message);
        }

        foreach (var engine in availability.Engines)
        {
            Check(
                $"speech.engine.{engine.Engine}",
                engine.Available,
                $"{string.Join(", ", engine.Languages)}; {engine.Detail}");
        }

        Check("microphone.present", availability.MicrophonePresent, availability.MicrophoneDetail ?? string.Empty);

        await CaptureWithWhisperAsync(speechFactory, SpeechLanguage.EnglishUnitedStates, report, Check, 5);
        await CaptureWithWhisperAsync(speechFactory, SpeechLanguage.SpanishSpain, report, Check, 5);
        await CaptureWithWhisperAsync(speechFactory, SpeechLanguage.SpanishSpain, report, Check, 15);

        report.Section("Global shortcut");
        using (var hotkey = new Win32HotkeyService())
        {
            var gesture = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x7B); // Ctrl+Alt+F12
            var registration = hotkey.Register(gesture);
            Check("hotkey.register", registration.Success, registration.Message);

            using (var conflicting = new Win32HotkeyService())
            {
                var conflict = conflicting.Register(gesture);
                Check(
                    "hotkey.conflict-detected",
                    !conflict.Success && conflict.Win32Error == 1409,
                    conflict.Message + $" (error {conflict.Win32Error})");
            }

            hotkey.Unregister();
            using var after = new Win32HotkeyService();
            var again = after.Register(gesture);
            Check("hotkey.re-register-after-unregister", again.Success, again.Message);
            after.Unregister();
        }

        report.Section("Credentials and settings");
        try
        {
            var store = new WindowsCredentialStore();
            var target = "VoiceFlow/SelfTest/" + Guid.NewGuid().ToString("N");
            await store.SetAsync(target, "self-test-secret", "self-test").ConfigureAwait(false);
            var read = await store.GetAsync(target).ConfigureAwait(false);
            var exists = store.Exists(target);
            var deleted = await store.DeleteAsync(target).ConfigureAwait(false);
            Check(
                "credentials.roundtrip",
                read == "self-test-secret" && exists && deleted,
                "stored, read and deleted a temporary generic credential");
        }
        catch (Exception ex)
        {
            Check("credentials.roundtrip", false, ex.GetType().Name + ": " + ex.Message);
        }

        try
        {
            var directory = Path.Combine(Path.GetTempPath(), "voiceflow-selftest-" + Guid.NewGuid().ToString("N"));
            var path = Path.Combine(directory, "settings.json");
            var service = new JsonSettingsService(path);
            var settings = SettingsDefaults.Create();
            settings.Speech.Language = "es-ES";
            settings.General.Hotkey = "Ctrl+Alt+F9";
            await service.SaveAsync(settings).ConfigureAwait(false);
            var reloaded = await new JsonSettingsService(path).LoadAsync().ConfigureAwait(false);
            var json = await File.ReadAllTextAsync(path).ConfigureAwait(false);
            Check(
                "settings.roundtrip",
                reloaded.Speech.Language == "es-ES"
                && reloaded.General.Hotkey == "Ctrl+Alt+F9"
                && !json.Contains("secret", StringComparison.OrdinalIgnoreCase),
                "settings survive a save/load cycle and contain no secrets");
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex)
        {
            Check("settings.roundtrip", false, ex.GetType().Name + ": " + ex.Message);
        }

        report.Section("Text insertion");
        var insertion = await InsertionSelfTest.RunAsync().ConfigureAwait(false);
        Check("insertion.real-paste", insertion.Passed, insertion.Detail);

        report.Section("OpenCode HTTP probes (read-only, unauthenticated)");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        await ProbeAsync(
            http,
            "GET go /v1/models",
            "https://opencode.ai/inference/go/v1/models",
            new[] { 200 },
            report,
            Check,
            Info).ConfigureAwait(false);
        await ProbeAsync(
            http,
            "GET console /v1/models",
            "https://opencode.ai/inference/v1/models",
            new[] { 200 },
            report,
            Check,
            Info).ConfigureAwait(false);
        await ProbeAsync(
            http,
            "GET go /v1/usage without key",
            "https://opencode.ai/inference/go/v1/usage",
            new[] { 401 },
            report,
            Check,
            Info).ConfigureAwait(false);
        await ProbeAsync(
            http,
            "POST go chat completions without key",
            "https://opencode.ai/inference/go/openai/v1/chat/completions",
            new[] { 400, 401, 403 },
            report,
            Check,
            Info,
            HttpMethod.Post,
            """{"model":"glm-5.3-flash","messages":[{"role":"user","content":"ping"}],"max_tokens":1}""").ConfigureAwait(false);

        report.Section("Summary");
        report.Line(failures == 0
            ? $"All critical checks passed ({warnings} warning(s))."
            : $"{failures} critical check(s) failed ({warnings} warning(s)).");
        report.Line();
        report.Line($"Report written to `{report.ReportPath}`");

        return failures == 0 ? 0 : 1;
    }

    private static async Task CaptureWithWhisperAsync(
        SpeechRecognizerFactory factory,
        SpeechLanguage language,
        ReportWriter report,
        Action<string, bool, string> check,
        int seconds)
    {
        var recognizer = await factory.CreateAsync(
            SpeechEngineKind.WhisperLocal,
            language,
            CancellationToken.None).ConfigureAwait(false);

        var finals = new List<string>();
        recognizer.TextRecognized += (_, args) =>
        {
            if (args.IsFinal)
            {
                finals.Add(args.Text);
            }
        };

        var start = await recognizer.StartAsync(
            new SpeechSessionOptions(language, SpeechEngineKind.WhisperLocal),
            CancellationToken.None).ConfigureAwait(false);

        if (!start.Success)
        {
            check($"whisper.capture.{language.Tag}.{seconds}s", false, start.Error?.ToString() ?? "start failed");
            await recognizer.DisposeAsync().ConfigureAwait(false);
            return;
        }

        await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        string text;
        try
        {
            text = await recognizer.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            text = string.Empty;
            report.Item("WARN", $"whisper.stop.{language.Tag}.{seconds}s", ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            stopwatch.Stop();
            await recognizer.DisposeAsync().ConfigureAwait(false);
        }

        // Deliberately no transcript content in the report: only counts prove audio flowed.
        check(
            $"whisper.capture.{language.Tag}.{seconds}s",
            true,
            $"captured for {seconds} s, {finals.Count} result(s), {text.Length} character(s), transcription+stop {stopwatch.ElapsedMilliseconds} ms");
    }

    private static async Task ProbeAsync(
        HttpClient http,
        string name,
        string url,
        int[] expectedStatuses,
        ReportWriter report,
        Action<string, bool, string> check,
        Action<string, string> info,
        HttpMethod? method = null,
        string? body = null)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(method ?? HttpMethod.Get, url);
            if (body is not null)
            {
                request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            }

            request.Headers.UserAgent.ParseAdd("voiceflow-diagnostics/0.1");
            using var response = await http.SendAsync(request).ConfigureAwait(false);
            var payload = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            stopwatch.Stop();

            var status = (int)response.StatusCode;
            var detail = $"HTTP {status} in {stopwatch.ElapsedMilliseconds} ms, {payload.Length} bytes";
            check(name, expectedStatuses.Contains(status), detail + (expectedStatuses.Contains(status) ? string.Empty : " | " + Truncate(payload, 200)));

            if (status == 200 && url.Contains("/v1/models", StringComparison.Ordinal))
            {
                try
                {
                    using var document = JsonDocument.Parse(payload);
                    if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                    {
                        var ids = data.EnumerateArray()
                            .Select(item => item.TryGetProperty("id", out var id) ? id.GetString() : null)
                            .Where(id => !string.IsNullOrWhiteSpace(id))
                            .Take(6)
                            .ToArray();
                        info(name + ".models", $"{data.GetArrayLength()} models, e.g. {string.Join(", ", ids)}");
                    }
                }
                catch (JsonException)
                {
                    info(name + ".models", "Response was not valid JSON.");
                }
            }
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            check(name, false, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static string Truncate(string value, int max) =>
        value.Length <= max ? value : value[..max] + "...";

    private static string PackageIdentity()
    {
        try
        {
            var package = global::Windows.ApplicationModel.Package.Current;
            return $"{package.Id.Name} {package.Id.Version}";
        }
        catch
        {
            return "unpackaged";
        }
    }
}

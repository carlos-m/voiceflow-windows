using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using VoiceFlow.AI.Adapters;
using VoiceFlow.Core.Input;
using VoiceFlow.Core.Speech;
using VoiceFlow.Speech;
using VoiceFlow.Windows;

namespace VoiceFlow.Diagnostics;

/// <summary>
/// The Phase 1/2 diagnostic window: speech engine validation for Spanish and English, read-only
/// OpenCode endpoint probing, a real insertion self-test and an environment report.
/// </summary>
internal sealed class DiagnosticsForm : Form
{
    private readonly SpeechRecognizerFactory _speechFactory = new();

    private readonly ComboBox _language = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260 };
    private readonly Button _start = new() { Text = "Start", Width = 100, Height = 30 };
    private readonly Button _stop = new() { Text = "Stop", Width = 100, Height = 30, Enabled = false };
    private readonly Button _clear = new() { Text = "Clear", Width = 100, Height = 30 };
    private readonly Label _microphone = new() { AutoSize = false, Width = 700, Height = 40 };
    private readonly Label _speechStatus = new() { AutoSize = false, Width = 700, Height = 48 };
    private readonly TextBox _transcription = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 760, Height = 190, Font = new Font("Consolas", 10f) };
    private readonly TextBox _errors = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Width = 760, Height = 90, ForeColor = Color.DarkRed };

    private readonly TextBox _apiKey = new() { Width = 420, UseSystemPasswordChar = true, PlaceholderText = "Paste a key (kept in memory only, never saved)" };
    private readonly TextBox _apiOutput = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Width = 780, Height = 380, Font = new Font("Consolas", 9f) };

    private readonly TextBox _insertionTarget = new() { Multiline = true, Width = 620, Height = 60 };
    private readonly Label _insertionResult = new() { AutoSize = false, Width = 720, Height = 70 };
    private readonly TextBox _insertionLog = new() { Multiline = true, ReadOnly = true, Width = 780, Height = 220, Font = new Font("Consolas", 9f) };

    private readonly TextBox _environment = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Width = 780, Height = 430, Font = new Font("Consolas", 9f), BackColor = Color.FromArgb(248, 249, 252) };

    private ISpeechRecognizer? _recognizer;
    private StringBuilder _finalText = new();
    private readonly List<string> _errorLines = new();

    public DiagnosticsForm()
    {
        Text = "VoiceFlow Diagnostics";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(840, 720);
        MinimumSize = new Size(860, 740);
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.White;

        var tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
        tabs.TabPages.Add(BuildSpeechTab());
        tabs.TabPages.Add(BuildApiTab());
        tabs.TabPages.Add(BuildInsertionTab());
        tabs.TabPages.Add(BuildEnvironmentTab());

        Controls.Add(tabs);

        var note = new Label
        {
            Dock = DockStyle.Bottom,
            Height = 32,
            Text = "  Diagnostics are local. Only read-only provider probes are sent; dictated text is never included.",
            ForeColor = Color.FromArgb(100, 108, 124),
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Color.FromArgb(248, 249, 252),
        };
        Controls.Add(note);

        Shown += async (_, _) =>
        {
            await RefreshAvailabilityAsync().ConfigureAwait(true);
            RefreshEnvironment();
        };
        FormClosing += async (_, _) => await StopRecognizerAsync().ConfigureAwait(true);
    }

    private TabPage BuildSpeechTab()
    {
        var page = new TabPage("Speech recognition") { BackColor = Color.White, Padding = new Padding(16, 14, 16, 14), AutoScroll = true };

        var languageLabel = new Label { Text = "Language", Location = new Point(0, 6), AutoSize = true };
        _language.Location = new Point(0, 28);
        foreach (var language in SpeechLanguage.All)
        {
            _language.Items.Add(new LanguageItem(language));
        }

        _language.SelectedIndex = 0;

        var engineLabel = new Label
        {
            Text = "Engine: Whisper local (whisper.cpp) — fully on-device",
            Location = new Point(300, 30),
            AutoSize = true,
            ForeColor = Color.FromArgb(70, 80, 96),
        };

        _start.Location = new Point(0, 70);
        _stop.Location = new Point(110, 70);
        _clear.Location = new Point(220, 70);
        _start.Click += async (_, _) => await StartRecognizerAsync().ConfigureAwait(true);
        _stop.Click += async (_, _) => await StopRecognizerAsync().ConfigureAwait(true);
        _clear.Click += (_, _) =>
        {
            _finalText = new StringBuilder();
            _transcription.Clear();
            _errors.Clear();
            _errorLines.Clear();
        };

        _microphone.Location = new Point(0, 112);
        _microphone.ForeColor = Color.FromArgb(70, 80, 96);
        _speechStatus.Location = new Point(0, 156);
        _speechStatus.ForeColor = Color.FromArgb(70, 80, 96);

        var transcriptLabel = new Label { Text = "Live transcription", Location = new Point(0, 214), AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
        _transcription.Location = new Point(0, 238);

        var errorLabel = new Label { Text = "Errors and engine notes", Location = new Point(0, 440), AutoSize = true, Font = new Font("Segoe UI", 9.5f, FontStyle.Bold) };
        _errors.Location = new Point(0, 464);

        page.Controls.AddRange([
            languageLabel, _language, engineLabel,
            _start, _stop, _clear, _microphone, _speechStatus,
            transcriptLabel, _transcription, errorLabel, _errors,
        ]);
        return page;
    }

    private TabPage BuildApiTab()
    {
        var page = new TabPage("OpenCode API") { BackColor = Color.White, Padding = new Padding(16, 14, 16, 14), AutoScroll = true };

        var help = new Label
        {
            Text = "Read-only probes against the documented OpenCode endpoints. A key is optional for the models list and required for usage. " +
                   "It stays in memory for this window and is never written to disk or logs. Inference is intentionally not offered here: OpenCode Go is " +
                   "documented for coding agents, so dictation requests are not approved.",
            Location = new Point(0, 0),
            Size = new Size(780, 54),
            ForeColor = Color.FromArgb(80, 88, 104),
        };

        var keyLabel = new Label { Text = "API key (optional, memory only)", Location = new Point(0, 62), AutoSize = true };
        _apiKey.Location = new Point(0, 84);

        var probeGo = new Button { Text = "Probe Go endpoints", Location = new Point(0, 122), Width = 160, Height = 30 };
        probeGo.Click += async (_, _) => await ProbeGoAsync().ConfigureAwait(true);

        var probeConsole = new Button { Text = "Probe Console models", Location = new Point(170, 122), Width = 170, Height = 30 };
        probeConsole.Click += async (_, _) => await ProbeConsoleAsync().ConfigureAwait(true);

        var clear = new Button { Text = "Clear", Location = new Point(350, 122), Width = 90, Height = 30 };
        clear.Click += (_, _) => _apiOutput.Clear();

        var inference = new Button
        {
            Text = "Send inference (disabled)",
            Location = new Point(450, 122),
            Width = 190,
            Height = 30,
            Enabled = false,
        };

        _apiOutput.Location = new Point(0, 164);

        page.Controls.AddRange([help, keyLabel, _apiKey, probeGo, probeConsole, clear, inference, _apiOutput]);
        return page;
    }

    private TabPage BuildInsertionTab()
    {
        var page = new TabPage("Text insertion") { BackColor = Color.White, Padding = new Padding(16, 14, 16, 14), AutoScroll = true };

        var help = new Label
        {
            Text = "This opens a real window, focuses its text box, pastes through the production insertion path and verifies that the text arrived " +
                   "and that your previous clipboard was restored. The window appears for a few seconds.",
            Location = new Point(0, 0),
            Size = new Size(780, 44),
            ForeColor = Color.FromArgb(80, 88, 104),
        };

        var targetLabel = new Label { Text = "Expected text sent to the injector", Location = new Point(0, 52), AutoSize = true };
        _insertionTarget.Text = "Prueba de inserción: ñandú, ¡hola! 123 — done.";
        _insertionTarget.Location = new Point(0, 74);

        var run = new Button { Text = "Run insertion self-test", Location = new Point(0, 144), Width = 200, Height = 32 };
        run.Click += async (_, _) =>
        {
            run.Enabled = false;
            _insertionResult.Text = "Running…";
            try
            {
                var result = await InsertionSelfTest.RunAsync().ConfigureAwait(true);
                _insertionResult.Text = (result.Passed ? "PASS — " : "FAIL — ") + result.Detail;
                _insertionResult.ForeColor = result.Passed ? Color.FromArgb(30, 130, 80) : Color.DarkRed;
                _insertionLog.AppendText($"[{DateTime.Now:HH:mm:ss}] {(result.Passed ? "PASS" : "FAIL")} {result.Detail}{Environment.NewLine}");
            }
            finally
            {
                run.Enabled = true;
            }
        };

        _insertionResult.Location = new Point(0, 186);
        _insertionLog.Location = new Point(0, 264);

        page.Controls.AddRange([help, targetLabel, _insertionTarget, run, _insertionResult, _insertionLog]);
        return page;
    }

    private TabPage BuildEnvironmentTab()
    {
        var page = new TabPage("Environment") { BackColor = Color.White, Padding = new Padding(16, 14, 16, 14), AutoScroll = true };

        var refresh = new Button { Text = "Refresh", Location = new Point(0, 0), Width = 110, Height = 30 };
        refresh.Click += async (_, _) =>
        {
            await RefreshAvailabilityAsync().ConfigureAwait(true);
            RefreshEnvironment();
        };

        var copy = new Button { Text = "Copy report", Location = new Point(120, 0), Width = 120, Height = 30 };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(_environment.Text);
                MessageBox.Show(this, "Report copied to the clipboard.", "VoiceFlow Diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "VoiceFlow Diagnostics", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        };

        _environment.Location = new Point(0, 44);

        page.Controls.AddRange([refresh, copy, _environment]);
        return page;
    }

    private async Task StartRecognizerAsync()
    {
        if (_recognizer is not null)
        {
            return;
        }

        var language = ((LanguageItem)_language.SelectedItem!).Language;
        _start.Enabled = false;
        _stop.Enabled = true;
        _errors.Clear();
        _errorLines.Clear();
        _speechStatus.Text = $"Starting Whisper for {language.Tag}…";

        foreach (var candidate in _speechFactory.GetCandidateEngines(SpeechEngineKind.WhisperLocal))
        {
            ISpeechRecognizer? recognizer = null;
            try
            {
                recognizer = await _speechFactory.CreateAsync(candidate, language, CancellationToken.None).ConfigureAwait(true);
                recognizer.TextRecognized += OnTextRecognized;
                recognizer.ErrorOccurred += OnSpeechError;

                var result = await recognizer.StartAsync(
                    new SpeechSessionOptions(language, candidate),
                    CancellationToken.None).ConfigureAwait(true);

                if (result.Success)
                {
                    _recognizer = recognizer;
                    _speechStatus.Text = $"Listening with {candidate} ({language.Tag}). Speak naturally, including pauses and punctuation.";
                    _speechStatus.ForeColor = Color.FromArgb(30, 130, 80);
                    return;
                }

                Note($"{candidate} could not start: {result.Error}");
                await recognizer.DisposeAsync().ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                Note($"{candidate} failed: {ex.GetType().Name}: {ex.Message}");
                if (recognizer is not null)
                {
                    await recognizer.DisposeAsync().ConfigureAwait(true);
                }
            }
        }

        _speechStatus.Text = "No speech engine could start. See the errors below.";
        _speechStatus.ForeColor = Color.DarkRed;
        _start.Enabled = true;
        _stop.Enabled = false;
    }

    private async Task StopRecognizerAsync()
    {
        var recognizer = _recognizer;
        _recognizer = null;
        _stop.Enabled = false;

        if (recognizer is not null)
        {
            _speechStatus.Text = "Stopping…";
            try
            {
                var text = await recognizer.StopAsync(CancellationToken.None).ConfigureAwait(true);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    AppendFinal(text);
                }
            }
            catch (Exception ex)
            {
                Note("Stopping failed: " + ex.Message);
            }
            finally
            {
                recognizer.TextRecognized -= OnTextRecognized;
                recognizer.ErrorOccurred -= OnSpeechError;
                await recognizer.DisposeAsync().ConfigureAwait(true);
            }
        }

        _speechStatus.Text = "Stopped.";
        _speechStatus.ForeColor = Color.FromArgb(70, 80, 96);
        _start.Enabled = true;
    }

    private void OnTextRecognized(object? sender, SpeechTextEventArgs e)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => OnTextRecognized(sender, e));
            return;
        }

        if (e.IsFinal)
        {
            AppendFinal(e.Text);
        }
        else
        {
            _transcription.Text = string.Join(" ", new[] { _finalText.ToString(), e.Text }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            _transcription.SelectionStart = _transcription.TextLength;
            _transcription.ScrollToCaret();
        }
    }

    private void OnSpeechError(object? sender, SpeechErrorEventArgs e)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => OnSpeechError(sender, e));
            return;
        }

        Note(e.Error.ToString());
    }

    private void AppendFinal(string text)
    {
        if (_finalText.Length > 0)
        {
            _finalText.Append(' ');
        }

        _finalText.Append(text.Trim());
        _transcription.Text = _finalText.ToString();
    }

    private void Note(string message)
    {
        _errorLines.Add(message);
        _errors.Text = string.Join(Environment.NewLine, _errorLines);
    }

    private async Task RefreshAvailabilityAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var report = await _speechFactory.GetAvailabilityAsync(timeout.Token).ConfigureAwait(true);
            var lines = report.Engines.Select(engine =>
                $"• {engine.DisplayName}: {(engine.Available ? "available" : "unavailable")} ({string.Join(", ", engine.Languages)})");
            _microphone.Text = "Microphone: " + report.MicrophoneDetail + Environment.NewLine + string.Join(Environment.NewLine, lines);
            _environmentAvailability = report;
        }
        catch (Exception ex)
        {
            _microphone.Text = "Speech availability probe failed: " + ex.Message;
            _environmentAvailability = SpeechAvailabilityReport.Unknown;
        }
    }

    private SpeechAvailabilityReport _environmentAvailability = SpeechAvailabilityReport.Unknown;

    private async Task ProbeGoAsync()
    {
        _apiOutput.Clear();
        var key = _apiKey.Text.Trim();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        await AppendProbeAsync(http, "GET https://opencode.ai/inference/go/v1/models", "https://opencode.ai/inference/go/v1/models", null).ConfigureAwait(true);
        await AppendProbeAsync(http, "GET https://opencode.ai/inference/go/v1/usage", "https://opencode.ai/inference/go/v1/usage", key).ConfigureAwait(true);

        if (key.Length > 0)
        {
            try
            {
                var enhancer = new OpenCodeGoTextEnhancer(
                    http,
                    OpenCodeGoTextEnhancer.DefaultBaseUrl,
                    "glm-5.3-flash",
                    key,
                    "ses_diagnostics");
                var usage = await enhancer.GetUsageAsync(CancellationToken.None).ConfigureAwait(true);
                _apiOutput.AppendText("Parsed usage: " + usage.Describe() + Environment.NewLine);
            }
            catch (Exception ex)
            {
                _apiOutput.AppendText("Usage parse failed: " + ex.Message + Environment.NewLine);
            }
        }
        else
        {
            _apiOutput.AppendText("No key entered: usage requires Authorization: Bearer <key> (expect HTTP 401)." + Environment.NewLine);
        }

        _apiOutput.AppendText(Environment.NewLine + "Policy: OpenCode Go is documented for coding agents. VoiceFlow does not send dictation inference to this endpoint." + Environment.NewLine);
    }

    private async Task ProbeConsoleAsync()
    {
        _apiOutput.Clear();
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        await AppendProbeAsync(http, "GET https://opencode.ai/inference/v1/models", "https://opencode.ai/inference/v1/models", null).ConfigureAwait(true);
        _apiOutput.AppendText(
            Environment.NewLine +
            "Console is the pay-as-you-go gateway (OpenAI-compatible path /openai/v1/chat/completions). " +
            "VoiceFlow bills the configured workspace only when AI is enabled and you dictate or press Test connection." +
            Environment.NewLine);
    }

    private async Task AppendProbeAsync(HttpClient http, string label, string url, string? key)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("voiceflow-diagnostics/0.1");
            if (!string.IsNullOrWhiteSpace(key))
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            }

            using var response = await http.SendAsync(request).ConfigureAwait(true);
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
            stopwatch.Stop();

            _apiOutput.AppendText($"{label}{Environment.NewLine}  HTTP {(int)response.StatusCode} {response.ReasonPhrase} in {stopwatch.ElapsedMilliseconds} ms, {body.Length} bytes{Environment.NewLine}");

            if ((int)response.StatusCode == 200 && url.Contains("/models", StringComparison.Ordinal))
            {
                try
                {
                    using var document = JsonDocument.Parse(body);
                    if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                    {
                        var ids = data.EnumerateArray()
                            .Select(item => item.TryGetProperty("id", out var id) ? id.GetString() : null)
                            .Where(id => !string.IsNullOrWhiteSpace(id))
                            .Take(40)
                            .ToArray();
                        _apiOutput.AppendText($"  {data.GetArrayLength()} models: {string.Join(", ", ids)}{Environment.NewLine}");
                    }
                }
                catch (JsonException)
                {
                    _apiOutput.AppendText("  Response was not valid JSON." + Environment.NewLine);
                }
            }
            else if ((int)response.StatusCode != 200)
            {
                _apiOutput.AppendText("  " + Truncate(body.Replace('\r', ' ').Replace('\n', ' '), 300) + Environment.NewLine);
            }

            _apiOutput.AppendText(Environment.NewLine);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _apiOutput.AppendText($"{label}{Environment.NewLine}  FAILED after {stopwatch.ElapsedMilliseconds} ms: {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{Environment.NewLine}");
        }
    }

    private void RefreshEnvironment()
    {
        var builder = new StringBuilder();
        builder.AppendLine($"VoiceFlow Diagnostics {typeof(DiagnosticsForm).Assembly.GetName().Version}");
        builder.AppendLine($"OS: {RuntimeInformation.OSDescription} / {Environment.OSVersion.Version}");
        builder.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription} / {Environment.Version}");
        builder.AppendLine($"Architecture: {RuntimeInformation.ProcessArchitecture}");
        builder.AppendLine($"Package identity: {PackageIdentity()}");
        builder.AppendLine($"Settings: {AppPaths.SettingsFile}");
        builder.AppendLine($"Logs: {AppPaths.LogDirectory}");
        builder.AppendLine();
        builder.AppendLine("Speech availability:");
        foreach (var engine in _environmentAvailability.Engines)
        {
            builder.AppendLine($"  {engine.DisplayName}: available={engine.Available}; languages={string.Join(", ", engine.Languages)}; {engine.Detail}");
        }

        builder.AppendLine($"  Microphone: {_environmentAvailability.MicrophoneDetail}");
        builder.AppendLine();
        builder.AppendLine("Privacy:");
        builder.AppendLine("  - Audio never leaves this machine and is never sent to an AI provider.");
        builder.AppendLine("  - Only recognized text is sent, and only to the provider you configure.");
        builder.AppendLine("  - This diagnostics tool buffers an API key in memory only; it is not saved.");
        builder.AppendLine("  - Reports contain metadata, never transcripts or keys.");
        _environment.Text = builder.ToString();
    }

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

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max] + "…";

    private sealed record LanguageItem(SpeechLanguage Language)
    {
        public override string ToString() => $"{Language.DisplayName} ({Language.Tag})";
    }
}

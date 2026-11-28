using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using VoiceFlow.AI;
using VoiceFlow.App.UI;
using VoiceFlow.Core.Abstractions;
using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Input;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Core.Settings;
using VoiceFlow.Core.Speech;
using VoiceFlow.Speech;
using VoiceFlow.Windows;

namespace VoiceFlow.App.UI;

internal sealed class SettingsForm : Form
{
    private const int SidebarWidth = 220;

    private readonly ISettingsService _settingsService;
    private readonly ICredentialStore _credentials;
    private readonly TextEnhancerFactory _enhancerFactory;
    private readonly SpeechRecognizerFactory _speechFactory;
    private readonly IHotkeyService _hotkey;
    private readonly IAppLogger _logger;
    private readonly Action _onApplied;

    private readonly HotkeyEditor _hotkeyEditor = new();
    private readonly ToggleSwitch _startMinimized = Toggle("Start minimized in the notification area");
    private readonly ToggleSwitch _showIndicator = Toggle("Show the floating indicator while dictating", true);
    private readonly ToggleSwitch _autoInsert = Toggle("Automatically insert the final text", true);
    private readonly ToggleSwitch _restoreClipboard = Toggle("Restore the previous clipboard after pasting", true);
    private readonly ToggleSwitch _copyOnFailure = Toggle("Copy the text to the clipboard if insertion fails", true);
    private readonly ToggleSwitch _diagnosticLogging = Toggle("Write diagnostic logs (metadata only, never texts or keys)", true);
    private readonly ToggleSwitch _saveTranscripts = Toggle("Save raw and corrected transcripts to transcripts.log (opt-in)");
    private readonly ToggleSwitch _saveLastAudio = Toggle("Keep the last dictation audio (last-dictation.wav, overwritten every time)", true);
    private readonly ToggleSwitch _voiceCommands = Toggle("Enable spoken commands and auto-format");
    private readonly ComboBox _insertionMode = Combo();
    private readonly ComboBox _hotkeyMode = Combo();
    private readonly NumericUpDown _doubleTapWindow = Numeric(
        HotkeyGestureStateMachine.MinDoubleTapWindowMs,
        HotkeyGestureStateMachine.MaxDoubleTapWindowMs,
        50,
        HotkeyGestureStateMachine.DefaultDoubleTapWindowMs);
    private readonly NumericUpDown _minimumHold = Numeric(
        HotkeyGestureStateMachine.MinHoldMs,
        HotkeyGestureStateMachine.MaxHoldMs,
        25,
        HotkeyGestureStateMachine.DefaultMinimumHoldMs);

    private readonly ComboBox _language = Combo();
    private readonly ComboBox _languageMode = Combo();
    private readonly AutoHeightLabel _speechStatus = FieldStatus();
    private readonly AutoHeightLabel _modelStatus = FieldStatus();
    private readonly ModernButton _downloadModel = new()
    {
        Text = "Download Whisper model (181 MB)",
        Kind = ModernButtonKind.Primary,
    };
    private readonly ProgressBar _modelProgress = new()
    {
        Height = 8,
        Visible = false,
        Style = ProgressBarStyle.Continuous,
        Maximum = 100,
    };
    private bool _downloadingModel;

    private readonly ToggleSwitch _aiEnabled = Toggle("Enable AI text correction", true);
    private readonly ComboBox _provider = Combo();
    private readonly AutoHeightLabel _providerNote = FieldStatus();
    private readonly TextBox _baseUrl = new() { PlaceholderText = "https://api.example.com/v1" };
    private readonly ComboBox _model = EditableCombo();
    private readonly TextBox _apiKey = new() { UseSystemPasswordChar = true, PlaceholderText = "Paste a key to store it securely" };
    private readonly AutoHeightLabel _keyStatus = FieldStatus();
    private readonly ComboBox _profile = Combo();
    private readonly AutoHeightLabel _profileHint = FieldStatus();
    private readonly ListView _appRules = new()
    {
        Height = 160,
        View = View.Details,
        FullRowSelect = true,
        MultiSelect = true,
        GridLines = false,
        HideSelection = false,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        BorderStyle = BorderStyle.None,
        Font = Theme.UiFont(9.25f),
        BackColor = Theme.Panel,
        ForeColor = Theme.TextPrimary,
    };
    private readonly TextBox _appProcess = new() { PlaceholderText = "Process name, e.g. WhatsApp.Root" };
    private readonly ComboBox _appProfile = Combo();
    private readonly TextBox _vocabulary = new() { PlaceholderText = "Contoso, Fabrikam, VoiceFlow (comma separated)" };
    private readonly NumericUpDown _timeout = Numeric(5, 120, 1, 20);
    private readonly NumericUpDown _maxChars = Numeric(200, 100_000, 500, 4000);
    private readonly AutoHeightLabel _testResult = new()
    {
        Font = Theme.UiFont(9f),
        ForeColor = Theme.TextSecondary,
        BackColor = Theme.SurfaceRaised,
        Padding = new Padding(12, 10, 12, 10),
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
        Text = "Test connection checks the key and the model list (free). Send test correction performs one explicit correction request.",
    };

    private readonly ModernButton _refreshModels = new() { Text = "Refresh models", Kind = ModernButtonKind.Secondary };
    private readonly ModernButton _testButton = new() { Text = "Test connection", Kind = ModernButtonKind.Primary };
    private readonly ModernButton _testCorrectionButton = new() { Text = "Send test correction", Kind = ModernButtonKind.Secondary };
    private Panel? _aiPage;
    private bool _aiBusy;
    private readonly Panel _goPanel = new()
    {
        AutoSize = true,
        Visible = false,
        BackColor = Theme.WarningSoft,
        Padding = new Padding(16),
    };
    private readonly ToggleSwitch _goConfirm = Toggle(
        "I understand OpenCode Go is intended for coding agents, that dictation use is not explicitly approved, and I accept this use of my subscription");

    private readonly TextBox _diagnostics = new()
    {
        Multiline = true,
        ReadOnly = true,
        ScrollBars = ScrollBars.Both,
        WordWrap = false,
        Font = Theme.MonoFont(8.75f),
        BackColor = Theme.SurfaceRaised,
        ForeColor = Theme.TextPrimary,
        BorderStyle = BorderStyle.None,
    };

    private readonly Label _saveStatus = new()
    {
        AutoSize = false,
        Dock = DockStyle.Fill,
        AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = Theme.TextSecondary,
        Text = "Changes are applied when you choose Save.",
    };
    private readonly ModernButton _saveButton = new()
    {
        Text = "Save",
        Kind = ModernButtonKind.Primary,
        AutoSize = false,
        Size = new Size(112, 36),
        Margin = new Padding(0, 0, 8, 0),
    };
    private readonly ModernButton _closeButton = new()
    {
        Text = "Cancel",
        Kind = ModernButtonKind.Secondary,
        AutoSize = false,
        Size = new Size(112, 36),
        Margin = Padding.Empty,
    };

    private readonly Panel _pageHost = new() { Dock = DockStyle.Fill, BackColor = Theme.Background };
    private readonly Dictionary<SettingsSection, Panel> _pages = new();
    private readonly List<SidebarNavButton> _navButtons = new();

    private SpeechAvailabilityReport _availability = SpeechAvailabilityReport.Unknown;
    private HotkeyGesture? _suspendedHotkey;
    private bool _loading;

    public SettingsForm(
        ISettingsService settingsService,
        ICredentialStore credentials,
        TextEnhancerFactory enhancerFactory,
        SpeechRecognizerFactory speechFactory,
        IHotkeyService hotkey,
        IAppLogger logger,
        Action onApplied)
    {
        _settingsService = settingsService;
        _credentials = credentials;
        _enhancerFactory = enhancerFactory;
        _speechFactory = speechFactory;
        _hotkey = hotkey;
        _logger = logger;
        _onApplied = onApplied;

        BuildUi();
        LoadValues();

        Shown += async (_, _) => await RefreshSpeechStatusAsync().ConfigureAwait(true);
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ClampToWorkingArea();
    }

    private void BuildUi()
    {
        Text = "VoiceFlow Settings";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = false;
        ShowInTaskbar = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(1000, 740);
        MinimumSize = new Size(720, 480);
        BackColor = Theme.Background;
        Font = Theme.UiFont(9.5f);
        Icon = VoiceFlowIcons.CreateWindowIcon();
        DoubleBuffered = true;

        _pages[SettingsSection.General] = BuildGeneralPage();
        _pages[SettingsSection.Speech] = BuildSpeechPage();
        _pages[SettingsSection.Ai] = BuildAiPage();
        _pages[SettingsSection.Diagnostics] = BuildDiagnosticsPage();
        _pages[SettingsSection.About] = BuildAboutPage();

        foreach (var page in _pages.Values)
        {
            page.Visible = false;
            _pageHost.Controls.Add(page);
        }

        var right = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Background,
        };
        right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.Absolute, 76));
        right.Controls.Add(_pageHost, 0, 0);
        right.Controls.Add(BuildFooter(), 0, 1);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Background,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, SidebarWidth));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.Controls.Add(BuildSidebar(), 0, 0);
        root.Controls.Add(right, 1, 0);
        Controls.Add(root);

        _saveButton.Click += async (_, _) => await SaveAsync(registerHotkey: true).ConfigureAwait(true);
        _closeButton.Click += (_, _) => Close();
        AcceptButton = _saveButton;
        CancelButton = _closeButton;

        _provider.SelectedIndexChanged += (_, _) => OnProviderChanged();
        _aiEnabled.CheckedChanged += (_, _) => UpdateProviderNote();
        _settingsService.Changed += OnSettingsChanged;

        SelectSection(SettingsSection.General);
    }

    private Control BuildSidebar()
    {
        var sidebar = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
        sidebar.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Panel,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));

        layout.Controls.Add(BuildBrand(), 0, 0);

        var nav = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Margin = Padding.Empty,
            Padding = new Padding(4, 0, 4, 0),
            BackColor = Theme.Panel,
        };
        nav.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var sections = new (SettingsSection Section, string Label)[]
        {
            (SettingsSection.General, "General"),
            (SettingsSection.Speech, "Speech"),
            (SettingsSection.Ai, "AI correction"),
            (SettingsSection.Diagnostics, "Diagnostics"),
            (SettingsSection.About, "About"),
        };

        foreach (var (section, label) in sections)
        {
            var button = new SidebarNavButton(label, _navButtons.Count);
            button.Click += (_, _) => SelectSection(section);
            _navButtons.Add(button);
            var row = nav.RowCount;
            nav.RowCount = row + 1;
            nav.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            nav.Controls.Add(button, 0, row);
        }

        layout.Controls.Add(nav, 0, 1);

        var version = new Label
        {
            Text = "Version " + typeof(SettingsForm).Assembly.GetName().Version,
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(20, 0, 12, 0),
            Font = Theme.UiFont(8.5f),
            ForeColor = Theme.TextMuted,
            AutoEllipsis = true,
        };
        layout.Controls.Add(version, 0, 2);

        sidebar.Controls.Add(layout);
        return sidebar;
    }

    private static Control BuildBrand()
    {
        var brand = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = new Padding(20, 22, 12, 8),
            BackColor = Theme.Panel,
        };
        brand.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 38));
        brand.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        brand.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var mark = new Panel
        {
            Size = new Size(34, 34),
            BackColor = Theme.Accent,
            Margin = new Padding(0, 0, 4, 0),
        };
        mark.Controls.Add(new Label
        {
            Text = "V",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.UiFont(15f, FontStyle.Bold),
            ForeColor = Theme.OnAccent,
        });

        var titles = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Panel,
        };
        titles.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titles.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        titles.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        titles.Controls.Add(new Label
        {
            Text = "VoiceFlow",
            AutoSize = true,
            Font = Theme.UiFont(13f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            Margin = new Padding(0, 0, 0, 2),
        }, 0, 0);
        titles.Controls.Add(new Label
        {
            Text = "Settings",
            AutoSize = true,
            Font = Theme.UiFont(9f),
            ForeColor = Theme.TextSecondary,
            Margin = Padding.Empty,
        }, 0, 1);

        brand.Controls.Add(mark, 0, 0);
        brand.Controls.Add(titles, 1, 0);
        return brand;
    }

    private Control BuildFooter()
    {
        var footer = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Panel,
            Padding = new Padding(24, 0, 24, 0),
        };
        footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Theme.Border);
            e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Panel,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Panel,
        };
        actions.Controls.Add(_closeButton);
        actions.Controls.Add(_saveButton);

        layout.Controls.Add(_saveStatus, 0, 0);
        layout.Controls.Add(actions, 1, 0);
        footer.Controls.Add(layout);
        return footer;
    }

    private void SelectSection(SettingsSection section)
    {
        foreach (var (key, page) in _pages)
        {
            page.Visible = key == section;
        }

        for (var index = 0; index < _navButtons.Count; index++)
        {
            _navButtons[index].Selected = index == (int)section;
        }

        if (_pages.TryGetValue(section, out var selected))
        {
            selected.Visible = true;
            selected.BringToFront();
            selected.AutoScrollPosition = new Point(0, 0);
        }
    }

    private void ClampToWorkingArea()
    {
        var area = Screen.FromControl(this).WorkingArea;
        var maxWidth = Math.Max(Theme.Scale(this, 640), area.Width - Theme.Scale(this, 32));
        var maxHeight = Math.Max(Theme.Scale(this, 480), area.Height - Theme.Scale(this, 32));
        if (Width <= maxWidth && Height <= maxHeight)
        {
            return;
        }

        Size = new Size(Math.Min(Width, maxWidth), Math.Min(Height, maxHeight));
        Location = new Point(
            area.Left + Math.Max(0, (area.Width - Width) / 2),
            area.Top + Math.Max(0, (area.Height - Height) / 2));
    }

    private Panel BuildGeneralPage()
    {
        var page = NewPage();
        var stack = NewPageStack(page, "General", "Startup, shortcut and insertion behaviour.");

        var startup = AddCard(stack, "Startup", "Choose how VoiceFlow opens and what it shows while you speak.");
        AddToggleRow(startup, _startMinimized, "Start minimized", "Launch in the notification area without opening a window.");
        AddToggleRow(startup, _showIndicator, "Show the floating indicator", "A compact pill near the cursor shows listening, processing and completion.");

        var shortcut = AddCard(stack, "Shortcut", "One shortcut handles both dictation and voice editing of a selection.");
        AddRow(shortcut, Description(
            "Click the box and press the combination you want; VoiceFlow records the keys and tells you whether the combination is available before saving. Punctuation keys such as <, , or . are supported. If text is selected, what you say is an instruction for that text (\"hacerlo más corto\", \"más formal\", \"en inglés\", \"quita repeticiones\"); if there is no selection, VoiceFlow dictates. While listening, Enter or Space finishes and Escape cancels. Voice editing needs AI correction and sends only the selected text to the provider, never the audio.", 9f), 12);

        _hotkeyEditor.GestureChanged += (_, _) => UpdateHotkeyAvailability();
        _hotkeyEditor.RecorderFocusEntered += (_, _) => SuspendHotkeyWhileRecording();
        _hotkeyEditor.RecorderFocusLeft += (_, _) => ResumeHotkeyAfterRecording();
        AddRow(shortcut, _hotkeyEditor, 12);

        var reset = new ModernButton { Text = "Reset to Ctrl+Alt+Space", Kind = ModernButtonKind.Secondary };
        reset.Click += (_, _) => _hotkeyEditor.Gesture = HotkeyFormat.Default;
        AddButtons(shortcut, reset);

        AddFieldRow(shortcut, "Shortcut behaviour", _hotkeyMode, null, 560);

        AddTwoFieldRow(
            shortcut,
            "Double-tap window (ms)",
            _doubleTapWindow,
            "Minimum hold (ms)",
            _minimumHold,
            "The window runs from releasing the first quick press to pressing again (200–600 ms). A press shorter than the minimum hold counts as a tap (100–400 ms). Toggle ignores both values. Hold keeps the shortcut pressed while speaking; Hold + double tap adds hands-free listening.",
            160,
            160);

        var insertion = AddCard(stack, "Insertion", "How the final text reaches the application you were writing in.");
        AddToggleRow(insertion, _autoInsert, "Insert automatically", "Write the final text at the cursor without an extra confirmation.");
        AddToggleRow(insertion, _restoreClipboard, "Restore the clipboard", "Put back whatever was on the clipboard before VoiceFlow pasted.");
        AddToggleRow(insertion, _copyOnFailure, "Copy on failure", "If insertion fails, keep the final text on the clipboard and offer it from the tray.");
        AddFieldRow(insertion, "Insertion method", _insertionMode,
            "Paste is the recommended method and preserves the previous clipboard. Use keystrokes only for applications that block pasting.", 420);

        var commands = AddCard(stack, "Voice commands", "Punctuation and formatting spoken as part of a dictation.");
        AddToggleRow(commands, _voiceCommands, "Enable spoken commands and auto-format",
            "Applies to dictation only, never to the instruction that edits a selection.");
        AddRow(commands, Description(
            "Say \"punto y aparte\", \"punto y seguido\", \"nueva línea\", \"coma\", \"abre paréntesis\", \"todo en mayúsculas\" or \"mayúscula\" (English equivalents also work). One-word commands such as \"coma\" and \"guion\" only apply when they are the whole phrase, so normal sentences are left alone. Lists (\"lista con viñetas\", \"numera esto\", \"haz una lista\") need AI correction; with AI off the request is kept as text and VoiceFlow tells you.", 9f), 0);

        return page;
    }

    private Panel BuildSpeechPage()
    {
        var page = NewPage();
        var stack = NewPageStack(page, "Speech", "The language you speak and the local Whisper model that transcribes it.");

        var language = AddCard(stack, "Language", "VoiceFlow does not translate. Choose what you are speaking so the recognizer expects the right words.");
        AddFieldRow(language, "Spoken language", _language,
            "English (United States) and Spanish (Spain) are supported on this machine.", 340);
        AddFieldRow(language, "Language handling", _languageMode,
            "Fixed — the configured language with the original generic decoder prompt. Mixed — force the configured language and add technical English terms (commit, deploy, pipeline, QBR…) so Whisper keeps them exactly; your personal vocabulary is included. Automatic — let Whisper detect the language of each recording. Audio is always processed on this machine; no recording leaves the PC in any mode.",
            520);

        var model = AddCard(stack, "Model", "Whisper local (whisper.cpp) runs fully on this machine. It is the only engine: the legacy SAPI and Windows Media recognizers were removed because their quality was far below Whisper.");
        AddRow(model, _modelStatus, 10);
        AddButtons(model, _downloadModel);
        AddRow(model, _modelProgress, 12);

        var check = new ModernButton { Text = "Check model and microphone", Kind = ModernButtonKind.Secondary };
        check.Click += async (_, _) => await RefreshSpeechStatusAsync().ConfigureAwait(true);
        var micSettings = new ModernButton { Text = "Open microphone privacy settings", Kind = ModernButtonKind.Secondary };
        micSettings.Click += (_, _) => OpenSettingsUri("ms-settings:privacy-microphone");
        AddButtons(model, check, micSettings);
        AddRow(model, _speechStatus, 0);

        _downloadModel.Click += async (_, _) => await DownloadModelAsync().ConfigureAwait(true);
        return page;
    }

    private Panel BuildAiPage()
    {
        var page = NewPage();
        _aiPage = page;
        var stack = NewPageStack(page, "AI correction", "Optional text correction. Only recognized text is sent, and only to the provider you choose.");

        var provider = AddCard(stack, "Provider", "The correction service. Microphone audio never leaves this machine; only the transcribed text is sent.");
        AddToggleRow(provider, _aiEnabled, "Enable AI text correction", "Turn this off to insert raw transcriptions.");
        AddRow(provider, _testResult, 16);

        AddFieldRow(provider, "Provider", _provider, null, 420);
        AddRow(provider, _providerNote, 12);
        AddFieldRow(provider, "API base URL", _baseUrl, null, 0);

        var modelRow = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = Theme.Panel,
        };
        modelRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        modelRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var modelField = BuildField("Model", _model, null, 0, 32);
        modelField.Margin = new Padding(0, 0, 12, 0);
        _refreshModels.Click += async (_, _) => await RefreshModelsAsync().ConfigureAwait(true);
        _refreshModels.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        _refreshModels.Margin = new Padding(0, 0, 0, 2);
        modelRow.Controls.Add(modelField, 0, 0);
        modelRow.Controls.Add(_refreshModels, 1, 0);
        AddRow(provider, modelRow, 16);

        AddFieldRow(provider, "API key (Windows Credential Manager)", _apiKey, null, 0);

        var saveKey = new ModernButton { Text = "Save key", Kind = ModernButtonKind.Primary };
        saveKey.Click += async (_, _) => await SaveApiKeyAsync().ConfigureAwait(true);
        var deleteKey = new ModernButton { Text = "Delete", Kind = ModernButtonKind.Danger };
        deleteKey.Click += async (_, _) => await DeleteApiKeyAsync().ConfigureAwait(true);
        AddButtons(provider, saveKey, deleteKey);
        AddRow(provider, _keyStatus, 12);

        var goLayout = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = Theme.WarningSoft,
        };
        goLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow(goLayout, Description(
            "OpenCode Go is documented for coding agents; dictation traffic is not explicitly approved. VoiceFlow identifies honestly (voiceflow/0.1 + x-opencode-session) and sends only recognized text. OpenCode monitors traffic and may rate-limit this use. Dictation through Go stays disabled until you acknowledge below.",
            9f, Theme.WarningText), 12);
        AddToggleRow(goLayout, _goConfirm,
            "I understand OpenCode Go is intended for coding agents, that dictation use is not explicitly approved, and I accept this use of my subscription",
            background: Theme.WarningSoft);
        _goPanel.Controls.Add(goLayout);
        AddRow(provider, _goPanel, 16);

        _testButton.Click += async (_, _) => await TestConnectionAsync().ConfigureAwait(true);
        _testCorrectionButton.Click += async (_, _) => await SendTestCorrectionAsync().ConfigureAwait(true);
        AddButtons(provider, _testButton, _testCorrectionButton);
        AddRow(provider, Description(
            "Test connection checks the key and the model list (free). Send test correction sends one short sample sentence and may consume a small amount of your subscription.",
            8.75f), 0);

        var correction = AddCard(stack, "Correction", "How much the model may rewrite your text.");
        AddFieldRow(correction, "Correction profile", _profile, null, 420);
        _profile.SelectedIndexChanged += (_, _) => UpdateProfileHint();
        AddRow(correction, _profileHint, 16);
        AddTwoFieldRow(
            correction,
            "Request timeout (seconds)",
            _timeout,
            "Maximum input characters",
            _maxChars,
            null,
            160,
            160);

        var vocabulary = AddCard(stack, "Vocabulary", "Names, brands and technical terms the corrector must keep exact.");
        AddFieldRow(vocabulary, "Terms (comma separated)", _vocabulary,
            "These terms are sent only as text to the correction model. In Mixed language handling they also become decoder context for the local recognizer, which is why product names and acronyms survive dictation.",
            0);

        var rules = AddCard(stack, "Application rules", "The profile above is the global default. Add a rule to correct differently in one application.");
        AddRow(rules, Description(
            "Match by process name, with or without .exe, case-insensitive. Rules apply to dictation only; voice editing of a selection always uses its own selection-edit profile. The speech language is not changed per application.", 9f), 12);

        if (_appRules.Columns.Count == 0)
        {
            _appRules.Columns.Add("Process", 250);
            _appRules.Columns.Add("Correction profile", 250);
        }

        AddRow(rules, BorderedHost(_appRules, 160), 12);

        var ruleInputs = new TableLayoutPanel
        {
            ColumnCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = Theme.Panel,
        };
        ruleInputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        ruleInputs.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
        ruleInputs.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var processField = BuildField("Process name", _appProcess, null, 0, 32);
        processField.Margin = new Padding(0, 0, 12, 0);
        var profileField = BuildField("Correction profile", _appProfile, null, 0, 32);
        profileField.Margin = new Padding(0, 0, 12, 0);
        var addRule = new ModernButton { Text = "Add rule", Kind = ModernButtonKind.Primary };
        addRule.Click += (_, _) => AddAppRuleFromInputs();
        addRule.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
        addRule.Margin = new Padding(0, 0, 0, 2);
        ruleInputs.Controls.Add(processField, 0, 0);
        ruleInputs.Controls.Add(profileField, 1, 0);
        ruleInputs.Controls.Add(addRule, 2, 0);
        AddRow(rules, ruleInputs, 12);

        var removeRule = new ModernButton { Text = "Remove selected", Kind = ModernButtonKind.Danger };
        removeRule.Click += (_, _) => RemoveSelectedAppRules();
        var chatsPreset = new ModernButton { Text = "Chats → Clarity", Kind = ModernButtonKind.Secondary };
        chatsPreset.Click += (_, _) => ApplyAppProfilePreset(
            ["WhatsApp.Root", "ms-teams", "slack", "Discord", "Telegram"],
            TextEnhancementProfiles.ClarityId);
        var emailPreset = new ModernButton { Text = "Email → Clarity", Kind = ModernButtonKind.Secondary };
        emailPreset.Click += (_, _) => ApplyAppProfilePreset(
            ["OUTLOOK", "thunderbird"],
            TextEnhancementProfiles.ClarityId);
        var codePreset = new ModernButton { Text = "Code/terminal → Minimal", Kind = ModernButtonKind.Secondary };
        codePreset.Click += (_, _) => ApplyAppProfilePreset(
            ["Code", "WindowsTerminal", "powershell", "cmd"],
            TextEnhancementProfiles.MinimalId);
        AddButtons(rules, removeRule, chatsPreset, emailPreset, codePreset);

        return page;
    }

    private Panel BuildDiagnosticsPage()
    {
        var page = NewPage();
        var stack = NewPageStack(page, "Diagnostics", "Privacy-first defaults and the metadata needed to troubleshoot VoiceFlow.");

        var privacy = AddCard(stack, "Privacy", "Audio never leaves this machine. Only recognized text is sent to the provider you choose.");
        AddToggleRow(privacy, _diagnosticLogging, "Write diagnostic logs",
            "Metadata only: never texts, keys or audio.");
        AddToggleRow(privacy, _saveTranscripts, "Save raw and corrected transcripts",
            "Opt-in journal in transcripts.log. It stays on this machine and rotates at 2 MB.");
        AddToggleRow(privacy, _saveLastAudio, "Keep the last dictation audio",
            $"One WAV at {AppPaths.LastAudioFile}. Each new recording overwrites it; it never leaves this PC and can be deleted at any time.");

        var diagnostics = AddCard(stack, "Diagnostics", "Installation, shortcut, speech engine, provider and credential metadata. No secrets are included.");
        var logButton = new ModernButton { Text = "Open log folder", Kind = ModernButtonKind.Secondary };
        logButton.Click += (_, _) => OpenFolder(AppPaths.LogDirectory);
        var lastAudioButton = new ModernButton { Text = "Open last audio", Kind = ModernButtonKind.Secondary };
        lastAudioButton.Click += (_, _) => OpenFileOrFolder(AppPaths.LastAudioFile);
        var transcriptButton = new ModernButton { Text = "Open transcripts.log", Kind = ModernButtonKind.Secondary };
        transcriptButton.Click += (_, _) => OpenFileOrFolder(
            Path.Combine(AppPaths.LogDirectory, "transcripts.log"));
        var copyReport = new ModernButton { Text = "Copy diagnostics report", Kind = ModernButtonKind.Secondary };
        copyReport.Click += (_, _) => CopyDiagnosticsReport();
        var refresh = new ModernButton { Text = "Refresh", Kind = ModernButtonKind.Primary };
        refresh.Click += async (_, _) =>
        {
            await RefreshSpeechStatusAsync().ConfigureAwait(true);
            UpdateDiagnosticsReport();
        };
        AddButtons(diagnostics, logButton, lastAudioButton, transcriptButton, copyReport, refresh);
        AddRow(diagnostics, BorderedHost(_diagnostics, 320), 0);

        return page;
    }

    private Panel BuildAboutPage()
    {
        var page = NewPage();
        var stack = NewPageStack(page, "About", "A small local-first dictation utility for Windows.");

        var about = AddCard(stack, "VoiceFlow", "Press or hold the shortcut, speak, and release. VoiceFlow inserts the corrected text where you were typing.");
        AddRow(about, Description($"Version {typeof(SettingsForm).Assembly.GetName().Version} · .NET 10 · WinForms · local Whisper.", 9f), 12);
        AddRow(about, Description(
            "Audio never leaves this PC. Only recognized text — or, for a selection edit, the selected text and your spoken instruction — is sent to the AI provider you configure. The most recent recording is kept locally as last-dictation.wav (one file, overwritten each time; turn it off in Diagnostics). The transcript journal is opt-in. Nothing is ever uploaded.", 9f), 12);
        AddRow(about, Description($"Settings: {AppPaths.SettingsFile}", 9f), 12);
        AddRow(about, Description($"Logs: {AppPaths.LogDirectory}", 9f), 0);

        var privacy = AddCard(stack, "At a glance", "The same promises apply to every feature in this window.");
        AddRow(privacy, Description("• One shortcut: with a selection it edits text; without one it dictates.", 9f), 8);
        AddRow(privacy, Description("• AI correction is optional and can be replaced by any supported provider.", 9f), 8);
        AddRow(privacy, Description("• Keys live in Windows Credential Manager, never in settings or logs.", 9f), 8);
        AddRow(privacy, Description("• Rules apply only to dictation; selection edits always use the selection-edit profile.", 9f), 0);

        return page;
    }

    private static Panel NewPage() => new()
    {
        Dock = DockStyle.Fill,
        AutoScroll = true,
        BackColor = Theme.Background,
        Padding = new Padding(24),
        Visible = false,
    };

    private static TableLayoutPanel NewPageStack(Panel page, string title, string subtitle)
    {
        var stack = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Background,
        };
        stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var header = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = Theme.Background,
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddRow(header, new Label
        {
            Text = title,
            AutoSize = true,
            Font = Theme.UiFont(18f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            Margin = Padding.Empty,
        }, 6);
        AddRow(header, Description(subtitle, 9.5f), 0);

        AddRow(stack, header, 20);
        page.Controls.Add(stack);
        return stack;
    }

    /// <summary>Adds a white card and returns the table that receives its rows.</summary>
    private static TableLayoutPanel AddCard(TableLayoutPanel stack, string title, string? description = null)
    {
        var card = new CardPanel();
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Panel,
        };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        AddRow(body, new Label
        {
            Text = title,
            AutoSize = true,
            Font = Theme.UiFont(13f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            Margin = Padding.Empty,
        }, 4);
        if (!string.IsNullOrWhiteSpace(description))
        {
            AddRow(body, Description(description, 9f), 16);
        }

        card.Controls.Add(body);
        AddRow(stack, card, 16);
        return body;
    }

    /// <summary>Appends a full-width, auto-sized row to a card or section table.</summary>
    private static void AddRow(TableLayoutPanel grid, Control control, int bottom = 12)
    {
        var row = grid.RowCount;
        grid.RowCount = row + 1;
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        control.Dock = DockStyle.Fill;
        control.Margin = new Padding(0, 0, 0, bottom);
        grid.Controls.Add(control, 0, row);
    }

    /// <summary>A caption above the editor, the 32 px editor and an optional hint, in one row.</summary>
    private static void AddFieldRow(
        TableLayoutPanel body,
        string label,
        Control control,
        string? hint = null,
        int width = 0,
        int height = 32)
    {
        AddRow(body, BuildField(label, control, hint, width, height), 16);
    }

    private static TableLayoutPanel BuildField(string label, Control control, string? hint, int width, int height)
    {
        var field = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = Theme.Panel,
        };
        field.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        AddRow(field, new Label
        {
            Text = label,
            AutoSize = true,
            Font = Theme.UiFont(9.5f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            Margin = Padding.Empty,
        }, 6);

        var editor = CreateEditor(control, height);
        control.AccessibleName ??= label;
        if (!string.IsNullOrWhiteSpace(hint))
        {
            control.AccessibleDescription ??= hint;
        }

        AddRow(field, editor, hint is null ? 0 : 6);
        if (width > 0)
        {
            editor.Dock = DockStyle.None;
            editor.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            editor.Size = new Size(width, height);
        }

        if (!string.IsNullOrWhiteSpace(hint))
        {
            AddRow(field, Description(hint, 8.75f), 0);
        }

        return field;
    }

    private static Control CreateEditor(Control control, int height)
    {
        control.Margin = Padding.Empty;
        switch (control)
        {
            case ComboBox combo:
                combo.Font = Theme.UiFont(10f);
                return new ComboFrame(combo, height);
            case NumericUpDown numeric:
                numeric.Font = Theme.UiFont(10f);
                return new FieldShell(numeric, height);
            case TextBox textBox:
                return new FieldShell(textBox, height);
            default:
                return control;
        }
    }

    private static void AddTwoFieldRow(
        TableLayoutPanel body,
        string firstLabel,
        Control first,
        string secondLabel,
        Control second,
        string? hint,
        int firstWidth = 0,
        int secondWidth = 0)
    {
        var grid = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = Theme.Panel,
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));

        var firstField = BuildField(firstLabel, first, null, firstWidth, 32);
        firstField.Margin = new Padding(0, 0, 12, 0);
        var secondField = BuildField(secondLabel, second, null, secondWidth, 32);
        secondField.Margin = Padding.Empty;
        grid.Controls.Add(firstField, 0, 0);
        grid.Controls.Add(secondField, 1, 0);

        AddRow(body, grid, string.IsNullOrWhiteSpace(hint) ? 16 : 6);
        if (!string.IsNullOrWhiteSpace(hint))
        {
            AddRow(body, Description(hint, 8.75f), 16);
        }
    }

    private static void AddToggleRow(
        TableLayoutPanel body,
        ToggleSwitch toggle,
        string title,
        string? description = null,
        Color? background = null)
    {
        var surface = background ?? Theme.Panel;
        toggle.Text = title;
        toggle.AccessibleName = title;
        toggle.AccessibleDescription = description;
        toggle.BackColor = surface;

        var row = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = surface,
        };
        row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var text = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            BackColor = surface,
        };
        text.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

        var titleLabel = new Label
        {
            Text = title,
            AutoSize = true,
            Font = Theme.UiFont(10f, FontStyle.Bold),
            ForeColor = Theme.TextPrimary,
            Cursor = Cursors.Hand,
            Margin = Padding.Empty,
        };
        AddRow(text, titleLabel, string.IsNullOrWhiteSpace(description) ? 0 : 3);

        AutoHeightLabel? descriptionLabel = null;
        if (!string.IsNullOrWhiteSpace(description))
        {
            descriptionLabel = Description(description, 9f);
            descriptionLabel.Cursor = Cursors.Hand;
            AddRow(text, descriptionLabel, 0);
        }

        toggle.Anchor = AnchorStyles.Right;
        toggle.Margin = new Padding(16, 2, 0, 2);
        row.Controls.Add(text, 0, 0);
        row.Controls.Add(toggle, 1, 0);

        titleLabel.Click += (_, _) => toggle.Checked = !toggle.Checked;
        if (descriptionLabel is not null)
        {
            descriptionLabel.Click += (_, _) => toggle.Checked = !toggle.Checked;
        }

        AddRow(body, row, 12);
    }

    private static void AddButtons(TableLayoutPanel body, params Control[] controls)
    {
        var flow = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
            WrapContents = true,
            FlowDirection = FlowDirection.LeftToRight,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Panel,
        };

        foreach (var control in controls)
        {
            control.Margin = new Padding(0, 0, 8, 8);
            flow.Controls.Add(control);
        }

        AddRow(body, flow, 8);
    }

    private static Panel FixedHeightHost(Control control, int height)
    {
        var host = new Panel
        {
            Height = height,
            Dock = DockStyle.Fill,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            BackColor = Theme.Panel,
        };
        control.Dock = DockStyle.Fill;
        control.Margin = Padding.Empty;
        host.Controls.Add(control);
        return host;
    }

    /// <summary>A fixed-height panel with a subtle 1 px rounded border, used for the list and report.</summary>
    private static Panel BorderedHost(Control control, int height)
    {
        var host = FixedHeightHost(control, height);
        host.Padding = new Padding(1);
        host.Paint += (_, e) =>
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = new Rectangle(0, 0, Math.Max(1, host.Width - 1), Math.Max(1, host.Height - 1));
            using var path = Theme.RoundedRectangle(bounds, Theme.Scale(host, 8));
            using var pen = new Pen(Theme.InputBorder);
            e.Graphics.DrawPath(pen, path);
        };
        return host;
    }

    private static AutoHeightLabel Description(string text, float size = 9f, Color? color = null) => new()
    {
        Text = text,
        Font = Theme.UiFont(size),
        ForeColor = color ?? Theme.TextSecondary,
    };

    private static AutoHeightLabel FieldStatus() => new()
    {
        Font = Theme.UiFont(8.75f),
        ForeColor = Theme.TextSecondary,
    };

    private static ToggleSwitch Toggle(string text, bool isChecked = false) => new()
    {
        Text = text,
        Checked = isChecked,
    };

    private static ComboBox Combo() => new()
    {
        DropDownStyle = ComboBoxStyle.DropDownList,
        FlatStyle = FlatStyle.Flat,
        Font = Theme.UiFont(10f),
        BackColor = Theme.Panel,
        ForeColor = Theme.TextPrimary,
        IntegralHeight = false,
        DropDownHeight = 260,
    };

    private static ComboBox EditableCombo() => new()
    {
        DropDownStyle = ComboBoxStyle.DropDown,
        FlatStyle = FlatStyle.Flat,
        Font = Theme.UiFont(10f),
        BackColor = Theme.Panel,
        ForeColor = Theme.TextPrimary,
        IntegralHeight = false,
        DropDownHeight = 260,
    };

    private static NumericUpDown Numeric(decimal minimum, decimal maximum, decimal increment, decimal value) => new()
    {
        Minimum = minimum,
        Maximum = maximum,
        Increment = increment,
        Value = Math.Clamp(value, minimum, maximum),
        BorderStyle = BorderStyle.None,
        Font = Theme.UiFont(10f),
        BackColor = Theme.Panel,
        ForeColor = Theme.TextPrimary,
        TextAlign = HorizontalAlignment.Left,
    };

    private enum SettingsSection
    {
        General,
        Speech,
        Ai,
        Diagnostics,
        About,
    }

    private sealed record ModeItem(string Label, InsertionMode Mode)
    {
        public override string ToString() => Label;
    }

    private sealed record HotkeyModeItem(string Label, HotkeyMode Mode)
    {
        public override string ToString() => Label;
    }

    private sealed record LanguageItem(SpeechLanguage Language)
    {
        public override string ToString() => $"{Language.DisplayName} ({Language.Tag})";
    }

    private sealed record LanguageModeItem(string Label, SpeechLanguageMode Mode)
    {
        public override string ToString() => Label;
    }

    private sealed record ProfileItem(TextEnhancementProfile Profile)
    {
        public string Id => Profile.Id;

        public override string ToString() => Profile.Name;
    }

    private sealed record ProviderItem(ProviderDescriptor Descriptor)
    {
        public string Id => Descriptor.ProviderId;

        public override string ToString() => Descriptor.DisplayName;
    }

    private void LoadValues()
    {
        _loading = true;
        try
        {
            var settings = _settingsService.Current;

            _hotkeyEditor.Gesture = HotkeyFormat.Parse(settings.General.Hotkey);
            _startMinimized.Checked = settings.General.StartMinimized;
            _showIndicator.Checked = settings.General.ShowFloatingIndicator;
            _autoInsert.Checked = settings.General.AutoInsert;
            _restoreClipboard.Checked = settings.General.RestoreClipboard;
            _copyOnFailure.Checked = settings.General.CopyOnFailure;
            _diagnosticLogging.Checked = settings.General.EnableDiagnosticLogging;
            _saveTranscripts.Checked = settings.General.SaveTranscripts;
            _saveLastAudio.Checked = settings.General.SaveLastAudio;
            _voiceCommands.Checked = settings.General.VoiceCommandsEnabled;

            _insertionMode.Items.Clear();
            _insertionMode.Items.Add(new ModeItem("Paste (recommended)", InsertionMode.Paste));
            _insertionMode.Items.Add(new ModeItem("Send keystrokes", InsertionMode.TypeText));
            _insertionMode.SelectedIndex = settings.General.InsertionMode == InsertionMode.TypeText ? 1 : 0;

            _hotkeyMode.Items.Clear();
            _hotkeyMode.Items.Add(new HotkeyModeItem("Toggle — press to start, press again to stop", HotkeyMode.Toggle));
            _hotkeyMode.Items.Add(new HotkeyModeItem("Hold — keep pressed while speaking, release to insert", HotkeyMode.Hold));
            _hotkeyMode.Items.Add(new HotkeyModeItem("Hold + double tap — hold to talk, double tap for hands-free", HotkeyMode.HoldOrDoubleTap));
            _hotkeyMode.SelectedIndex = settings.General.HotkeyMode switch
            {
                HotkeyMode.Hold => 1,
                HotkeyMode.HoldOrDoubleTap => 2,
                _ => 0,
            };

            _doubleTapWindow.Value = Math.Clamp(
                settings.General.DoubleTapWindowMs,
                HotkeyGestureStateMachine.MinDoubleTapWindowMs,
                HotkeyGestureStateMachine.MaxDoubleTapWindowMs);
            _minimumHold.Value = Math.Clamp(
                settings.General.MinimumHoldMs,
                HotkeyGestureStateMachine.MinHoldMs,
                HotkeyGestureStateMachine.MaxHoldMs);

            _language.Items.Clear();
            foreach (var language in SpeechLanguage.All)
            {
                _language.Items.Add(new LanguageItem(language));
            }

            _language.SelectedIndex = SpeechLanguage.FromTag(settings.Speech.Language).Tag == SpeechLanguage.SpanishSpain.Tag ? 1 : 0;

            _languageMode.Items.Clear();
            _languageMode.Items.Add(new LanguageModeItem(
                "Fixed — configured language, generic decoder prompt",
                SpeechLanguageMode.Fixed));
            _languageMode.Items.Add(new LanguageModeItem(
                "Mixed — Spanish + English technical terms",
                SpeechLanguageMode.Mixed));
            _languageMode.Items.Add(new LanguageModeItem(
                "Automatic — Whisper detects the language",
                SpeechLanguageMode.Auto));
            _languageMode.SelectedIndex = settings.Speech.LanguageMode switch
            {
                SpeechLanguageMode.Mixed => 1,
                SpeechLanguageMode.Auto => 2,
                _ => 0,
            };

            UpdateModelStatus();

            _aiEnabled.Checked = settings.Ai.Enabled;

            _provider.Items.Clear();
            foreach (var descriptor in _enhancerFactory.Catalog.Providers)
            {
                _provider.Items.Add(new ProviderItem(descriptor));
            }

            var providerIndex = 0;
            for (var index = 0; index < _provider.Items.Count; index++)
            {
                if (((ProviderItem)_provider.Items[index]!).Id == settings.Ai.Provider.ProviderId)
                {
                    providerIndex = index;
                    break;
                }
            }

            _provider.SelectedIndex = providerIndex;

            var descriptorForSettings = _enhancerFactory.Catalog.Get(settings.Ai.Provider.ProviderId);
            _baseUrl.Text = string.IsNullOrWhiteSpace(settings.Ai.Provider.ApiBaseUrl)
                ? descriptorForSettings.DefaultBaseUrl
                : settings.Ai.Provider.ApiBaseUrl;
            _model.Text = settings.Ai.Provider.ModelId;
            _goConfirm.Checked = settings.Ai.Provider.HasConfirmedUsageTerms;

            _profile.Items.Clear();
            foreach (var profile in TextEnhancementProfiles.All)
            {
                _profile.Items.Add(new ProfileItem(profile));
            }

            _profile.SelectedIndex = 0;
            var desiredProfile = TextEnhancementProfiles.Get(settings.Ai.ProfileId).Id;
            for (var index = 0; index < _profile.Items.Count; index++)
            {
                if (((ProfileItem)_profile.Items[index]!).Id == desiredProfile)
                {
                    _profile.SelectedIndex = index;
                    break;
                }
            }

            UpdateProfileHint();

            _appProfile.Items.Clear();
            foreach (var profile in TextEnhancementProfiles.All)
            {
                _appProfile.Items.Add(new ProfileItem(profile));
            }

            _appProfile.SelectedIndex = 0;
            for (var index = 0; index < _appProfile.Items.Count; index++)
            {
                if (((ProfileItem)_appProfile.Items[index]!).Id == TextEnhancementProfiles.ClarityId)
                {
                    _appProfile.SelectedIndex = index;
                    break;
                }
            }

            _appRules.Items.Clear();
            foreach (var rule in settings.Ai.AppProfiles ?? [])
            {
                AddAppRule(rule.Process, rule.ProfileId);
            }

            _vocabulary.Text = string.Join(", ", settings.Ai.Vocabulary ?? []);
            _timeout.Value = Math.Clamp(settings.Ai.Provider.RequestTimeoutSeconds, 5, 120);
            _maxChars.Value = Math.Clamp(settings.Ai.MaxInputCharacters, 200, 100_000);

            UpdateProviderNote();
            UpdateKeyStatus();
            UpdateDiagnosticsReport();
        }
        finally
        {
            _loading = false;
        }
    }

    private string SelectedProviderId => ((ProviderItem)_provider.SelectedItem!).Id;

    private void OnProviderChanged()
    {
        if (_loading)
        {
            return;
        }

        var descriptor = _enhancerFactory.Catalog.Get(SelectedProviderId);
        var current = _settingsService.Current.Ai.Provider;
        _baseUrl.Text = current.ProviderId == descriptor.ProviderId && !string.IsNullOrWhiteSpace(current.ApiBaseUrl)
            ? current.ApiBaseUrl
            : descriptor.DefaultBaseUrl;
        _model.Items.Clear();
        _model.Text = current.ProviderId == descriptor.ProviderId ? current.ModelId : string.Empty;
        _goConfirm.Checked = current.ProviderId == descriptor.ProviderId && current.HasConfirmedUsageTerms;
        _testResult.Text = "Test connection checks the key and the model list (free). Send test correction performs one explicit correction request.";
        _testResult.ForeColor = Theme.TextSecondary;
        _testResult.BackColor = Theme.SurfaceRaised;
        UpdateProviderNote();
        UpdateKeyStatus();
    }

    private void UpdateProviderNote()
    {
        if (_provider.SelectedItem is not ProviderItem)
        {
            return;
        }

        var descriptor = _enhancerFactory.Catalog.Get(SelectedProviderId);
        _goPanel.Visible = descriptor.ProviderId == ProviderIds.OpenCodeGo;
        _providerNote.Text = descriptor.Description + " " + descriptor.UsageNote;
        _providerNote.ForeColor = descriptor.PermittedForVoiceFlow ? Theme.TextSecondary : Theme.WarningText;

        _baseUrl.Enabled = descriptor.SupportsCustomBaseUrl;
        _baseUrl.PlaceholderText = descriptor.SupportsCustomBaseUrl ? string.Empty : "Not used by this provider";
        _model.Enabled = _aiEnabled.Checked;
        _provider.Enabled = _aiEnabled.Checked;
        UpdateKeyStatus();
    }

    private void UpdateKeyStatus()
    {
        var providerId = SelectedProviderId;
        var descriptor = _enhancerFactory.Catalog.Get(providerId);
        if (!descriptor.RequiresApiKey)
        {
            _keyStatus.Text = "No API key is required for this provider.";
            _apiKey.Enabled = false;
            return;
        }

        _apiKey.Enabled = true;
        try
        {
            var target = ProviderIds.CredentialTarget(providerId);
            _keyStatus.Text = _credentials.Exists(target)
                ? $"A key is stored in Windows Credential Manager for {descriptor.DisplayName}."
                : $"No key stored for {descriptor.DisplayName}. Enter one above and choose Save key.";
        }
        catch (Exception ex)
        {
            _logger.Warn("Credential status check failed.", ex);
            _keyStatus.Text = "The stored credential could not be checked.";
        }
    }

    private async Task SaveApiKeyAsync()
    {
        var key = _apiKey.Text.Trim();
        if (key.Length == 0)
        {
            ShowAiResult(false, "Type the API key first, then choose Save key.");
            return;
        }

        try
        {
            await _credentials.SetAsync(ProviderIds.CredentialTarget(SelectedProviderId), key, SelectedProviderId)
                .ConfigureAwait(true);
            _apiKey.Clear();
            UpdateKeyStatus();
            ShowAiResult(true, "API key stored in Windows Credential Manager. You can now fetch models or test the connection.");
            _logger.Info($"Stored an API key for provider {SelectedProviderId}.");
        }
        catch (Exception ex)
        {
            _logger.Warn("Storing the API key failed.", ex);
            ShowAiResult(false, "The key could not be stored: " + ex.Message);
        }
    }

    private async Task DeleteApiKeyAsync()
    {
        try
        {
            var deleted = await _credentials.DeleteAsync(ProviderIds.CredentialTarget(SelectedProviderId)).ConfigureAwait(true);
            UpdateKeyStatus();
            ShowAiResult(true, deleted ? "Stored key deleted." : "There was no stored key to delete.");
        }
        catch (Exception ex)
        {
            _logger.Warn("Deleting the API key failed.", ex);
            ShowAiResult(false, "The key could not be deleted: " + ex.Message);
        }
    }

    /// <summary>Stores a key typed in the box (without an extra button press) and verifies one exists.</summary>
    private async Task<bool> EnsureApiKeyAvailableAsync()
    {
        var descriptor = _enhancerFactory.Catalog.Get(SelectedProviderId);
        if (!descriptor.RequiresApiKey)
        {
            return true;
        }

        var target = ProviderIds.CredentialTarget(descriptor.ProviderId);
        var typed = _apiKey.Text.Trim();
        if (typed.Length > 0)
        {
            try
            {
                await _credentials.SetAsync(target, typed, descriptor.ProviderId).ConfigureAwait(true);
                _apiKey.Clear();
                UpdateKeyStatus();
                _logger.Info($"Stored a new API key for {descriptor.ProviderId} while testing.");
            }
            catch (Exception ex)
            {
                _logger.Warn("Storing the API key failed.", ex);
                ShowAiResult(false, "The key could not be stored in Windows Credential Manager: " + ex.Message);
                return false;
            }
        }

        try
        {
            if (!_credentials.Exists(target))
            {
                ShowAiResult(
                    false,
                    $"No API key is stored for {descriptor.DisplayName}. Paste the key in the box above and press Test connection again — it is saved automatically.");
                return false;
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("Reading the stored credential failed.", ex);
            ShowAiResult(false, "The stored credential could not be read: " + ex.Message);
            return false;
        }

        return true;
    }

    private async Task RefreshModelsAsync()
    {
        if (_aiBusy)
        {
            return;
        }

        SetAiBusy(true, "Fetching models...");
        try
        {
            if (!_aiEnabled.Checked)
            {
                ShowAiResult(false, "Enable AI text correction first.");
                return;
            }

            if (!await EnsureApiKeyAvailableAsync().ConfigureAwait(true))
            {
                return;
            }

            await PersistAsync(registerHotkey: false).ConfigureAwait(true);

            var descriptor = _enhancerFactory.Catalog.Get(SelectedProviderId);
            ShowAiResult(true, $"Contacting {descriptor.DisplayName} ({_baseUrl.Text.Trim()})...");

            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var enhancer = await _enhancerFactory.CreateAsync(BuildAiSettings(), cancellation.Token).ConfigureAwait(true);
            if (enhancer is null)
            {
                ShowAiResult(false, "AI is enabled but the provider could not be created. Check the provider, base URL and key.");
                return;
            }

            var models = await enhancer.GetAvailableModelsAsync(cancellation.Token).ConfigureAwait(true);
            var current = _model.Text;
            _model.Items.Clear();
            foreach (var model in models)
            {
                _model.Items.Add(model.Id);
            }

            if (!string.IsNullOrWhiteSpace(current))
            {
                _model.Text = current;
            }
            else if (models.Count > 0)
            {
                _model.Text = models[0].Id;
            }

            ShowAiResult(
                true,
                models.Count == 0
                    ? "The provider responded but returned no models."
                    : $"Connected to {descriptor.DisplayName}. Found {models.Count} model(s). Choose one and press Save.");
            _logger.Info($"Model listing for {descriptor.ProviderId} returned {models.Count} model(s).");
        }
        catch (EnhancementException ex)
        {
            ShowAiResult(false, ex.Message);
            _logger.Warn($"Model listing failed: {ex.Code} {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            ShowAiResult(false, "The model request timed out after 35 seconds.");
        }
        catch (Exception ex)
        {
            ShowAiResult(false, "Model listing failed: " + ex.Message);
            _logger.Warn("Model listing failed.", ex);
        }
        finally
        {
            SetAiBusy(false);
        }
    }

    private async Task TestConnectionAsync()
    {
        if (_aiBusy)
        {
            return;
        }

        SetAiBusy(true, "Testing connection...");
        try
        {
            if (!_aiEnabled.Checked)
            {
                ShowAiResult(false, "AI text correction is disabled. Enable it to test the provider.");
                return;
            }

            if (!await EnsureApiKeyAvailableAsync().ConfigureAwait(true))
            {
                return;
            }

            await PersistAsync(registerHotkey: false).ConfigureAwait(true);

            var descriptor = _enhancerFactory.Catalog.Get(SelectedProviderId);
            ShowAiResult(true, $"Testing {descriptor.DisplayName}...");

            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var enhancer = await _enhancerFactory.CreateAsync(BuildAiSettings(), cancellation.Token).ConfigureAwait(true);
            if (enhancer is null)
            {
                ShowAiResult(false, "AI is enabled but the provider could not be created. Check the provider, base URL and key.");
                return;
            }

            var result = await enhancer.ValidateConnectionAsync(cancellation.Token).ConfigureAwait(true);
            var elapsed = result.Elapsed > TimeSpan.Zero ? $" ({result.Elapsed.TotalSeconds:0.0} s)" : string.Empty;
            ShowAiResult(result.Success, result.Message + elapsed);

            if (result.Models is { Count: > 0 })
            {
                var current = _model.Text;
                _model.Items.Clear();
                foreach (var model in result.Models)
                {
                    _model.Items.Add(model.Id);
                }

                if (!string.IsNullOrWhiteSpace(current))
                {
                    _model.Text = current;
                }
            }

            _logger.Info($"Connection test for {descriptor.ProviderId}: success={result.Success}.");
        }
        catch (EnhancementException ex)
        {
            ShowAiResult(false, ex.Message);
            _logger.Warn($"Connection test failed: {ex.Code} {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            ShowAiResult(false, "The connection test timed out after 40 seconds.");
        }
        catch (Exception ex)
        {
            ShowAiResult(false, "Connection test failed: " + ex.Message);
            _logger.Warn("Connection test failed.", ex);
        }
        finally
        {
            SetAiBusy(false);
        }
    }

    private async Task SendTestCorrectionAsync()
    {
        if (_aiBusy)
        {
            return;
        }

        var confirmation = MessageBox.Show(
            this,
            "This sends ONE short sample sentence (\"Hola, esto es una prueba de VoiceFlow.\") to the selected provider. " +
            "It may consume a small amount of your subscription or credits, and the sample will be subject to that provider's terms. " +
            "It contains no personal data. Continue?",
            "VoiceFlow — test correction",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        SetAiBusy(true, "Sending one test correction...");
        try
        {
            if (!_aiEnabled.Checked)
            {
                ShowAiResult(false, "Enable AI text correction first.");
                return;
            }

            if (!await EnsureApiKeyAvailableAsync().ConfigureAwait(true))
            {
                return;
            }

            await PersistAsync(registerHotkey: false).ConfigureAwait(true);

            var descriptor = _enhancerFactory.Catalog.Get(SelectedProviderId);
            var profile = TextEnhancementProfiles.Get(((ProfileItem)_profile.SelectedItem!).Id);
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(45));

            var enhancer = await _enhancerFactory.CreateAsync(BuildAiSettings(), cancellation.Token).ConfigureAwait(true);
            if (enhancer is null)
            {
                ShowAiResult(false, "AI is enabled but the provider could not be created. Check the provider, base URL and key.");
                return;
            }

            ShowAiResult(true, $"Sending one correction through {descriptor.DisplayName}...");
            var result = await enhancer.EnhanceAsync(
                PromptComposer.Create("Hola, esto es una prueba de VoiceFlow.", profile, 256, 0, SpeechLanguage.FromTag(_settingsService.Current.Speech.Language), _settingsService.Current.Ai.Vocabulary),
                cancellation.Token).ConfigureAwait(true);

            ShowAiResult(
                true,
                $"Correction OK in {result.Elapsed.TotalSeconds:0.0} s with {result.ModelId}: \"{result.Text}\"");
            _logger.Info($"Test correction via {descriptor.ProviderId} succeeded in {result.Elapsed.TotalMilliseconds:0} ms.");
        }
        catch (EnhancementException ex)
        {
            ShowAiResult(false, ex.Message);
            _logger.Warn($"Test correction failed: {ex.Code} {ex.Message}");
        }
        catch (OperationCanceledException)
        {
            ShowAiResult(false, "The test correction timed out after 45 seconds.");
        }
        catch (Exception ex)
        {
            ShowAiResult(false, "Test correction failed: " + ex.Message);
            _logger.Warn("Test correction failed.", ex);
        }
        finally
        {
            SetAiBusy(false);
        }
    }

    private void SetAiBusy(bool busy, string? status = null)
    {
        _aiBusy = busy;
        _refreshModels.Enabled = !busy;
        _testButton.Enabled = !busy;
        _testCorrectionButton.Enabled = !busy;
        _testButton.Text = busy ? "Working..." : "Test connection";
        if (!string.IsNullOrWhiteSpace(status))
        {
            _saveStatus.Text = status;
            _saveStatus.ForeColor = Theme.TextSecondary;
            _saveStatus.Refresh();
        }
    }

    private void ShowAiResult(bool success, string message)
    {
        _testResult.Text = message;
        _testResult.ForeColor = success ? Theme.Success : Theme.Danger;
        _testResult.BackColor = success ? Theme.SuccessSoft : Theme.DangerSoft;
        _saveStatus.Text = message;
        _saveStatus.ForeColor = _testResult.ForeColor;

        // Keep the user on the result: the banner is at the top of the AI page and the footer is always visible.
        if (_aiPage is not null)
        {
            _aiPage.AutoScrollPosition = new Point(0, 0);
        }

        _testResult.Refresh();
        _saveStatus.Refresh();
        _logger.Info("AI settings: " + message);
    }

    private AiSettings BuildAiSettings()
    {
        var descriptor = _enhancerFactory.Catalog.Get(SelectedProviderId);
        return new AiSettings
        {
            Enabled = _aiEnabled.Checked,
            ProfileId = ((ProfileItem)_profile.SelectedItem!).Id,
            MaxInputCharacters = (int)_maxChars.Value,
            MaxOutputTokens = 1024,
            Temperature = 0,
            Vocabulary = _vocabulary.Text
                .Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            AppProfiles = GetAppProfileRules(),
            Provider = new ProviderConfig
            {
                ProviderId = descriptor.ProviderId,
                DisplayName = descriptor.DisplayName,
                ApiBaseUrl = _baseUrl.Text.Trim(),
                ModelId = _model.Text.Trim(),
                CredentialReference = ProviderIds.CredentialTarget(descriptor.ProviderId),
                Enabled = true,
                RequestTimeoutSeconds = (int)_timeout.Value,
                HasConfirmedUsageTerms = _goConfirm.Checked,
            },
        };
    }

    private void AddAppRuleFromInputs()
    {
        var process = AppProfileResolver.NormalizeProcess(_appProcess.Text);
        if (process.Length == 0)
        {
            _saveStatus.Text = "Type a process name before adding a rule.";
            _saveStatus.ForeColor = Theme.Danger;
            return;
        }

        if (_appProfile.SelectedItem is not ProfileItem profile)
        {
            return;
        }

        var existing = FindAppRule(process);
        if (existing is null && _appRules.Items.Count >= SettingsDefaults.MaxAppProfileRules)
        {
            _saveStatus.Text = $"At most {SettingsDefaults.MaxAppProfileRules} application rules are allowed.";
            _saveStatus.ForeColor = Theme.Danger;
            return;
        }

        AddAppRule(process, profile.Id);
        _appProcess.Clear();
        _saveStatus.Text = existing is null
            ? "Application rule added."
            : "Application rule updated.";
        _saveStatus.ForeColor = Theme.Success;
    }

    private bool AddAppRule(string process, string profileId)
    {
        var normalizedProcess = AppProfileResolver.NormalizeProcess(process);
        if (normalizedProcess.Length == 0)
        {
            return false;
        }

        var profile = TextEnhancementProfiles.Get(profileId);
        var existing = FindAppRule(normalizedProcess);
        if (existing is not null)
        {
            existing.SubItems[1].Text = profile.Name;
            existing.Tag = new AppProfileRule(normalizedProcess, profile.Id);
            return true;
        }

        if (_appRules.Items.Count >= SettingsDefaults.MaxAppProfileRules)
        {
            return false;
        }

        var item = new ListViewItem(normalizedProcess);
        item.SubItems.Add(profile.Name);
        item.Tag = new AppProfileRule(normalizedProcess, profile.Id);
        _appRules.Items.Add(item);
        return true;
    }

    private ListViewItem? FindAppRule(string normalizedProcess)
    {
        foreach (ListViewItem item in _appRules.Items)
        {
            if (item.Tag is AppProfileRule rule
                && string.Equals(rule.Process, normalizedProcess, StringComparison.OrdinalIgnoreCase))
            {
                return item;
            }
        }

        return null;
    }

    private void RemoveSelectedAppRules()
    {
        if (_appRules.SelectedItems.Count == 0)
        {
            return;
        }

        foreach (ListViewItem item in _appRules.SelectedItems.Cast<ListViewItem>().ToArray())
        {
            _appRules.Items.Remove(item);
        }

        _saveStatus.Text = "Application rule removed.";
        _saveStatus.ForeColor = Theme.TextSecondary;
    }

    private void ApplyAppProfilePreset(string[] processes, string profileId)
    {
        var added = processes.Count(process => AddAppRule(process, profileId));
        var profile = TextEnhancementProfiles.Get(profileId);
        _saveStatus.Text = added == 0
            ? $"No rules were added; the limit is {SettingsDefaults.MaxAppProfileRules}."
            : $"Added or updated {added} {profile.Name} rules. Save to apply them.";
        _saveStatus.ForeColor = added == 0 ? Theme.Danger : Theme.Success;
    }

    private List<AppProfileRule> GetAppProfileRules()
    {
        var rules = new List<AppProfileRule>(_appRules.Items.Count);
        foreach (ListViewItem item in _appRules.Items)
        {
            if (item.Tag is AppProfileRule rule)
            {
                rules.Add(new AppProfileRule(rule.Process, rule.ProfileId));
            }
        }

        return rules;
    }

    private async Task SaveAsync(bool registerHotkey)
    {
        await PersistAsync(registerHotkey).ConfigureAwait(true);
    }

    private async Task PersistAsync(bool registerHotkey)
    {
        var gesture = _hotkeyEditor.Gesture;
        if (!gesture.IsValid)
        {
            MessageBox.Show(
                this,
                "Choose at least one modifier (Ctrl, Alt, Shift or Win) and a key for the global shortcut.",
                "VoiceFlow",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        if (registerHotkey)
        {
            // Saving with Enter can happen while the recorder still has focus; restore the active
            // shortcut before the availability check and the final registration.
            ResumeHotkeyAfterRecording();
            var availability = _hotkey.CheckAvailability(gesture);
            if (!availability.Success)
            {
                _hotkeyEditor.SetStatus(availability.Message, false);
                MessageBox.Show(
                    this,
                    availability.Message + "\n\nChoose a different combination.",
                    "VoiceFlow: shortcut unavailable",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }
        }

        try
        {
            var updated = _settingsService.Current.Clone();
            updated.General.Hotkey = HotkeyFormat.Format(gesture);
            updated.General.StartMinimized = _startMinimized.Checked;
            updated.General.ShowFloatingIndicator = _showIndicator.Checked;
            updated.General.AutoInsert = _autoInsert.Checked;
            updated.General.RestoreClipboard = _restoreClipboard.Checked;
            updated.General.CopyOnFailure = _copyOnFailure.Checked;
            updated.General.EnableDiagnosticLogging = _diagnosticLogging.Checked;
            updated.General.SaveTranscripts = _saveTranscripts.Checked;
            updated.General.SaveLastAudio = _saveLastAudio.Checked;
            updated.General.VoiceCommandsEnabled = _voiceCommands.Checked;
            updated.General.InsertionMode = ((ModeItem)_insertionMode.SelectedItem!).Mode;
            updated.General.HotkeyMode = ((HotkeyModeItem)_hotkeyMode.SelectedItem!).Mode;
            updated.General.DoubleTapWindowMs = (int)_doubleTapWindow.Value;
            updated.General.MinimumHoldMs = (int)_minimumHold.Value;

            updated.Speech.Language = ((LanguageItem)_language.SelectedItem!).Language.Tag;
            updated.Speech.LanguageMode = ((LanguageModeItem)_languageMode.SelectedItem!).Mode;
            updated.Speech.Engine = SpeechEngineKind.WhisperLocal;

            var ai = BuildAiSettings();
            updated.Ai = ai;

            var previousHotkey = registerHotkey ? _hotkey.RegisteredGesture : null;
            await _settingsService.SaveAsync(updated).ConfigureAwait(true);

            if (registerHotkey)
            {
                var registration = _hotkey.Register(gesture);
                if (!registration.Success)
                {
                    if (previousHotkey is not null)
                    {
                        _hotkey.Register(previousHotkey.Value);
                        updated.General.Hotkey = HotkeyFormat.Format(previousHotkey.Value);
                        await _settingsService.SaveAsync(updated).ConfigureAwait(true);
                    }

                    _hotkeyEditor.SetStatus(registration.Message, false);
                    MessageBox.Show(
                        this,
                        registration.Message + "\n\nYour previous shortcut is still active. Choose a different combination.",
                        "VoiceFlow: shortcut unavailable",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Warning);
                    _saveStatus.Text = "Saved, but the new shortcut could not be registered.";
                }
                else
                {
                    _hotkeyEditor.SetStatus(
                        $"{HotkeyFormat.Format(gesture)} is the active shortcut.",
                        true);
                    _saveStatus.Text = "Saved. Shortcut active.";
                }
            }
            else
            {
                _saveStatus.Text = "Saved.";
            }

            _logger.Info("Settings updated from the settings window.");
            UpdateDiagnosticsReport();
            _onApplied();
        }
        catch (Exception ex)
        {
            _logger.Error("Saving settings failed.", ex);
            MessageBox.Show(this, "Settings could not be saved: " + ex.Message, "VoiceFlow", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void UpdateProfileHint()
    {
        if (_profile.SelectedItem is ProfileItem item)
        {
            _profileHint.Text = item.Profile.Description;
        }
    }

    private void UpdateHotkeyAvailability()
    {
        var gesture = _hotkeyEditor.Gesture;
        if (!gesture.IsValid)
        {
            _hotkeyEditor.SetStatus(
                "Add at least one modifier (Ctrl, Alt, Shift or Win) and a key.",
                false);
            return;
        }

        try
        {
            var availability = _hotkey.CheckAvailability(gesture);
            _hotkeyEditor.SetStatus(availability.Message, availability.Success);
        }
        catch (Exception ex)
        {
            _logger.Warn("Checking shortcut availability failed.", ex);
            _hotkeyEditor.SetStatus("The shortcut could not be checked. Try again.", false);
        }
    }

    /// <summary>
    /// The active global shortcut would otherwise swallow its own key combination while the user is
    /// trying to record it. Pause it only while the recorder has focus and restore it on leave.
    /// </summary>
    private void SuspendHotkeyWhileRecording()
    {
        if (_suspendedHotkey is not null)
        {
            return;
        }

        var active = _hotkey.RegisteredGesture;
        if (active is null)
        {
            return;
        }

        _suspendedHotkey = active;
        _hotkey.Unregister();
        _hotkeyEditor.SetStatus(
            "Press the shortcut you want. The current shortcut is paused while recording.",
            true);
    }

    private void ResumeHotkeyAfterRecording()
    {
        if (_suspendedHotkey is not { } previous)
        {
            return;
        }

        _suspendedHotkey = null;
        var result = _hotkey.Register(previous);
        if (!result.Success)
        {
            _logger.Warn("The previous shortcut could not be restored: " + result.Message);
            _hotkeyEditor.SetStatus(result.Message, false);
            return;
        }

        UpdateHotkeyAvailability();
    }

    private void UpdateModelStatus()
    {
        var model = WhisperModelLocator.FindModel();
        if (model is null)
        {
            _modelStatus.ForeColor = Theme.Warning;
            _modelStatus.Text = "No Whisper model installed. VoiceFlow cannot transcribe until you download it.";
            _downloadModel.Text = "Download Whisper model (181 MB)";
            return;
        }

        var size = new FileInfo(model).Length / (1024 * 1024);
        _modelStatus.ForeColor = Theme.Success;
        _modelStatus.Text = $"Installed: {Path.GetFileName(model)} ({size} MB). It runs entirely on this machine; audio never leaves it.";
        _downloadModel.Text = "Re-download model";
    }

    private async Task DownloadModelAsync()
    {
        if (_downloadingModel)
        {
            return;
        }

        var confirmation = MessageBox.Show(
            this,
            "Download the Whisper model (about 181 MB) from huggingface.co?\n\n" +
            "It is a one-time model download. Your audio is still processed only on this machine.",
            "VoiceFlow — download model",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Question);

        if (confirmation != DialogResult.Yes)
        {
            return;
        }

        _downloadingModel = true;
        _downloadModel.Enabled = false;
        _modelProgress.Visible = true;
        _modelProgress.Value = 0;
        _modelStatus.ForeColor = Theme.TextSecondary;

        try
        {
            var progress = new Progress<double>(value =>
            {
                var percent = (int)Math.Clamp(value * 100, 0, 100);
                _modelProgress.Value = percent;
                _modelStatus.Text = $"Downloading Whisper model... {percent}%";
            });

            var path = await WhisperModelInstaller.DownloadAsync(progress).ConfigureAwait(true);
            _logger.Info("Whisper model installed at " + path);
            UpdateModelStatus();
            _saveStatus.Text = "Whisper model installed.";
            await RefreshSpeechStatusAsync().ConfigureAwait(true);

            MessageBox.Show(
                this,
                "Whisper model installed. You can dictate now.",
                "VoiceFlow",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (Exception ex)
        {
            _logger.Error("Whisper model download failed.", ex);
            _modelStatus.ForeColor = Theme.Danger;
            _modelStatus.Text = "Download failed: " + ex.Message;
            MessageBox.Show(
                this,
                "The model could not be downloaded:\n\n" + ex.Message,
                "VoiceFlow",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
        finally
        {
            _downloadingModel = false;
            _downloadModel.Enabled = true;
            _modelProgress.Visible = false;
        }
    }

    private async Task RefreshSpeechStatusAsync()
    {
        _speechStatus.Text = "Checking installed speech engines...";
        try
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            _availability = await _speechFactory.GetAvailabilityAsync(cancellation.Token).ConfigureAwait(true);
            _speechStatus.Text = DescribeAvailability(_availability);
            UpdateDiagnosticsReport();
        }
        catch (Exception ex)
        {
            _speechStatus.Text = "Could not check speech engines: " + ex.Message;
        }
    }

    private static string DescribeAvailability(SpeechAvailabilityReport report)
    {
        var lines = new List<string>();
        foreach (var engine in report.Engines)
        {
            var state = engine.Available ? "available" : "unavailable";
            var languages = engine.Languages.Count == 0 ? "no languages" : string.Join(", ", engine.Languages);
            lines.Add($"{engine.DisplayName}: {state} ({languages}). {engine.Detail}");
        }

        lines.Add("Microphone: " + report.MicrophoneDetail);
        return string.Join(Environment.NewLine, lines);
    }

    private void UpdateDiagnosticsReport()
    {
        var settings = _settingsService.Current;
        var descriptor = _enhancerFactory.Catalog.Get(settings.Ai.Provider.ProviderId);
        var keyState = "not checked";
        try
        {
            keyState = !descriptor.RequiresApiKey
                ? "not required"
                : _credentials.Exists(ProviderIds.CredentialTarget(descriptor.ProviderId)) ? "stored" : "not stored";
        }
        catch
        {
            keyState = "unknown";
        }

        var report = string.Join(Environment.NewLine, new[]
        {
            $"VoiceFlow {typeof(SettingsForm).Assembly.GetName().Version}",
            $"OS: {RuntimeInformation.OSDescription} ({Environment.OSVersion.Version})",
            $"Runtime: {RuntimeInformation.FrameworkDescription}",
            $"Package identity: {PackageIdentity()}",
            $"Executable: {Environment.ProcessPath}",
            $"Settings file: {VoiceFlow.Windows.AppPaths.SettingsFile}",
            $"Log folder: {VoiceFlow.Windows.AppPaths.LogDirectory}",
            $"Last audio: {(settings.General.SaveLastAudio ? VoiceFlow.Windows.AppPaths.LastAudioFile : "disabled")}",
            string.Empty,
            $"Hotkey: {settings.General.Hotkey} (registered: {_hotkey.IsRegistered})",
            $"Shortcut behaviour: {settings.General.HotkeyMode} (double tap {settings.General.DoubleTapWindowMs} ms, minimum hold {settings.General.MinimumHoldMs} ms)"
                + (_hotkey is GlobalHotkeyHook hook && hook.UsingRegisterHotKeyFallback
                    ? " — keyboard hook unavailable, Toggle fallback active"
                    : string.Empty),
            $"Insertion: {settings.General.InsertionMode}, restore clipboard: {settings.General.RestoreClipboard}, auto insert: {settings.General.AutoInsert}",
            $"Speech: Whisper local, language {settings.Speech.Language}, handling {SpeechVocabulary.ModeName(settings.Speech.LanguageMode)}",
            $"Whisper model: {WhisperModelLocator.FindModel() ?? "not installed"}",
            DescribeAvailability(_availability),
            string.Empty,
            $"AI enabled: {settings.Ai.Enabled}",
            $"Provider: {descriptor.DisplayName} ({descriptor.ProviderId})",
            $"Model: {(string.IsNullOrWhiteSpace(settings.Ai.Provider.ModelId) ? "(none)" : settings.Ai.Provider.ModelId)}",
            $"Base URL: {settings.Ai.Provider.ApiBaseUrl}",
            $"API key: {keyState}",
            $"Profile: {settings.Ai.ProfileId}, timeout: {settings.Ai.Provider.RequestTimeoutSeconds}s, max input: {settings.Ai.MaxInputCharacters} characters",
            $"Provider permitted for VoiceFlow: {descriptor.PermittedForVoiceFlow}",
        });

        _diagnostics.Text = report;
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

    private void CopyDiagnosticsReport()
    {
        try
        {
            Clipboard.SetText(_diagnostics.Text);
            _saveStatus.Text = "Diagnostics report copied to the clipboard.";
        }
        catch (Exception ex)
        {
            _logger.Warn("Copying the diagnostics report failed.", ex);
            _saveStatus.Text = "The report could not be copied.";
        }
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => OnSettingsChanged(sender, settings));
            return;
        }

        UpdateDiagnosticsReport();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        ResumeHotkeyAfterRecording();
        _settingsService.Changed -= OnSettingsChanged;
        Icon?.Dispose();
        base.OnFormClosed(e);
    }

    private static void OpenSettingsUri(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch
        {
            // The Settings app may be unavailable on managed machines.
        }
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch
        {
            // Opening folders is best effort.
        }
    }

    private static void OpenFileOrFolder(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                return;
            }
        }
        catch
        {
            // Fall through to the folder.
        }

        OpenFolder(VoiceFlow.Windows.AppPaths.LogDirectory);
    }

}

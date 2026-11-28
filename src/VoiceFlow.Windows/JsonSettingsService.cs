using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using VoiceFlow.Core.Abstractions;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Settings;

namespace VoiceFlow.Windows;

public static class AppPaths
{
    public static string RootDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "VoiceFlow");

    public static string SettingsFile => Path.Combine(RootDirectory, "settings.json");

    public static string LogDirectory => Path.Combine(RootDirectory, "logs");

    public static string LogFile => Path.Combine(LogDirectory, "voiceflow.log");

    /// <summary>Local folder for the single kept recording; audio never leaves this machine.</summary>
    public static string AudioDirectory => Path.Combine(RootDirectory, "audio");

    public static string LastAudioFile => Path.Combine(AudioDirectory, "last-dictation.wav");

    public static void EnsureCreated()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}

/// <summary>JSON settings with atomic writes. Never contains credentials.</summary>
public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly VoiceFlow.Core.Diagnostics.IAppLogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AppSettings _current = SettingsDefaults.Create();

    public JsonSettingsService(string? path = null, VoiceFlow.Core.Diagnostics.IAppLogger? logger = null)
    {
        _path = path ?? AppPaths.SettingsFile;
        _logger = logger ?? VoiceFlow.Core.Diagnostics.NullAppLogger.Instance;
    }

    public AppSettings Current => _current;

    public event EventHandler<AppSettings>? Changed;

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path))
            {
                _current = SettingsDefaults.Create();
                return _current;
            }

            try
            {
                var json = await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, SerializerOptions) ?? SettingsDefaults.Create();
                SettingsDefaults.Normalize(loaded);
                _current = loaded;
                Changed?.Invoke(this, _current);
                return loaded;
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                _logger.Error("Could not load settings; defaults are in effect for this run.", ex);
                _current = SettingsDefaults.Create();
                return _current;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        SettingsDefaults.Normalize(settings);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(settings, SerializerOptions);
            var temporary = _path + ".tmp";
            await File.WriteAllTextAsync(temporary, json, new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, _path, overwrite: true);

            _current = settings;
            _logger.Info("Settings saved.");
            Changed?.Invoke(this, settings);
        }
        finally
        {
            _gate.Release();
        }
    }
}

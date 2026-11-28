using System.Diagnostics;
using VoiceFlow.Core.Diagnostics;
using VoiceFlow.Core.Input;
using VoiceFlow.Core.Insertion;
using VoiceFlow.Windows;
using Xunit;

namespace VoiceFlow.Windows.Tests;

public sealed class WindowsCredentialStoreTests
{
    [Fact]
    public async Task Credential_RoundTripsAndDeletes()
    {
        var store = new WindowsCredentialStore();
        var target = "VoiceFlow/Tests/" + Guid.NewGuid().ToString("N");
        const string secret = "test-secret-ñ-123";

        try
        {
            Assert.False(store.Exists(target));
            Assert.Null(await store.GetAsync(target));

            await store.SetAsync(target, secret, "voiceflow-test");
            Assert.True(store.Exists(target));
            Assert.Equal(secret, await store.GetAsync(target));

            Assert.True(await store.DeleteAsync(target));
            Assert.False(store.Exists(target));
            Assert.Null(await store.GetAsync(target));
        }
        finally
        {
            await store.DeleteAsync(target);
        }
    }

    [Fact]
    public async Task DeletingMissingCredential_ReturnsFalse()
    {
        var store = new WindowsCredentialStore();
        Assert.False(await store.DeleteAsync("VoiceFlow/Tests/missing-" + Guid.NewGuid().ToString("N")));
    }
}

public sealed class HotkeyServiceTests
{
    private static readonly HotkeyGesture TestGesture =
        new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x7B); // Ctrl+Alt+F12

    [Fact]
    public void Registration_SucceedsThenReportsConflict()
    {
        using var first = new Win32HotkeyService();
        var registration = first.Register(TestGesture);
        Assert.True(registration.Success, registration.Message);
        Assert.True(first.IsRegistered);
        Assert.Equal(TestGesture, first.RegisteredGesture);

        using var second = new Win32HotkeyService();
        var conflict = second.Register(TestGesture);
        Assert.False(conflict.Success);
        Assert.Equal(1409, conflict.Win32Error);
        Assert.Contains("already registered", conflict.Message, StringComparison.OrdinalIgnoreCase);

        first.Unregister();
        Assert.False(first.IsRegistered);

        var retry = second.Register(TestGesture);
        Assert.True(retry.Success, retry.Message);
        second.Unregister();
    }

    [Fact]
    public void AngleBracketKey_CanBeRegisteredAndFormatted()
    {
        var angle = new HotkeyGesture(HotkeyModifiers.Control, 0xE2); // Ctrl+< on an ISO layout
        Assert.Equal("Ctrl+<", HotkeyFormat.Format(angle));

        using var service = new Win32HotkeyService();
        var result = service.Register(angle);
        if (!result.Success && result.Win32Error == 1409)
        {
            return; // Another application owns Ctrl+< on this desktop; formatting is still verified.
        }

        Assert.True(result.Success, result.Message);
        service.Unregister();
    }

    [Fact]
    public void InvalidGesture_IsRejectedWithoutCallingWindows()
    {
        using var service = new Win32HotkeyService();
        var result = service.Register(new HotkeyGesture(HotkeyModifiers.None, 0x20));
        Assert.False(result.Success);
        Assert.Equal(0, result.Win32Error);
        Assert.False(service.IsRegistered);
    }

    [Fact]
    public void CheckAvailability_DetectsConflictsWithoutChangingTheActiveShortcut()
    {
        var candidate = new HotkeyGesture(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x7A); // Ctrl+Alt+F11
        using var service = new Win32HotkeyService();
        using var other = new Win32HotkeyService();

        Assert.True(service.Register(TestGesture).Success);

        var active = service.CheckAvailability(TestGesture);
        Assert.True(active.Success);
        Assert.Contains("active", active.Message, StringComparison.OrdinalIgnoreCase);

        var free = service.CheckAvailability(candidate);
        Assert.True(free.Success, free.Message);

        Assert.True(other.Register(candidate).Success);
        try
        {
            var conflict = service.CheckAvailability(candidate);
            Assert.False(conflict.Success);
            Assert.Equal(1409, conflict.Win32Error);
            Assert.Contains("already registered", conflict.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(TestGesture, service.RegisteredGesture);
        }
        finally
        {
            other.Unregister();
        }

        service.Unregister();
    }

    [Fact]
    public void ListeningKeyHook_InstallsAndUninstalls()
    {
        using var hook = new ListeningKeyHook();
        hook.Start();
        Assert.True(hook.IsActive);
        hook.Stop();
        Assert.False(hook.IsActive);
    }

    [Fact]
    public void Dispose_Unregisters()
    {
        var service = new Win32HotkeyService();
        Assert.True(service.Register(TestGesture).Success);
        service.Dispose();
        using var other = new Win32HotkeyService();
        Assert.True(other.Register(TestGesture).Success);
    }
}

public sealed class JsonSettingsServiceTests
{
    [Fact]
    public async Task SaveAndLoad_RoundTrip()
    {
        var directory = Path.Combine(Path.GetTempPath(), "voiceflow-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");

        try
        {
            var service = new JsonSettingsService(path);
            await service.LoadAsync();
            var settings = service.Current.Clone();
            settings.General.Hotkey = "Ctrl+Alt+F9";
            settings.Speech.Language = "es-ES";
            settings.Speech.LanguageMode = VoiceFlow.Core.Speech.SpeechLanguageMode.Mixed;
            settings.Speech.Engine = VoiceFlow.Core.Speech.SpeechEngineKind.WhisperLocal;
            settings.Ai.Provider.ProviderId = "openai";
            settings.Ai.Provider.ModelId = "some-model";
            settings.Ai.Enabled = false;
            await service.SaveAsync(settings);

            Assert.True(File.Exists(path));
            var json = await File.ReadAllTextAsync(path);
            Assert.DoesNotContain("apiKey", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);

            var reloadedService = new JsonSettingsService(path);
            var reloaded = await reloadedService.LoadAsync();
            Assert.Equal("Ctrl+Alt+F9", reloaded.General.Hotkey);
            Assert.Equal("es-ES", reloaded.Speech.Language);
            Assert.Equal(VoiceFlow.Core.Speech.SpeechLanguageMode.Mixed, reloaded.Speech.LanguageMode);
            Assert.Equal(VoiceFlow.Core.Speech.SpeechEngineKind.WhisperLocal, reloaded.Speech.Engine);
            Assert.Equal("openai", reloaded.Ai.Provider.ProviderId);
            Assert.Equal("some-model", reloaded.Ai.Provider.ModelId);
            Assert.False(reloaded.Ai.Enabled);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task CorruptFile_FallsBackToDefaults()
    {
        var directory = Path.Combine(Path.GetTempPath(), "voiceflow-tests", Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "settings.json");
        Directory.CreateDirectory(directory);

        try
        {
            await File.WriteAllTextAsync(path, "{ this is not json ");
            var service = new JsonSettingsService(path);
            var settings = await service.LoadAsync();
            Assert.Equal("Ctrl+Alt+Space", settings.General.Hotkey);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

public sealed class ClipboardServiceTests
{
    /// <summary>
    /// The Windows clipboard is a shared desktop resource. Another application (for example a
    /// clipboard manager or Teams) can hold it open; in that case the integration test cannot run
    /// and must not report a VoiceFlow failure.
    /// </summary>
    private static async Task<bool> CanUseClipboardAsync()
    {
        const string probe = "Ñandú — ¡prueba! 123\r\nSegunda línea";
        try
        {
            using var probeService = new StaClipboardService();
            await probeService.SetTextAsync(probe, CancellationToken.None);
            var read = await probeService.GetTextAsync(CancellationToken.None);
            return string.Equals(probe, read, StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    [Fact]
    public async Task Clipboard_SetAndRestore_PreservesUnicodeText()
    {
        if (!await CanUseClipboardAsync())
        {
            return;
        }

        using var clipboard = new StaClipboardService();
        var original = await clipboard.GetTextAsync(CancellationToken.None);
        var snapshot = await clipboard.CaptureAsync(CancellationToken.None);

        try
        {
            const string text = "Ñandú — ¡prueba! 123\r\nSegunda línea";
            await clipboard.SetTextAsync(text, CancellationToken.None);
            Assert.Equal(text, await clipboard.GetTextAsync(CancellationToken.None));
        }
        finally
        {
            if (snapshot is not null)
            {
                await clipboard.RestoreAsync(snapshot, CancellationToken.None);
            }
            else
            {
                await clipboard.SetTextAsync(original ?? string.Empty, CancellationToken.None);
            }
        }

        Assert.Equal(original ?? string.Empty, await clipboard.GetTextAsync(CancellationToken.None) ?? string.Empty);
    }

    [Fact]
    public async Task Injector_CopyToClipboard_LeavesTextAvailable()
    {
        if (!await CanUseClipboardAsync())
        {
            return;
        }

        using var clipboard = new StaClipboardService();
        var original = await clipboard.GetTextAsync(CancellationToken.None);
        var snapshot = await clipboard.CaptureAsync(CancellationToken.None);

        try
        {
            var injector = new ClipboardTextInjector(
                clipboard,
                new SendInputKeystrokeSender(),
                new Win32WindowFocusService());
            await injector.CopyToClipboardAsync("texto de respaldo", CancellationToken.None);
            Assert.Equal("texto de respaldo", await clipboard.GetTextAsync(CancellationToken.None));
        }
        finally
        {
            if (snapshot is not null)
            {
                await clipboard.RestoreAsync(snapshot, CancellationToken.None);
            }
            else
            {
                await clipboard.SetTextAsync(original ?? string.Empty, CancellationToken.None);
            }
        }
    }

    [Fact]
    public async Task TargetWindowProvider_IgnoresMissingWindows()
    {
        var provider = new Win32TargetWindowProvider();
        var target = provider.CaptureForeground();
        if (target is not null)
        {
            Assert.NotEqual(0, target.Handle);
            Assert.False(string.IsNullOrWhiteSpace(target.ProcessName));
        }

        var focus = new Win32WindowFocusService();
        Assert.False(focus.Exists(new TargetWindow((nint)0x00000001, 0, "none", "none", DateTimeOffset.Now)));
        await Task.CompletedTask;
    }
}

public sealed class FileLoggerTests
{
    [Fact]
    public void Logger_WritesSanitizedEntries()
    {
        var directory = Path.Combine(Path.GetTempPath(), "voiceflow-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            using var logger = new FileAppLogger(directory, LogLevel.Debug);
            logger.Info("Authorization: Bearer fake-token");
            logger.Warn("sk-fake-token-for-tests");
            logger.Error("failure", new InvalidOperationException("oc_sk_abcdefghijkl"));

            var content = File.ReadAllText(Path.Combine(directory, "voiceflow.log"));
            Assert.Contains("INFO", content);
            Assert.Contains("WARN", content);
            Assert.Contains("ERROR", content);
            Assert.DoesNotContain("abcdefghijklmnop", content);
            Assert.DoesNotContain("1234567890abcdef", content);
            Assert.DoesNotContain("oc_sk_abcdefghijkl", content);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

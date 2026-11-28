using VoiceFlow.Core.Input;
using VoiceFlow.Core.Settings;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class HotkeySettingsTests
{
    [Fact]
    public void Defaults_AreToggleWithDocumentedTimings()
    {
        var settings = SettingsDefaults.Create();

        Assert.Equal(HotkeyMode.Toggle, settings.General.HotkeyMode);
        Assert.Equal(400, settings.General.DoubleTapWindowMs);
        Assert.Equal(150, settings.General.MinimumHoldMs);
        Assert.False(settings.General.VoiceCommandsEnabled);
    }

    [Fact]
    public void Normalize_KeepsTheVoiceCommandsSwitch()
    {
        var settings = SettingsDefaults.Create();
        settings.General.VoiceCommandsEnabled = true;

        SettingsDefaults.Normalize(settings);

        Assert.True(settings.General.VoiceCommandsEnabled);
        Assert.True(settings.Clone().General.VoiceCommandsEnabled);
    }

    [Fact]
    public void Normalize_ClampsTheDoubleTapWindowTo200Through600()
    {
        var settings = SettingsDefaults.Create();
        settings.General.DoubleTapWindowMs = 50;
        SettingsDefaults.Normalize(settings);
        Assert.Equal(200, settings.General.DoubleTapWindowMs);

        settings.General.DoubleTapWindowMs = 5000;
        SettingsDefaults.Normalize(settings);
        Assert.Equal(600, settings.General.DoubleTapWindowMs);
    }

    [Fact]
    public void Normalize_ClampsTheMinimumHoldTo100Through400()
    {
        var settings = SettingsDefaults.Create();
        settings.General.MinimumHoldMs = 20;
        SettingsDefaults.Normalize(settings);
        Assert.Equal(100, settings.General.MinimumHoldMs);

        settings.General.MinimumHoldMs = 999;
        SettingsDefaults.Normalize(settings);
        Assert.Equal(400, settings.General.MinimumHoldMs);
    }

    [Fact]
    public void Normalize_RepairsAnUnknownHotkeyMode()
    {
        var settings = SettingsDefaults.Create();
        settings.General.HotkeyMode = (HotkeyMode)99;

        SettingsDefaults.Normalize(settings);

        Assert.Equal(HotkeyMode.Toggle, settings.General.HotkeyMode);
    }

    [Fact]
    public void Normalize_KeepsTheConfiguredMode()
    {
        var settings = SettingsDefaults.Create();
        settings.General.HotkeyMode = HotkeyMode.HoldOrDoubleTap;

        SettingsDefaults.Normalize(settings);

        Assert.Equal(HotkeyMode.HoldOrDoubleTap, settings.General.HotkeyMode);
    }

    [Fact]
    public void Normalize_NullSettingsDoesNotThrow()
    {
        SettingsDefaults.Normalize(null);
    }

    [Fact]
    public void Clone_CopiesTheShortcutBehaviourIndependently()
    {
        var settings = SettingsDefaults.Create();
        settings.General.HotkeyMode = HotkeyMode.Hold;
        settings.General.DoubleTapWindowMs = 550;
        settings.General.MinimumHoldMs = 250;

        var clone = settings.Clone();
        clone.General.DoubleTapWindowMs = 300;

        Assert.Equal(HotkeyMode.Hold, clone.General.HotkeyMode);
        Assert.Equal(250, clone.General.MinimumHoldMs);
        Assert.Equal(550, settings.General.DoubleTapWindowMs);
    }
}

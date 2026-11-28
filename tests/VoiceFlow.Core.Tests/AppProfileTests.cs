using VoiceFlow.Core.Ai;
using VoiceFlow.Core.Settings;
using Xunit;

namespace VoiceFlow.Core.Tests;

public sealed class AppProfileResolverTests
{
    private static readonly AppProfileRule[] Rules =
    [
        new("whatsapp.root", TextEnhancementProfiles.ClarityId),
        new("code", TextEnhancementProfiles.MinimalId),
    ];

    [Theory]
    [InlineData("whatsapp.root")]
    [InlineData("WhatsApp.Root")]
    [InlineData("WHATSAPP.ROOT")]
    [InlineData("WhatsApp.Root.exe")]
    [InlineData("  WhatsApp.Root.EXE  ")]
    public void ExactProcess_WithOrWithoutExeAndAnyCase_UsesTheRule(string processName)
    {
        var profile = AppProfileResolver.Resolve(
            processName,
            TextEnhancementProfiles.FaithfulId,
            Rules);

        Assert.Equal(TextEnhancementProfiles.ClarityId, profile);
    }

    [Fact]
    public void UnknownProcess_UsesTheGlobalProfile()
    {
        var profile = AppProfileResolver.Resolve(
            "notepad",
            TextEnhancementProfiles.FaithfulId,
            Rules);

        Assert.Equal(TextEnhancementProfiles.FaithfulId, profile);
    }

    [Fact]
    public void MissingProcessOrNoRules_UsesTheGlobalProfile()
    {
        Assert.Equal(
            TextEnhancementProfiles.ClarityId,
            AppProfileResolver.Resolve(null, TextEnhancementProfiles.ClarityId, Rules));
        Assert.Equal(
            TextEnhancementProfiles.ClarityId,
            AppProfileResolver.Resolve("   ", TextEnhancementProfiles.ClarityId, Rules));
        Assert.Equal(
            TextEnhancementProfiles.ClarityId,
            AppProfileResolver.Resolve("whatsapp.root", TextEnhancementProfiles.ClarityId, null));
        Assert.Equal(
            TextEnhancementProfiles.ClarityId,
            AppProfileResolver.Resolve("whatsapp.root", TextEnhancementProfiles.ClarityId, []));
    }

    [Fact]
    public void InvalidRuleProfile_FallsBackToAValidProfileInsteadOfBreakingDictation()
    {
        var rules = new[] { new AppProfileRule("whatsapp.root", "not-a-profile") };

        var profile = AppProfileResolver.Resolve(
            "whatsapp.root",
            TextEnhancementProfiles.FaithfulId,
            rules);

        Assert.Equal(TextEnhancementProfiles.StandardId, profile);
    }

    [Fact]
    public void NormalizeProcess_TrimsLowercasesAndRemovesOneExeSuffix()
    {
        Assert.Equal("whatsapp.root", AppProfileResolver.NormalizeProcess(" WhatsApp.Root.EXE "));
        Assert.Equal("code", AppProfileResolver.NormalizeProcess("Code"));
        Assert.Equal(string.Empty, AppProfileResolver.NormalizeProcess(".exe"));
        Assert.Equal(string.Empty, AppProfileResolver.NormalizeProcess(null));
    }
}

public sealed class AppProfileSettingsTests
{
    [Fact]
    public void Normalize_RepairsApplicationRules()
    {
        var settings = new AppSettings();
        settings.Ai.AppProfiles =
        [
            new(" WhatsApp.Root.EXE ", " CLARITY "),
            new("whatsapp.root", TextEnhancementProfiles.MinimalId),
            new("slack", TextEnhancementProfiles.SelectionEditId),
            new("   ", TextEnhancementProfiles.StandardId),
            new("Code.exe", " minimal "),
            new("cmd", "not-a-profile"),
        ];

        SettingsDefaults.Normalize(settings);

        Assert.Collection(
            settings.Ai.AppProfiles,
            rule =>
            {
                Assert.Equal("whatsapp.root", rule.Process);
                Assert.Equal(TextEnhancementProfiles.ClarityId, rule.ProfileId);
            },
            rule =>
            {
                Assert.Equal("code", rule.Process);
                Assert.Equal(TextEnhancementProfiles.MinimalId, rule.ProfileId);
            });
    }

    [Fact]
    public void Normalize_CapsApplicationRulesAtFifty()
    {
        var settings = new AppSettings();
        settings.Ai.AppProfiles = Enumerable.Range(0, 75)
            .Select(index => new AppProfileRule($" app{index}.exe ", TextEnhancementProfiles.ClarityId))
            .ToList();

        SettingsDefaults.Normalize(settings);

        Assert.Equal(SettingsDefaults.MaxAppProfileRules, settings.Ai.AppProfiles.Count);
        Assert.Equal("app0", settings.Ai.AppProfiles[0].Process);
        Assert.Equal("app49", settings.Ai.AppProfiles[^1].Process);
    }

    [Fact]
    public void Clone_DoesNotShareApplicationRuleObjects()
    {
        var settings = new AppSettings();
        settings.Ai.AppProfiles = [new("code.exe", TextEnhancementProfiles.MinimalId)];

        var clone = settings.Clone();
        clone.Ai.AppProfiles[0].ProfileId = TextEnhancementProfiles.ClarityId;

        Assert.Equal(TextEnhancementProfiles.MinimalId, settings.Ai.AppProfiles[0].ProfileId);
        Assert.Equal(TextEnhancementProfiles.ClarityId, clone.Ai.AppProfiles[0].ProfileId);
    }
}

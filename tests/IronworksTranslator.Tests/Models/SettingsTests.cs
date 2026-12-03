using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using IronworksTranslator.ViewModels.Pages;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils;
using System.IO;
using Wpf.Ui.Appearance;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace IronworksTranslator.Tests.Models;

public class SettingsTests
{
    [Fact]
    public void ComposeSettings_OldYamlDefaultsToCompactAndNewSettingsRoundTrip()
    {
        var deserializer = new DeserializerBuilder().Build();
        var settings = deserializer.Deserialize<TranslatorSettings>("client_language: Korean");
        Assert.False(settings.ComposeShowDetails);
        Assert.Equal(TranslationLanguageCode.Korean, settings.ComposeSourceLanguage);
        Assert.Equal(TranslationLanguageCode.Japanese, settings.ComposeTargetLanguage);
        settings.ComposeSourceLanguage = TranslationLanguageCode.English;
        settings.ComposeTargetLanguage = TranslationLanguageCode.French;
        settings.ComposeShowDetails = true;
        var restored = deserializer.Deserialize<TranslatorSettings>(new SerializerBuilder().Build().Serialize(settings));
        Assert.True(restored.ComposeShowDetails);
        Assert.Equal(TranslationLanguageCode.English, restored.ComposeSourceLanguage);
        Assert.Equal(TranslationLanguageCode.French, restored.ComposeTargetLanguage);
    }

    [Fact]
    public void CreateDefault_InitializesExpectedSettings()
    {
        var settings = IronworksSettings.CreateDefault();

        Assert.NotNull(settings.UiSettings);
        Assert.NotNull(settings.ChatUiSettings);
        Assert.NotNull(settings.TranslatorSettings);
        Assert.NotNull(settings.ChannelSettings);
        Assert.False(settings.UiSettings!.IsTosDisplayed);
        Assert.Equal(string.Empty, settings.UiSettings.LastReleaseNotesAppVersion);
        Assert.True(settings.UiSettings.FollowGameWindow);
        Assert.True(settings.UiSettings.HideTranslationWindowsFromAltTab);
        Assert.False(settings.ChatUiSettings.ShowDialogueInChat);
        Assert.Equal(ApplicationTheme.Light, settings.UiSettings.Theme);
        Assert.Equal(400, settings.UiSettings.ChatWindowWidth);
        Assert.Equal(200, settings.UiSettings.ChatWindowHeight);
        Assert.Equal(TranslatorEngine.Papago, settings.TranslatorSettings!.TranslatorEngine);
        Assert.Equal(AnyderModelTier.Anyder_E2B, settings.TranslatorSettings.AnyderModelTier);
    }

    [Fact]
    public void DialogueInChat_OldYamlDefaultsOffAndNewValueRoundTrips()
    {
        var deserializer = new DeserializerBuilder().Build();
        var oldSettings = deserializer.Deserialize<ChatUISettings>("chatbox_font_size: 14");
        Assert.False(oldSettings.ShowDialogueInChat);
        var enabled = deserializer.Deserialize<ChatUISettings>("show_dialogue_in_chat: true");
        Assert.True(enabled.ShowDialogueInChat);
        var yaml = new SerializerBuilder().Build().Serialize(enabled);
        Assert.Contains("show_dialogue_in_chat: true", yaml);
        Assert.True(deserializer.Deserialize<ChatUISettings>(yaml).ShowDialogueInChat);
    }

    [Fact]
    public void ReleaseNotes_OldYamlDefaultsEmptyAndVersionRecordRoundTrips()
    {
        var deserializer = new DeserializerBuilder().Build();
        var oldSettings = deserializer.Deserialize<UISettings>("is_tos_displayed: true");
        try
        {
            Assert.Equal(string.Empty, oldSettings.LastReleaseNotesAppVersion);
            oldSettings.LastReleaseNotesAppVersion = "2.2.0-beta.2";
            var yaml = new SerializerBuilder().Build().Serialize(oldSettings);
            Assert.Contains("last_release_notes_app_version: 2.2.0-beta.2", yaml);
            var restored = deserializer.Deserialize<UISettings>(yaml);
            try { Assert.Equal("2.2.0-beta.2", restored.LastReleaseNotesAppVersion); }
            finally { WeakReferenceMessenger.Default.UnregisterAll(restored); }
        }
        finally { WeakReferenceMessenger.Default.UnregisterAll(oldSettings); }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void WindowBehavior_OldYamlDefaultsOnAndExplicitValuesRoundTrip(bool follow, bool hide)
    {
        var settings = IronworksSettings.DeserializeSettings("ui_settings:\n  theme: Light");
        Assert.True(settings.UiSettings!.FollowGameWindow);
        Assert.True(settings.UiSettings.HideTranslationWindowsFromAltTab);

        settings.UiSettings.FollowGameWindow = follow;
        settings.UiSettings.HideTranslationWindowsFromAltTab = hide;
        var yaml = IronworksSettings.SerializeSettings(settings);
        Assert.Contains($"follow_game_window: {follow.ToString().ToLowerInvariant()}", yaml);
        Assert.Contains($"hide_translation_windows_from_alt_tab: {hide.ToString().ToLowerInvariant()}", yaml);
        var restored = IronworksSettings.DeserializeSettings(yaml);
        Assert.Equal(follow, restored.UiSettings!.FollowGameWindow);
        Assert.Equal(hide, restored.UiSettings.HideTranslationWindowsFromAltTab);
    }

    [Fact]
    public void WindowBehavior_MessengerUpdatesPersistedProperties()
    {
        var settings = new UISettings();
        try
        {
            foreach (var enabled in new[] { false, true })
            {
                WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<bool>(
                    this, nameof(SettingsViewModel.FollowGameWindow), !enabled, enabled));
                WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<bool>(
                    this, nameof(SettingsViewModel.HideTranslationWindowsFromAltTab), !enabled, enabled));
                Assert.Equal(enabled, settings.FollowGameWindow);
                Assert.Equal(enabled, settings.HideTranslationWindowsFromAltTab);
            }
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(settings);
        }
    }

    [Fact]
    public void DialogueInChat_SettingsMessageUpdatesPersistedProperty()
    {
        var settings = new ChatUISettings();
        try
        {
            WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<bool>(
                this, nameof(SettingsViewModel.ShowDialogueInChat), false, true));
            Assert.True(settings.ShowDialogueInChat);
            Assert.Contains("show_dialogue_in_chat: true", new SerializerBuilder().Build().Serialize(settings));
            WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<bool>(
                this, nameof(SettingsViewModel.ShowDialogueInChat), true, false));
            Assert.False(settings.ShowDialogueInChat);
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(settings);
        }
    }

    [Fact]
    public void ChannelSettings_ContainsExpectedDefaultChannels()
    {
        var channels = new ChannelSettings();

        Assert.Equal(37, channels.ChatChannels.Count);
        Assert.Equal(channels.ChatChannels.Count, channels.ChatChannels.Select(channel => channel.Code).Distinct().Count());
        Assert.Equal(ChatCode.Echo, channels.Echo.Code);
        Assert.Equal("White", channels.Echo.Color);
        Assert.True(channels.Echo.Show);
        Assert.Equal(ClientLanguage.Japanese, channels.Echo.MajorLanguage);
        Assert.Equal(ChatCode.NPCDialog, channels.NpcDialog.Code);
        Assert.Equal("#ABD647", channels.NpcDialog.Color);
    }

    [Fact]
    public void AnyderModelProfiles_ExposeAllThreeV01TiersAndExactMetadata()
    {
        Assert.Equal(
            [AnyderModelTier.Anyder_1B, AnyderModelTier.Anyder_E2B, AnyderModelTier.Anyder_E4B],
            AnyderModelProfiles.SelectableTiers);
        Assert.Equal(0, AnyderModelProfiles.GetSelectableTierIndex(AnyderModelTier.Anyder_1B));
        Assert.Equal(1, AnyderModelProfiles.GetSelectableTierIndex(AnyderModelTier.Anyder_E2B));
        Assert.Equal(2, AnyderModelProfiles.GetSelectableTierIndex(AnyderModelTier.Anyder_E4B));
        Assert.Equal(AnyderModelTier.Anyder_E2B, AnyderModelProfiles.DefaultTier);
        Assert.Equal(AnyderModelTier.Anyder_1B, AnyderModelProfiles.EmergencyFallbackTier);

        var tier1B = AnyderModelProfiles.Get(AnyderModelTier.Anyder_1B);
        Assert.Equal("Anyder 1B v0.1 (Q8_0)", tier1B.DisplayName);
        Assert.Equal("sappho192/anyder-1b-v0.1", tier1B.Repository);
        Assert.Equal("anyder-1b-v0.1.Q8_0.gguf", tier1B.FileName);
        Assert.Equal(1069305088L, tier1B.FileSize);
        Assert.Equal("85bee334a6977667b3aeb52f820cfe92b8b1df997aaa4a162c75e7043d4fa63f", tier1B.Sha256);
        Assert.Equal(1.5, tier1B.EstimatedMemoryGb);
        Assert.Equal(1.5, tier1B.GetEstimatedMemoryGb(LocalModelDevicePriority.Cpu));
        Assert.EndsWith("anyder-1b-v0.1", tier1B.DirectoryPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(tier1B.SupportsGlossaryPrompt);
        Assert.True(tier1B.SupportsStylePrompt);
        Assert.Contains("huggingface.co", tier1B.DownloadUrl);
        Assert.EndsWith(tier1B.FileName, tier1B.FilePath);

        var tierE2B = AnyderModelProfiles.Get(AnyderModelTier.Anyder_E2B);
        Assert.Equal("Anyder E2B v0.1 (Q5_K_M)", tierE2B.DisplayName);
        Assert.Equal("sappho192/anyder-e2b-v0.1", tierE2B.Repository);
        Assert.Equal("anyder-e2b-v0.1.Q5_K_M.gguf", tierE2B.FileName);
        Assert.Equal(3011133152L, tierE2B.FileSize);
        Assert.Equal("c5fda1367962021bd1ead9bafd1d55c95ff77b6017fe302cafd21f569e7086ae", tierE2B.Sha256);
        Assert.Equal(2.2, tierE2B.EstimatedMemoryGb);
        Assert.Equal(3.4, tierE2B.GetEstimatedMemoryGb(LocalModelDevicePriority.Cpu));
        Assert.EndsWith("anyder-e2b-v0.1", tierE2B.DirectoryPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(tierE2B.SupportsGlossaryPrompt);
        Assert.True(tierE2B.SupportsStylePrompt);

        var tierE4B = AnyderModelProfiles.Get(AnyderModelTier.Anyder_E4B);
        Assert.Equal("Anyder E4B v0.1 (Q6_K)", tierE4B.DisplayName);
        Assert.Equal("sappho192/anyder-e4b-v0.1", tierE4B.Repository);
        Assert.Equal("anyder-e4b-v0.1.Q6_K.gguf", tierE4B.FileName);
        Assert.Equal(6172056480L, tierE4B.FileSize);
        Assert.Equal("33f2a12d97c4b3765dd6c7ffc721986f56f3bc081a2f1f67c352cdf5b2eb903d", tierE4B.Sha256);
        Assert.Equal(4.3, tierE4B.EstimatedMemoryGb);
        Assert.Equal(6.6, tierE4B.GetEstimatedMemoryGb(LocalModelDevicePriority.Cpu));
        Assert.EndsWith("anyder-e4b-v0.1", tierE4B.DirectoryPath, StringComparison.OrdinalIgnoreCase);
        Assert.True(tierE4B.SupportsGlossaryPrompt);
        Assert.True(tierE4B.SupportsStylePrompt);
        Assert.Equal(
            [
                TranslationLanguageCode.Japanese,
                TranslationLanguageCode.English,
                TranslationLanguageCode.German,
                TranslationLanguageCode.French,
                TranslationLanguageCode.Korean,
            ],
            tierE4B.SupportedLanguages);
    }

    [Fact]
    public void RetiredLocalModelProfiles_RetiresV03AndPriorModelsWithTemporaryFallback()
    {
        var retiredFallbacks = RetiredLocalModelProfiles.All
            .Where(profile => profile.AllowTemporaryFallback)
            .ToArray();
        Assert.Equal(22, retiredFallbacks.Length);
        Assert.Contains(retiredFallbacks, p => p.FileName == "ironworks-translator-1b-v0.3.Q8_0.gguf" && p.SupportsGlossaryPrompt && p.SupportsStylePrompt);
        Assert.Contains(retiredFallbacks, p => p.FileName == "ironworks-translator-1b-v0.3.Q5_K_M.gguf" && p.SupportsGlossaryPrompt && p.SupportsStylePrompt);
        Assert.Contains(retiredFallbacks, p => p.FileName == "ironworks-translator-4b-v0.3.Q5_K_M.gguf" && p.SupportsGlossaryPrompt && p.SupportsStylePrompt);
        Assert.Contains(retiredFallbacks, p => p.FileName == "ironworks-translator-4b-v0.3.Q8_0.gguf" && p.SupportsGlossaryPrompt && p.SupportsStylePrompt);
        Assert.Contains(retiredFallbacks, p => p.FileName == "ironworks-translator-1b-v0.2.Q8_0.gguf" && p.SupportsGlossaryPrompt && p.SupportsStylePrompt);
        Assert.Contains(retiredFallbacks, p => p.FileName == "ironworks-translator-4b-v0.2.Q4_K_M.gguf" && p.SupportsGlossaryPrompt && p.SupportsStylePrompt);
        Assert.Contains(retiredFallbacks, p => p.FileName == "MiLMMT-46-1B-v1.0.Q8_0.gguf" && !p.SupportsGlossaryPrompt && !p.SupportsStylePrompt);
        Assert.Contains(retiredFallbacks, p => p.FileName == "ironworks-translator-1b-v0.1.Q8_0.gguf" && p.SupportsGlossaryPrompt && !p.SupportsStylePrompt);
        Assert.Contains(retiredFallbacks, p => p.FileName == "ironworks-translator-4b-v0.1.Q4_K_M.gguf" && p.SupportsGlossaryPrompt && !p.SupportsStylePrompt);

        var retiredCompact = Assert.Single(
            RetiredLocalModelProfiles.All,
            profile => profile.Id == "milmmt-46-1b-v0.1-compact");
        Assert.False(retiredCompact.AllowTemporaryFallback);
        Assert.Equal(
            new[] { retiredCompact },
            AnyderModelProfiles.GetDownloadedRetiredProfiles(profile => profile == retiredCompact));
    }

    [Fact]
    public void AnyderModelProfiles_ResolveEffectiveProfile_PrefersAnyderThenMatchingNewestFallback()
    {
        var targetE2B = AnyderModelProfiles.Get(AnyderModelTier.Anyder_E2B);
        var target1B = AnyderModelProfiles.Get(AnyderModelTier.Anyder_1B);
        var retiredV034BQ5 = RetiredLocalModelProfiles.All.Single(p => p.FileName == "ironworks-translator-4b-v0.3.Q5_K_M.gguf");
        var retiredV031BQ8 = RetiredLocalModelProfiles.All.Single(p => p.FileName == "ironworks-translator-1b-v0.3.Q8_0.gguf");
        var retiredV024BQ4 = RetiredLocalModelProfiles.All.Single(p => p.FileName == "ironworks-translator-4b-v0.2.Q4_K_M.gguf");
        var retiredV014BQ4 = RetiredLocalModelProfiles.All.Single(p => p.FileName == "ironworks-translator-4b-v0.1.Q4_K_M.gguf");
        var retiredStock4Bv10 = RetiredLocalModelProfiles.All.Single(p => p.FileName == "MiLMMT-46-4B-v1.0.Q4_K_M.gguf");
        var retiredStock1Bv10 = RetiredLocalModelProfiles.All.Single(p => p.FileName == "MiLMMT-46-1B-v1.0.Q8_0.gguf");

        Assert.Equal(
            targetE2B,
            AnyderModelProfiles.ResolveEffectiveProfile(targetE2B, p => p == targetE2B || p == retiredV034BQ5));
        Assert.Equal(
            retiredV034BQ5,
            AnyderModelProfiles.ResolveEffectiveProfile(targetE2B, p => p == retiredV031BQ8 || p == retiredV034BQ5 || p == retiredV024BQ4));
        Assert.Equal(
            retiredV031BQ8,
            AnyderModelProfiles.ResolveEffectiveProfile(target1B, p => p == retiredV031BQ8 || p == retiredV034BQ5));
        Assert.Equal(
            retiredV024BQ4,
            AnyderModelProfiles.ResolveEffectiveProfile(targetE2B, p => p == retiredStock1Bv10 || p == retiredV014BQ4 || p == retiredV024BQ4));
        Assert.Equal(
            retiredV014BQ4,
            AnyderModelProfiles.ResolveEffectiveProfile(targetE2B, p => p == retiredStock1Bv10 || p == retiredStock4Bv10 || p == retiredV014BQ4));
        Assert.Equal(
            retiredStock4Bv10,
            AnyderModelProfiles.ResolveEffectiveProfile(targetE2B, p => p == retiredStock1Bv10 || p == retiredStock4Bv10));
        Assert.Equal(
            retiredStock1Bv10,
            AnyderModelProfiles.ResolveEffectiveProfile(targetE2B, p => p == retiredStock1Bv10));
        Assert.Null(
            AnyderModelProfiles.ResolveEffectiveProfile(targetE2B, _ => false));
    }

    [Theory]
    [InlineData(MiLMMTModelSize.Ironworks_1B, AnyderModelTier.Anyder_1B)]
    [InlineData(MiLMMTModelSize.MiLMMT_1B, AnyderModelTier.Anyder_1B)]
    [InlineData(MiLMMTModelSize.MiLMMT_1B_Compact, AnyderModelTier.Anyder_1B)]
    [InlineData(MiLMMTModelSize.Ironworks_4B, AnyderModelTier.Anyder_E2B)]
    [InlineData(MiLMMTModelSize.MiLMMT_4B, AnyderModelTier.Anyder_E2B)]
    [InlineData(MiLMMTModelSize.MiLMMT_12B, AnyderModelTier.Anyder_E2B)]
    public void NormalizeSettings_MigratesLegacyModelSizeToExpectedAnyderTier(
        MiLMMTModelSize legacySize,
        AnyderModelTier expectedTier)
    {
        var settings = IronworksSettings.CreateDefault();
        settings.TranslatorSettings!.HasExplicitAnyderModelTier = false;
        settings.TranslatorSettings.LegacyMiLMMTModelSize = legacySize;

        IronworksSettings.NormalizeSettings(settings);

        Assert.Equal(expectedTier, settings.TranslatorSettings.AnyderModelTier);
        Assert.Null(settings.TranslatorSettings.LegacyMiLMMTModelSize);
    }

    [Fact]
    public void MiLMMTModelStorageItem_CompatibilityChangesOnlyAtMemoryThresholds()
    {
        var profile = AnyderModelProfiles.Get(AnyderModelTier.Anyder_E2B);
        const ulong gib = 1024UL * 1024UL * 1024UL;

        // E2B CPU RAM estimate is 3.4 GB (comfortable >= 7.4 GB, tight >= 3.4 GB)
        var comfortable = new SystemResourceSnapshot(16 * gib, 8 * gib, null, null, null);
        var stillComfortable = new SystemResourceSnapshot(16 * gib, 8 * gib + 256UL * 1024UL * 1024UL, null, null, null);
        var tight = new SystemResourceSnapshot(16 * gib, 9 * gib, null, null, null);
        var insufficient = new SystemResourceSnapshot(16 * gib, 13 * gib, null, null, null);
        var unknown = new SystemResourceSnapshot(16 * gib, 8 * gib, null, null, null);

        Assert.Equal(
            MiLMMTResourceCompatibility.Comfortable,
            MiLMMTModelStorageItem.GetCompatibility(profile, comfortable, LocalModelDevicePriority.Cpu));
        Assert.Equal(
            MiLMMTResourceCompatibility.Tight,
            MiLMMTModelStorageItem.GetCompatibility(profile, tight, LocalModelDevicePriority.Cpu));
        Assert.Equal(
            MiLMMTResourceCompatibility.Insufficient,
            MiLMMTModelStorageItem.GetCompatibility(profile, insufficient, LocalModelDevicePriority.Cpu));
        Assert.Equal(
            MiLMMTResourceCompatibility.Unknown,
            MiLMMTModelStorageItem.GetCompatibility(profile, unknown, LocalModelDevicePriority.Cuda));
        Assert.False(MiLMMTModelStorageItem.HasCompatibilityChanged(
            [profile], comfortable, stillComfortable, LocalModelDevicePriority.Cpu));
        Assert.True(MiLMMTModelStorageItem.HasCompatibilityChanged(
            [profile], comfortable, tight, LocalModelDevicePriority.Cpu));

        // E2B GPU VRAM estimate is 2.2 GB (comfortable >= 6.2 GB VRAM available)
        var gpuComfortable = new SystemResourceSnapshot(16 * gib, 8 * gib, 12 * gib, 5 * gib, "RTX");
        var gpuTight = new SystemResourceSnapshot(16 * gib, 8 * gib, 8 * gib, 4 * gib, "RTX");
        Assert.Equal(
            MiLMMTResourceCompatibility.Comfortable,
            MiLMMTModelStorageItem.GetCompatibility(profile, gpuComfortable, LocalModelDevicePriority.Cuda));
        Assert.Equal(
            MiLMMTResourceCompatibility.Tight,
            MiLMMTModelStorageItem.GetCompatibility(profile, gpuTight, LocalModelDevicePriority.Cuda));
    }

    [Fact]
    public void NormalizeLegacySettingsYaml_MigratesLegacyLocalEnginesToAnyder()
    {
        var jaKoYaml = """
            translator_settings:
              translator_engine: Ironworks_Ja_Ko
            """;
        var normalizedJaKo = IronworksSettings.NormalizeLegacySettingsYaml(jaKoYaml);
        Assert.Contains("translator_engine: Anyder", normalizedJaKo);
        Assert.DoesNotContain("Ironworks_Ja_Ko", normalizedJaKo);

        var milmmtYaml = """
            translator_settings:
              translator_engine: MiLLMT
              milmmt_model_size: MiLLMT_4B
            """;
        var normalizedMiLMMT = IronworksSettings.NormalizeLegacySettingsYaml(milmmtYaml);
        Assert.Contains("translator_engine: Anyder", normalizedMiLMMT);
        Assert.Contains("milmmt_model_size: MiLMMT_4B", normalizedMiLMMT);
        Assert.DoesNotContain("MiLLMT", normalizedMiLMMT);
    }

    [Theory]
    [InlineData("MiLLMT", "MiLLMT_4B", AnyderModelTier.Anyder_E2B)]
    [InlineData("MiLMMT", "MiLMMT_4B", AnyderModelTier.Anyder_E2B)]
    [InlineData("MiLMMT", "Ironworks_4B", AnyderModelTier.Anyder_E2B)]
    [InlineData("MiLMMT", "Ironworks_1B", AnyderModelTier.Anyder_1B)]
    [InlineData("MiLMMT", "MiLMMT_1B", AnyderModelTier.Anyder_1B)]
    [InlineData("MiLMMT", "MiLMMT_12B", AnyderModelTier.Anyder_E2B)]
    public void DeserializeSettings_MigratesV6MiLMMTSettingsToAnyderAndTier(
        string engineValue,
        string modelSizeValue,
        AnyderModelTier expectedTier)
    {
        var yaml = $$"""
            ui_settings:
              is_tos_displayed: true
            chat_ui_settings:
              font: KoPubWorld Dotum
            translator_settings:
              translator_engine: {{engineValue}}
              milmmt_model_size: {{modelSizeValue}}
              milmmt_quantization: Q5_K_M
              local_model_device_priority: Cuda
              local_model_device_priority_user_selected: true
            channel_settings:
              preset_name: Default
            """;

        var settings = IronworksSettings.DeserializeSettings(yaml);

        Assert.Equal(TranslatorEngine.Anyder, settings.TranslatorSettings!.TranslatorEngine);
        Assert.Equal(expectedTier, settings.TranslatorSettings.AnyderModelTier);
        Assert.Null(settings.TranslatorSettings.LegacyMiLMMTModelSize);
        Assert.Equal(LocalModelDevicePriority.Cuda, settings.TranslatorSettings.LocalModelDevicePriority);
        Assert.True(settings.TranslatorSettings.LocalModelDevicePriorityUserSelected);

        var reserialized = IronworksSettings.SerializeSettings(settings);
        Assert.Contains("translator_engine: Anyder", reserialized);
        Assert.Contains($"anyder_model_tier: {expectedTier}", reserialized);
        Assert.DoesNotContain("milmmt_model_size:", reserialized);
    }

    [Fact]
    public void DeserializeSettings_PreservesExplicitAnyderTierOverLegacyModelSize()
    {
        var yaml = """
            ui_settings:
              is_tos_displayed: true
            chat_ui_settings:
              font: KoPubWorld Dotum
            translator_settings:
              translator_engine: Anyder
              anyder_model_tier: Anyder_E4B
              milmmt_model_size: Ironworks_1B
            channel_settings:
              preset_name: Default
            """;

        var settings = IronworksSettings.DeserializeSettings(yaml);

        Assert.Equal(TranslatorEngine.Anyder, settings.TranslatorSettings!.TranslatorEngine);
        Assert.Equal(AnyderModelTier.Anyder_E4B, settings.TranslatorSettings.AnyderModelTier);
        Assert.Null(settings.TranslatorSettings.LegacyMiLMMTModelSize);
    }

    [Fact]
    public void SerializeSettings_UsesCurrentSchemaAnyderWireValues()
    {
        var settings = IronworksSettings.CreateDefault();
        settings.TranslatorSettings!.TranslatorEngine = TranslatorEngine.Anyder;
        settings.TranslatorSettings.AnyderModelTier = AnyderModelTier.Anyder_E4B;

        var serialized = IronworksSettings.SerializeSettings(settings);

        Assert.Contains("translator_engine: Anyder", serialized);
        Assert.Contains("anyder_model_tier: Anyder_E4B", serialized);
        Assert.DoesNotContain("milmmt_model_size:", serialized);
    }

    [Theory]
    [InlineData(AnyderModelTier.Anyder_1B, "MiLLMT_1B")]
    [InlineData(AnyderModelTier.Anyder_E2B, "MiLLMT_4B")]
    [InlineData(AnyderModelTier.Anyder_E4B, "MiLLMT_4B")]
    public void SerializeLegacyV1Settings_UsesBeta2CompatibleWireValuesForAnyder(
        AnyderModelTier tier,
        string expectedWireSize)
    {
        var expectedBeta2Size = Enum.Parse<Beta2MiLMMTModelSize>(expectedWireSize);
        var settings = IronworksSettings.CreateDefault();
        settings.TranslatorSettings!.TranslatorEngine = TranslatorEngine.Anyder;
        settings.TranslatorSettings.AnyderModelTier = tier;

        var serialized = IronworksSettings.SerializeLegacyV1Settings(settings);

        Assert.Contains("translator_engine: MiLLMT", serialized);
        Assert.Contains($"milmmt_model_size: {expectedWireSize}", serialized);
        Assert.DoesNotContain("translator_engine: Anyder", serialized);
        Assert.Null(settings.TranslatorSettings.LegacyMiLMMTModelSize);

        var beta2Deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var beta2Settings = beta2Deserializer.Deserialize<Beta2SettingsContract>(serialized);

        Assert.Equal(
            Beta2TranslatorEngine.MiLLMT,
            beta2Settings.TranslatorSettings!.TranslatorEngine);
        Assert.Equal(
            expectedBeta2Size,
            beta2Settings.TranslatorSettings.MiLMMTModelSize);
    }

    [Fact]
    public void SettingsDeserializer_IgnoresUnknownProperties()
    {
        var yaml = """
            ui_settings:
              is_tos_displayed: false
            chat_ui_settings:
              font: KoPubWorld Dotum
            translator_settings:
              translator_engine: Papago
              unknown_future_property: true
            channel_settings:
              preset_name: Default
            """;
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(UnderscoredNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        var settings = deserializer.Deserialize<IronworksSettings>(yaml);

        Assert.Equal(TranslatorEngine.Papago, settings.TranslatorSettings!.TranslatorEngine);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeserializeSettings_IgnoresRemovedUseInternalAddressAndDoesNotReserializeIt(bool legacyValue)
    {
        var yaml = $$"""
            ui_settings:
              is_tos_displayed: false
            chat_ui_settings:
              font: KoPubWorld Dotum
            translator_settings:
              translator_engine: Papago
              use_internal_address: {{legacyValue.ToString().ToLowerInvariant()}}
            channel_settings:
              preset_name: Default
            """;

        var settings = IronworksSettings.DeserializeSettings(yaml);
        var serialized = IronworksSettings.SerializeSettings(settings);

        Assert.Equal(TranslatorEngine.Papago, settings.TranslatorSettings!.TranslatorEngine);
        Assert.DoesNotContain("use_internal_address", serialized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TranslatorSettings_DoesNotExposeRemovedUseInternalAddressProperty()
    {
        Assert.Null(typeof(TranslatorSettings).GetProperty("UseInternalAddress"));
    }

    [Theory]
    [InlineData(2, TranslatorEngine.Anyder)]
    [InlineData(3, TranslatorEngine.Papago)]
    [InlineData(99, TranslatorEngine.Papago)]
    public void NormalizeSettings_PreservesDefinedEnginesAndResetsUnknownNumericValues(
        int numericValue,
        TranslatorEngine expectedEngine)
    {
        var settings = IronworksSettings.CreateDefault();
        settings.TranslatorSettings!.TranslatorEngine = (TranslatorEngine)numericValue;

        IronworksSettings.NormalizeSettings(settings);

        Assert.Equal(expectedEngine, settings.TranslatorSettings.TranslatorEngine);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4070", LocalModelDevicePriority.Cuda)]
    [InlineData("AMD Radeon RX 7900 XTX", LocalModelDevicePriority.Vulkan)]
    [InlineData("Intel Arc A770 Graphics", LocalModelDevicePriority.Vulkan)]
    public void LocalModelDevicePrioritySelector_RecommendsBackendFromAdapterName(
        string adapterName,
        LocalModelDevicePriority expectedPriority)
    {
        var priority = LocalModelDevicePrioritySelector.GetRecommendedPriority(adapterName);

        Assert.Equal(expectedPriority, priority);
    }

    [Fact]
    public void NormalizeSettings_UsesRecommendedDevicePriorityBeforeUserSelection()
    {
        var settings = IronworksSettings.CreateDefault();
        settings.TranslatorSettings!.LocalModelDevicePriority = LocalModelDevicePriority.Cuda;
        settings.TranslatorSettings.LocalModelDevicePriorityUserSelected = false;

        IronworksSettings.NormalizeSettings(settings, LocalModelDevicePriority.Vulkan);

        Assert.Equal(LocalModelDevicePriority.Vulkan, settings.TranslatorSettings.LocalModelDevicePriority);
    }

    [Fact]
    public void NormalizeSettings_PreservesUserSelectedDevicePriority()
    {
        var settings = IronworksSettings.CreateDefault();
        settings.TranslatorSettings!.LocalModelDevicePriority = LocalModelDevicePriority.Cuda;
        settings.TranslatorSettings.LocalModelDevicePriorityUserSelected = true;

        IronworksSettings.NormalizeSettings(settings, LocalModelDevicePriority.Vulkan);

        Assert.Equal(LocalModelDevicePriority.Cuda, settings.TranslatorSettings.LocalModelDevicePriority);
    }

    [Fact]
    public void TranslatorEngine_ExposesOnlyPapagoDeepLAndAnyder()
    {
        var engines = Enum.GetValues<TranslatorEngine>();
        var expectedEngines = new[]
        {
            TranslatorEngine.Papago,
            TranslatorEngine.DeepL_API,
            TranslatorEngine.Anyder,
        };

        Assert.Equal(expectedEngines, engines);
        Assert.DoesNotContain("Ironworks_Ja_Ko", Enum.GetNames<TranslatorEngine>());
        Assert.DoesNotContain("MiLMMT", Enum.GetNames<TranslatorEngine>());
        Assert.Equal(2, (int)TranslatorEngine.Anyder);
    }

    [Fact]
    public void ChatUISettings_MultipleConstructions_DoNotDuplicateSystemFonts()
    {
        _ = new ChatUISettings();
        var countAfterFirst = ChatUISettings.systemFontList.Count;
        var defaultFontCountAfterFirst = ChatUISettings.systemFontList.Count(f => f == "KoPubWorld Dotum");

        _ = new ChatUISettings();
        var countAfterSecond = ChatUISettings.systemFontList.Count;
        var defaultFontCountAfterSecond = ChatUISettings.systemFontList.Count(f => f == "KoPubWorld Dotum");

        Assert.True(countAfterFirst > 0);
        Assert.Equal(countAfterFirst, countAfterSecond);
        Assert.Equal(1, defaultFontCountAfterFirst);
        Assert.Equal(1, defaultFontCountAfterSecond);
    }

    [Fact]
    public void ChannelSettings_PartialYamlUpdate_ReflectsInChatChannelsAndOmitsAnchorList()
    {
        var yaml = """
            ui_settings:
              is_tos_displayed: true
            chat_ui_settings:
              font: KoPubWorld Dotum
            translator_settings:
              translator_engine: Papago
            channel_settings:
              preset_name: Default
              echo:
                code: Echo
                show: false
                major_language: English
                color: White
            """;

        var settings = IronworksSettings.DeserializeSettings(yaml);
        var echoFromList = settings.ChannelSettings!.ChatChannels.Single(c => c.Code == ChatCode.Echo);

        Assert.False(settings.ChannelSettings.Echo.Show);
        Assert.Same(settings.ChannelSettings.Echo, echoFromList);
        Assert.False(echoFromList.Show);

        var serialized = IronworksSettings.SerializeSettings(settings);
        Assert.DoesNotContain("chat_channels:", serialized);
    }

    [Fact]
    public void Opacity_ZeroSliderMinimumSurvivesRoundTrip_WhileOmittedLegacyYamlFallsBackToOne()
    {
        var minOpacity = new IronworksTranslator.Helpers.LogScale(0.01, 1.0).Scale(0.01);
        Assert.Equal(0.0, minOpacity);

        var settings = IronworksSettings.CreateDefault();
        settings.ChatUiSettings!.WindowOpacity = minOpacity;
        settings.ChatUiSettings.ChatWindowOpacity = minOpacity;
        settings.ChatUiSettings.DialogueWindowOpacity = minOpacity;

        var yaml = IronworksSettings.SerializeSettings(settings);
        var restored = IronworksSettings.DeserializeSettings(yaml);
        IronworksSettings.NormalizeSettings(restored, LocalModelDevicePriority.Cuda);

        Assert.Equal(0.0, restored.ChatUiSettings!.WindowOpacity);
        Assert.Equal(0.0, restored.ChatUiSettings.ChatWindowOpacity);
        Assert.Equal(0.0, restored.ChatUiSettings.DialogueWindowOpacity);

        var legacyYaml = """
            ui_settings:
              is_tos_displayed: true
            chat_ui_settings:
              font: KoPubWorld Dotum
              window_opacity: 0.75
            translator_settings:
              translator_engine: Papago
            channel_settings:
              preset_name: Default
            """;
        var legacyRestored = IronworksSettings.DeserializeSettings(legacyYaml);
        IronworksSettings.NormalizeSettings(legacyRestored, LocalModelDevicePriority.Cuda);

        Assert.Equal(0.75, legacyRestored.ChatUiSettings!.WindowOpacity);
        Assert.Equal(0.75, legacyRestored.ChatUiSettings.ChatWindowOpacity);
        Assert.Equal(0.75, legacyRestored.ChatUiSettings.DialogueWindowOpacity);
        Assert.Equal(1.0, IronworksSettings.NormalizeOpacity(double.NaN, 1.0));
    }

    [Fact]
    public void TranslatorSettings_NullDeeplApiKeysNormalizesToEmptyList_AndSuppressAutoSaveWorks()
    {
        var yaml = """
            ui_settings:
              is_tos_displayed: true
            chat_ui_settings:
              font: KoPubWorld Dotum
            translator_settings:
              translator_engine: Papago
              deepl_api_keys: null
            channel_settings:
              preset_name: Default
            """;

        var settings = IronworksSettings.DeserializeSettings(yaml);
        IronworksSettings.NormalizeSettings(settings, LocalModelDevicePriority.Cuda);

        Assert.NotNull(settings.TranslatorSettings!.DeeplApiKeys);
        Assert.Empty(settings.TranslatorSettings.DeeplApiKeys!);
        settings.TranslatorSettings.InitializeCollectionListeners();
        settings.TranslatorSettings.InitializeCollectionListeners();

        Assert.False(IronworksSettings.IsAutoSaveSuppressed);
        using (IronworksSettings.SuppressAutoSave())
        {
            Assert.True(IronworksSettings.IsAutoSaveSuppressed);
        }
        Assert.False(IronworksSettings.IsAutoSaveSuppressed);
    }

    [Fact]
    public void FlushPendingSave_WriteFailure_KeepsPendingChangeForRetry()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), $"ironworks-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDirectory);
        try
        {
            // A regular file used as a parent directory makes the settings write fail deterministically.
            var blockingFile = Path.Combine(tempDirectory, "not-a-directory");
            File.WriteAllText(blockingFile, string.Empty);
            var failingPath = Path.Combine(blockingFile, "settings.yaml");
            var validPath = Path.Combine(tempDirectory, "settings.yaml");

            var settings = IronworksSettings.DeserializeSettings("""
                ui_settings:
                  is_tos_displayed: true
                chat_ui_settings:
                  font: KoPubWorld Dotum
                translator_settings:
                  translator_engine: Papago
                channel_settings:
                  preset_name: Retry
                """);

            IronworksSettings.EnqueuePendingSave(settings);
            IronworksSettings.FlushPendingSave(failingPath);

            Assert.True(IronworksSettings.HasPendingDeferredSave);

            IronworksSettings.FlushPendingSave(validPath);

            Assert.False(IronworksSettings.HasPendingDeferredSave);
            Assert.Contains("preset_name: Retry", File.ReadAllText(validPath));
        }
        finally
        {
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void DeserializeSettings_LegacyAnchoredChatChannels_PreservesChannelSettingsWithoutThrowing()
    {
        const string legacyAnchoredYaml = """
            ui_settings:
              theme: Dark
              app_language: Korean
            chat_ui_settings:
              font: KoPubWorld Dotum
            translator_settings:
              client_language: Korean
              translator_engine: MiLMMT
            channel_settings:
              preset_name: Default
              chat_channels:
              - &o0
                show: false
                code: Echo
                major_language: English
                color: '#112233'
              - &o1
                show: true
                code: Say
                major_language: Japanese
                color: '#445566'
              echo: *o0
              say: *o1
            """;

        var settings = IronworksSettings.DeserializeSettings(legacyAnchoredYaml);

        Assert.NotNull(settings.ChannelSettings);
        Assert.False(settings.ChannelSettings!.Echo.Show);
        Assert.Equal(ClientLanguage.English, settings.ChannelSettings.Echo.MajorLanguage);
        Assert.Equal("#112233", settings.ChannelSettings.Echo.Color);
        Assert.True(settings.ChannelSettings.Say.Show);
        Assert.Equal("#445566", settings.ChannelSettings.Say.Color);

        var reserialized = IronworksSettings.SerializeSettings(settings);
        Assert.DoesNotContain("&o0", reserialized, StringComparison.Ordinal);
        Assert.DoesNotContain("*o0", reserialized, StringComparison.Ordinal);
        Assert.DoesNotContain("chat_channels:", reserialized, StringComparison.Ordinal);
    }

    private sealed class Beta2SettingsContract
    {
        public Beta2TranslatorSettings? TranslatorSettings { get; set; }
    }

    private sealed class Beta2TranslatorSettings
    {
        public Beta2TranslatorEngine TranslatorEngine { get; set; }

        [YamlMember(Alias = "milmmt_model_size")]
        public Beta2MiLMMTModelSize MiLMMTModelSize { get; set; }
    }

    private enum Beta2TranslatorEngine
    {
        Papago = 0,
        DeepL_API = 1,
        MiLLMT = 2,
    }

    private enum Beta2MiLMMTModelSize
    {
        MiLLMT_1B = 0,
        MiLLMT_4B,
        MiLLMT_12B,
    }
}

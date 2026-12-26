using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using IronworksTranslator.ViewModels.Pages;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Tests.TestSupport;
using IronworksTranslator.Utils;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace IronworksTranslator.Tests.Models;

[Collection(GlobalSettingsStateCollection.Name)]
public class SettingsTests
{
    [Fact]
    public void LegacyMinimalYaml_AppliesExpectedDefaultsAndRoundTripsExplicitValues()
    {
        using var _ = IronworksSettings.SuppressAutoSave();
        const string legacyYaml = """
            ui_settings:
              theme: Light
              is_tos_displayed: true
            chat_ui_settings:
              chatbox_font_size: 14
            translator_settings:
              client_language: Korean
            channel_settings:
              preset_name: Default
            """;

        var settings = IronworksSettings.DeserializeSettings(legacyYaml);
        IronworksSettings? restored = null;
        try
        {
            Assert.False(settings.TranslatorSettings!.ComposeShowDetails);
            Assert.Equal(TranslationLanguageCode.Korean, settings.TranslatorSettings.ComposeSourceLanguage);
            Assert.Equal(TranslationLanguageCode.Japanese, settings.TranslatorSettings.ComposeTargetLanguage);
            Assert.False(settings.ChatUiSettings!.ShowDialogueInChat);
            Assert.Equal(string.Empty, settings.UiSettings!.LastReleaseNotesAppVersion);
            Assert.True(settings.UiSettings.FollowGameWindow);
            Assert.True(settings.UiSettings.HideTranslationWindowsFromAltTab);

            settings.TranslatorSettings.ComposeSourceLanguage = TranslationLanguageCode.English;
            settings.TranslatorSettings.ComposeTargetLanguage = TranslationLanguageCode.French;
            settings.TranslatorSettings.ComposeShowDetails = true;
            settings.ChatUiSettings.ShowDialogueInChat = true;
            settings.UiSettings.LastReleaseNotesAppVersion = "2.2.0-beta.2";
            settings.UiSettings.FollowGameWindow = false;
            settings.UiSettings.HideTranslationWindowsFromAltTab = false;

            var yaml = IronworksSettings.SerializeSettings(settings);
            Assert.Contains("show_dialogue_in_chat: true", yaml);
            Assert.Contains("last_release_notes_app_version: 2.2.0-beta.2", yaml);
            Assert.Contains("follow_game_window: false", yaml);
            Assert.Contains("hide_translation_windows_from_alt_tab: false", yaml);
            Assert.DoesNotContain("is_active:", yaml);

            restored = IronworksSettings.DeserializeSettings(yaml);
            Assert.True(restored.TranslatorSettings!.ComposeShowDetails);
            Assert.Equal(TranslationLanguageCode.English, restored.TranslatorSettings.ComposeSourceLanguage);
            Assert.Equal(TranslationLanguageCode.French, restored.TranslatorSettings.ComposeTargetLanguage);
            Assert.True(restored.ChatUiSettings!.ShowDialogueInChat);
            Assert.Equal("2.2.0-beta.2", restored.UiSettings!.LastReleaseNotesAppVersion);
            Assert.False(restored.UiSettings.FollowGameWindow);
            Assert.False(restored.UiSettings.HideTranslationWindowsFromAltTab);
        }
        finally
        {
            UnregisterSettings(settings);
            if (restored != null)
            {
                UnregisterSettings(restored);
            }
        }
    }

    [Fact]
    public void CreateDefault_InitializesAllSettingSectionsWithExpectedDefaults()
    {
        var settings = IronworksSettings.CreateDefault();
        try
        {
            Assert.NotNull(settings.UiSettings);
            Assert.NotNull(settings.ChatUiSettings);
            Assert.NotNull(settings.TranslatorSettings);
            Assert.NotNull(settings.ChannelSettings);
            Assert.Equal(TranslatorEngine.Papago, settings.TranslatorSettings!.TranslatorEngine);
            Assert.Equal(AnyderModelProfiles.DefaultTier, settings.TranslatorSettings.AnyderModelTier);
            Assert.Equal("KoPubWorld Dotum", settings.ChatUiSettings!.Font);
            Assert.Equal(1.0, settings.ChatUiSettings.ChatWindowOpacity);
            Assert.Equal(1.0, settings.ChatUiSettings.DialogueWindowOpacity);
            Assert.Equal(400, settings.UiSettings!.ChatWindowWidth);
            Assert.Equal(200, settings.UiSettings.ChatWindowHeight);
            Assert.False(settings.UiSettings.IsTosDisplayed);
        }
        finally
        {
            UnregisterSettings(settings);
        }
    }

    [Fact]
    public void SettingsMessenger_UpdatesPersistedWindowAndDialogueRoutingProperties()
    {
        using var _ = IronworksSettings.SuppressAutoSave();
        var uiSettings = new UISettings();
        var chatUiSettings = new ChatUISettings();
        try
        {
            WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<bool>(
                this, nameof(SettingsViewModel.FollowGameWindow), true, false));
            WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<bool>(
                this, nameof(SettingsViewModel.HideTranslationWindowsFromAltTab), true, false));
            WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<bool>(
                this, nameof(SettingsViewModel.ShowDialogueInChat), false, true));

            Assert.False(uiSettings.FollowGameWindow);
            Assert.False(uiSettings.HideTranslationWindowsFromAltTab);
            Assert.True(chatUiSettings.ShowDialogueInChat);

            WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<bool>(
                this, nameof(SettingsViewModel.FollowGameWindow), false, true));
            WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<bool>(
                this, nameof(SettingsViewModel.HideTranslationWindowsFromAltTab), false, true));
            WeakReferenceMessenger.Default.Send(new PropertyChangedMessage<bool>(
                this, nameof(SettingsViewModel.ShowDialogueInChat), true, false));

            Assert.True(uiSettings.FollowGameWindow);
            Assert.True(uiSettings.HideTranslationWindowsFromAltTab);
            Assert.False(chatUiSettings.ShowDialogueInChat);
        }
        finally
        {
            WeakReferenceMessenger.Default.UnregisterAll(uiSettings);
            WeakReferenceMessenger.Default.UnregisterAll(chatUiSettings);
        }
    }

    [Fact]
    public void ChannelSettings_DefaultChannelsHaveUniqueCodesAndValidColors()
    {
        var channels = new ChannelSettings();

        Assert.NotEmpty(channels.ChatChannels);
        Assert.Equal(channels.ChatChannels.Count, channels.ChatChannels.Select(channel => channel.Code).Distinct().Count());
        Assert.All(channels.ChatChannels, channel => Assert.False(string.IsNullOrWhiteSpace(channel.Color)));
        Assert.Contains(channels.Echo, channels.ChatChannels);
        Assert.Contains(channels.NpcDialog, channels.ChatChannels);
    }

    [Fact]
    public void AnyderModelProfiles_SelectableTiersHaveValidMetadataAndUniqueIdentifiers()
    {
        var tiers = AnyderModelProfiles.SelectableTiers;
        Assert.NotEmpty(tiers);
        Assert.Equal(tiers.Count, tiers.Distinct().Count());
        Assert.Contains(AnyderModelProfiles.DefaultTier, tiers);
        Assert.Contains(AnyderModelProfiles.EmergencyFallbackTier, tiers);

        var profiles = tiers.Select(AnyderModelProfiles.Get).ToArray();
        Assert.Equal(profiles.Length, profiles.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(profiles.Length, profiles.Select(p => p.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(profiles.Length, profiles.Select(p => p.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        for (var i = 0; i < tiers.Count; i++)
        {
            Assert.Equal(i, AnyderModelProfiles.GetSelectableTierIndex(tiers[i]));

            var profile = profiles[i];
            Assert.False(string.IsNullOrWhiteSpace(profile.Id));
            Assert.False(string.IsNullOrWhiteSpace(profile.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(profile.Repository));
            Assert.EndsWith(".gguf", profile.FileName, StringComparison.OrdinalIgnoreCase);
            Assert.True(profile.FileSize > 0, $"Profile '{profile.Id}' must have a positive FileSize.");
            Assert.Matches("^[0-9a-f]{64}$", profile.Sha256);
            Assert.True(profile.EstimatedMemoryGb > 0);
            Assert.True(profile.GetEstimatedMemoryGb(LocalModelDevicePriority.Cpu) >= profile.EstimatedMemoryGb);
            Assert.StartsWith("https://huggingface.co/", profile.DownloadUrl, StringComparison.Ordinal);
            Assert.EndsWith(profile.FileName, profile.FilePath, StringComparison.OrdinalIgnoreCase);
            Assert.True(profile.SupportsGlossaryPrompt);
            Assert.True(profile.SupportsStylePrompt);
            Assert.NotEmpty(profile.SupportedLanguages);
        }
    }

    [Fact]
    public void RetiredLocalModelProfiles_AreDisjointFromActiveAndFilterDownloadedProfiles()
    {
        var activeIds = AnyderModelProfiles.All.Select(p => p.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var retired = RetiredLocalModelProfiles.All;

        Assert.NotEmpty(retired);
        Assert.Equal(retired.Count, retired.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(retired, p =>
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Id));
            Assert.DoesNotContain(p.Id, activeIds);
            Assert.False(string.IsNullOrWhiteSpace(p.FileName));
        });

        var nonFallback = retired.First(profile => !profile.AllowTemporaryFallback);
        Assert.Equal(
            [nonFallback],
            AnyderModelProfiles.GetDownloadedRetiredProfiles(profile => profile == nonFallback));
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

    [Theory]
    [InlineData("MiLLMT", "MiLLMT_4B", AnyderModelTier.Anyder_E2B)]
    [InlineData("MiLMMT", "MiLMMT_4B", AnyderModelTier.Anyder_E2B)]
    [InlineData("MiLMMT", "Ironworks_4B", AnyderModelTier.Anyder_E2B)]
    [InlineData("MiLMMT", "Ironworks_1B", AnyderModelTier.Anyder_1B)]
    [InlineData("MiLMMT", "MiLMMT_1B", AnyderModelTier.Anyder_1B)]
    [InlineData("MiLMMT", "MiLMMT_1B_Compact", AnyderModelTier.Anyder_1B)]
    [InlineData("MiLMMT", "MiLMMT_12B", AnyderModelTier.Anyder_E2B)]
    [InlineData("MiLLMT_1B_Q4_K_M", "MiLLMT_1B", AnyderModelTier.Anyder_1B)]
    [InlineData("Ironworks_Ja_Ko", "Ironworks_1B", AnyderModelTier.Anyder_1B)]
    [InlineData("Ironworks Ja→Ko (사용 금지)", "Ironworks_4B", AnyderModelTier.Anyder_E2B)]
    public void DeserializeSettings_MigratesLegacyEnginesAndModelSizesToAnyder(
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
        try
        {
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
        finally
        {
            UnregisterSettings(settings);
        }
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
    public void DeserializeSettings_IgnoresRemovedUseInternalAddressAndDoesNotReserializeIt()
    {
        const string yaml = """
            ui_settings:
              is_tos_displayed: false
            chat_ui_settings:
              font: KoPubWorld Dotum
            translator_settings:
              translator_engine: Papago
              use_internal_address: true
            channel_settings:
              preset_name: Default
            """;

        var settings = IronworksSettings.DeserializeSettings(yaml);
        var serialized = IronworksSettings.SerializeSettings(settings);

        Assert.Equal(TranslatorEngine.Papago, settings.TranslatorSettings!.TranslatorEngine);
        Assert.DoesNotContain("use_internal_address", serialized, StringComparison.OrdinalIgnoreCase);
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
    [InlineData("Radeon(TM) Graphics", LocalModelDevicePriority.Vulkan)]
    [InlineData("Intel Arc A770 Graphics", LocalModelDevicePriority.Vulkan)]
    [InlineData("Microsoft Basic Render Driver", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void LocalModelDevicePrioritySelector_RecommendsBackendFromAdapterName(
        string? adapterName,
        LocalModelDevicePriority? expectedPriority)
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
    public void TranslatorSettings_NullDeeplApiKeysNormalizesToEmptyList_AndCollectionListenerRespectsSuppressAutoSave()
    {
        using var tempDirectory = new TempDirectoryScope("ironworks-settings");
        var suppressedPath = tempDirectory.FilePath("suppressed.yaml");
        var activePath = tempDirectory.FilePath("active.yaml");
        var previousSettings = IronworksSettings.Instance;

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
        try
        {
            IronworksSettings.NormalizeSettings(settings, LocalModelDevicePriority.Cuda);

            Assert.NotNull(settings.TranslatorSettings!.DeeplApiKeys);
            Assert.Empty(settings.TranslatorSettings.DeeplApiKeys!);
            settings.TranslatorSettings.InitializeCollectionListeners();
            settings.TranslatorSettings.InitializeCollectionListeners();

            IronworksSettings.Instance = settings;
            IronworksSettings.FlushPendingSave(tempDirectory.FilePath("drain.yaml"));

            using (IronworksSettings.SuppressAutoSave())
            {
                settings.TranslatorSettings.DeeplApiKeys!.Add("suppressed-key");
            }

            IronworksSettings.FlushPendingSave(suppressedPath);
            Assert.False(File.Exists(suppressedPath));

            settings.TranslatorSettings.DeeplApiKeys!.Add("persisted-key");
            IronworksSettings.FlushPendingSave(activePath);
            Assert.True(File.Exists(activePath));
            var saved = File.ReadAllText(activePath);
            Assert.Contains("persisted-key", saved);
        }
        finally
        {
            IronworksSettings.Instance = previousSettings;
            UnregisterSettings(settings);
        }
    }

    [Fact]
    public void FlushPendingSave_WriteFailure_KeepsPendingChangeForRetry()
    {
        using var tempDirectory = new TempDirectoryScope("ironworks-settings");
        // A regular file used as a parent directory makes the settings write fail deterministically.
        var blockingFile = tempDirectory.FilePath("not-a-directory");
        File.WriteAllText(blockingFile, string.Empty);
        var failingPath = Path.Combine(blockingFile, "settings.yaml");
        var validPath = tempDirectory.FilePath("settings.yaml");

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

        try
        {
            IronworksSettings.EnqueuePendingSave(settings);
            IronworksSettings.FlushPendingSave(failingPath);

            IronworksSettings.FlushPendingSave(validPath);
            Assert.True(File.Exists(validPath));
            Assert.Contains("preset_name: Retry", File.ReadAllText(validPath));

            File.Delete(validPath);
            IronworksSettings.FlushPendingSave(validPath);
            Assert.False(File.Exists(validPath));
        }
        finally
        {
            UnregisterSettings(settings);
        }
    }

    private static void UnregisterSettings(IronworksSettings settings)
    {
        if (settings.UiSettings != null)
        {
            WeakReferenceMessenger.Default.UnregisterAll(settings.UiSettings);
        }

        if (settings.ChatUiSettings != null)
        {
            WeakReferenceMessenger.Default.UnregisterAll(settings.ChatUiSettings);
        }

        if (settings.TranslatorSettings != null)
        {
            WeakReferenceMessenger.Default.UnregisterAll(settings.TranslatorSettings);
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

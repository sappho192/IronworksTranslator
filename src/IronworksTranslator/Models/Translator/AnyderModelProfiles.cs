using IronworksTranslator.Models.Enums;
using System.IO;

namespace IronworksTranslator.Models.Translator
{
    public static class AnyderModelProfiles
    {
        public const AnyderModelTier DefaultTier = AnyderModelTier.Anyder_E2B;
        public const AnyderModelTier EmergencyFallbackTier = AnyderModelTier.Anyder_1B;

        private static readonly TranslationLanguageCode[] AllLanguages =
        [
            TranslationLanguageCode.Japanese,
            TranslationLanguageCode.English,
            TranslationLanguageCode.German,
            TranslationLanguageCode.French,
            TranslationLanguageCode.Korean,
        ];

        private static readonly LocalModelProfile[] Profiles =
        [
            new(
                Id: "anyder-1b-v0.1",
                DisplayName: "Anyder 1B v0.1 (Q8_0)",
                DirectoryName: "anyder-1b-v0.1",
                Repository: "sappho192/anyder-1b-v0.1",
                FileName: "anyder-1b-v0.1.Q8_0.gguf",
                FileSize: 1069305088L,
                Sha256: "85bee334a6977667b3aeb52f820cfe92b8b1df997aaa4a162c75e7043d4fa63f",
                EstimatedMemoryGb: 1.5,
                SupportedLanguages: AllLanguages,
                NoteKey: "settings.translator.engine.anyder.note.1b",
                AnyderTier: AnyderModelTier.Anyder_1B,
                FallbackFamily: LocalModelFallbackFamily.Small_1B,
                AllowTemporaryFallback: false,
                SupportsGlossaryPrompt: true,
                SupportsStylePrompt: true,
                EstimatedCpuMemoryGb: 1.5),
            new(
                Id: "anyder-e2b-v0.1",
                DisplayName: "Anyder E2B v0.1 (Q5_K_M)",
                DirectoryName: "anyder-e2b-v0.1",
                Repository: "sappho192/anyder-e2b-v0.1",
                FileName: "anyder-e2b-v0.1.Q5_K_M.gguf",
                FileSize: 3011133152L,
                Sha256: "c5fda1367962021bd1ead9bafd1d55c95ff77b6017fe302cafd21f569e7086ae",
                EstimatedMemoryGb: 2.2,
                SupportedLanguages: AllLanguages,
                NoteKey: "settings.translator.engine.anyder.note.e2b",
                AnyderTier: AnyderModelTier.Anyder_E2B,
                FallbackFamily: LocalModelFallbackFamily.Medium_4B,
                AllowTemporaryFallback: false,
                SupportsGlossaryPrompt: true,
                SupportsStylePrompt: true,
                EstimatedCpuMemoryGb: 3.4),
            new(
                Id: "anyder-e4b-v0.1",
                DisplayName: "Anyder E4B v0.1 (Q6_K)",
                DirectoryName: "anyder-e4b-v0.1",
                Repository: "sappho192/anyder-e4b-v0.1",
                FileName: "anyder-e4b-v0.1.Q6_K.gguf",
                FileSize: 5445393312L,
                Sha256: "3ef780e42d817d86f56606c61cc5c80bddb2a6753c239e4ad2e4989643b79716",
                EstimatedMemoryGb: 4.3,
                SupportedLanguages: AllLanguages,
                NoteKey: "settings.translator.engine.anyder.note.e4b",
                AnyderTier: AnyderModelTier.Anyder_E4B,
                FallbackFamily: LocalModelFallbackFamily.Medium_4B,
                AllowTemporaryFallback: false,
                SupportsGlossaryPrompt: true,
                SupportsStylePrompt: true,
                EstimatedCpuMemoryGb: 5.9),
        ];

        public static IReadOnlyList<LocalModelProfile> All => Profiles;

        public static IReadOnlyList<LocalModelProfile> Retired => RetiredLocalModelProfiles.All;

        public static IEnumerable<LocalModelProfile> AllKnown => Profiles.Concat(RetiredLocalModelProfiles.All);

        public static IReadOnlyList<AnyderModelTier> SelectableTiers { get; } =
        [
            AnyderModelTier.Anyder_1B,
            AnyderModelTier.Anyder_E2B,
            AnyderModelTier.Anyder_E4B,
        ];

        public static LocalModelProfile Default => Get(DefaultTier);

        public static LocalModelProfile EmergencyFallback => Get(EmergencyFallbackTier);

        public static LocalModelProfile Get(AnyderModelTier tier)
        {
            var resolvedTier = NormalizeTier(tier);
            return Profiles.First(profile => profile.AnyderTier == resolvedTier);
        }

        public static bool IsSupported(AnyderModelTier tier)
        {
            return Profiles.Any(profile => profile.AnyderTier == tier);
        }

        public static AnyderModelTier NormalizeTier(AnyderModelTier tier)
        {
            return IsSupported(tier) ? tier : DefaultTier;
        }

        public static AnyderModelTier MapLegacyModelSizeToTier(MiLMMTModelSize legacySize)
        {
            return legacySize switch
            {
                MiLMMTModelSize.Ironworks_1B
                    or MiLMMTModelSize.MiLMMT_1B
                    or MiLMMTModelSize.MiLMMT_1B_Compact => AnyderModelTier.Anyder_1B,
                MiLMMTModelSize.Ironworks_4B
                    or MiLMMTModelSize.MiLMMT_4B
                    or MiLMMTModelSize.MiLMMT_12B => AnyderModelTier.Anyder_E2B,
                _ => DefaultTier,
            };
        }

        public static MiLMMTModelSize MapTierToLegacyModelSize(AnyderModelTier tier)
        {
            return tier switch
            {
                AnyderModelTier.Anyder_1B => MiLMMTModelSize.MiLMMT_1B,
                _ => MiLMMTModelSize.MiLMMT_4B,
            };
        }

        public static int GetSelectableTierIndex(AnyderModelTier tier)
        {
            for (var i = 0; i < SelectableTiers.Count; i++)
            {
                if (SelectableTiers[i] == tier)
                {
                    return i;
                }
            }

            return 0;
        }

        public static IReadOnlyList<LocalModelProfile> GetDownloadedRetiredProfiles(
            Func<LocalModelProfile, bool> isAvailable)
        {
            return RetiredLocalModelProfiles.GetDownloadedRetiredProfiles(isAvailable);
        }

        public static IReadOnlyList<LocalModelProfile> GetDownloadedFallbackProfiles(
            Func<LocalModelProfile, bool> isAvailable)
        {
            return RetiredLocalModelProfiles.GetDownloadedFallbackProfiles(isAvailable);
        }

        public static LocalModelProfile? FindTemporaryFallbackProfile(
            LocalModelProfile targetProfile,
            Func<LocalModelProfile, bool> isAvailable)
        {
            return RetiredLocalModelProfiles.FindTemporaryFallbackProfile(targetProfile, isAvailable);
        }

        public static LocalModelProfile? ResolveEffectiveProfile(
            LocalModelProfile targetProfile,
            Func<LocalModelProfile, bool> isAvailable)
        {
            ArgumentNullException.ThrowIfNull(targetProfile);
            ArgumentNullException.ThrowIfNull(isAvailable);

            if (isAvailable(targetProfile))
            {
                return targetProfile;
            }

            return FindTemporaryFallbackProfile(targetProfile, isAvailable);
        }

        public static LocalModelProfile GetCurrent()
        {
            var settings = Models.Settings.IronworksSettings.Instance?.TranslatorSettings;
            var tier = settings?.AnyderModelTier ?? DefaultTier;
            return Get(tier);
        }

        public static LocalModelProfile GetEffectiveCurrent()
        {
            var current = GetCurrent();
            return ResolveEffectiveProfile(current, profile => File.Exists(profile.FilePath))
                ?? current;
        }

        public static LocalModelProfile? GetEffectiveProfileForEngine(TranslatorEngine engine)
        {
            return engine == TranslatorEngine.Anyder
                ? GetEffectiveCurrent()
                : null;
        }
    }
}

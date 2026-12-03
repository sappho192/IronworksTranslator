using IronworksTranslator.Models.Enums;
using IronworksTranslator.Utils;
using System.IO;

namespace IronworksTranslator.Models.Translator
{
    public enum LocalModelFallbackFamily
    {
        Small_1B = 0,
        Medium_4B = 1,
    }

    public sealed record LocalModelProfile(
        string Id,
        string DisplayName,
        string DirectoryName,
        string Repository,
        string FileName,
        long FileSize,
        string Sha256,
        double EstimatedMemoryGb,
        IReadOnlyList<TranslationLanguageCode> SupportedLanguages,
        string NoteKey,
        AnyderModelTier? AnyderTier = null,
        LocalModelFallbackFamily FallbackFamily = LocalModelFallbackFamily.Small_1B,
        bool AllowTemporaryFallback = false,
        bool SupportsGlossaryPrompt = true,
        bool SupportsStylePrompt = true,
        double? EstimatedCpuMemoryGb = null)
    {
        public string DirectoryPath => Path.IsPathRooted(DirectoryName)
            ? DirectoryName
            : Path.Combine(AppPaths.ModelDirectory, DirectoryName);

        public string FilePath => Path.Combine(DirectoryPath, FileName);

        public string DownloadUrl => $"https://huggingface.co/{Repository}/resolve/main/{FileName}";

        public bool Supports(TranslationLanguageCode language) => SupportedLanguages.Contains(language);

        public double GetEstimatedMemoryGb(LocalModelDevicePriority devicePriority) =>
            devicePriority == LocalModelDevicePriority.Cpu
                ? EstimatedCpuMemoryGb ?? EstimatedMemoryGb
                : EstimatedMemoryGb;

        public string SupportedLanguageNames => string.Join(", ", SupportedLanguages.Select(language => language switch
        {
            TranslationLanguageCode.Japanese => "日本語",
            TranslationLanguageCode.English => "English",
            TranslationLanguageCode.German => "Deutsch",
            TranslationLanguageCode.French => "Français",
            TranslationLanguageCode.Korean => "한국어",
            _ => language.ToString(),
        }));
    }
}

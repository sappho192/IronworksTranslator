using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using Serilog;

namespace IronworksTranslator.Services
{
    internal enum StartupMiLMMTUpgradeAction
    {
        None,
        UpgradeFromLegacyFallback,
        DownloadMissingModel,
    }

    internal sealed record StartupMiLMMTUpgradePlan(
        StartupMiLMMTUpgradeAction Action,
        LocalModelProfile? TargetProfile,
        IReadOnlyList<LocalModelProfile> LegacyFallbackProfiles)
    {
        public static StartupMiLMMTUpgradePlan None { get; } = new(
            StartupMiLMMTUpgradeAction.None,
            null,
            Array.Empty<LocalModelProfile>());
    }

    internal sealed class StartupMiLMMTUpgradePrompt
    {
        private int _isShowing;

        internal static StartupMiLMMTUpgradePlan Evaluate(
            TranslatorEngine activeEngine,
            LocalModelProfile targetProfile,
            Func<LocalModelProfile, bool> isAvailable)
        {
            ArgumentNullException.ThrowIfNull(targetProfile);
            ArgumentNullException.ThrowIfNull(isAvailable);

            if (activeEngine != TranslatorEngine.Anyder || isAvailable(targetProfile))
            {
                return StartupMiLMMTUpgradePlan.None;
            }

            var legacyFallbacks = AnyderModelProfiles.GetDownloadedFallbackProfiles(isAvailable);
            if (legacyFallbacks.Count > 0)
            {
                return new StartupMiLMMTUpgradePlan(
                    StartupMiLMMTUpgradeAction.UpgradeFromLegacyFallback,
                    targetProfile,
                    legacyFallbacks);
            }

            return new StartupMiLMMTUpgradePlan(
                StartupMiLMMTUpgradeAction.DownloadMissingModel,
                targetProfile,
                Array.Empty<LocalModelProfile>());
        }

        internal async Task RunIfNeededAsync(
            TranslatorEngine activeEngine,
            LocalModelProfile targetProfile,
            Func<LocalModelProfile, bool> isAvailable,
            Func<LocalModelProfile, IReadOnlyList<LocalModelProfile>, Task<bool>> confirmUpgradeFromLegacy,
            Func<LocalModelProfile, Task<bool>> confirmMissingModelDownload,
            Func<LocalModelProfile, bool> downloadModel,
            Func<IReadOnlyList<LocalModelProfile>, long, Task<bool>> confirmLegacyCleanup,
            Func<IReadOnlyList<LocalModelProfile>, Task> deleteLegacyProfiles,
            Action fallbackToPapago,
            Func<LocalModelProfile, long>? getInstalledBytes = null)
        {
            if (Interlocked.Exchange(ref _isShowing, 1) != 0)
            {
                return;
            }

            try
            {
                var plan = Evaluate(activeEngine, targetProfile, isAvailable);
                if (plan.Action == StartupMiLMMTUpgradeAction.None || plan.TargetProfile == null)
                {
                    return;
                }

                if (plan.Action == StartupMiLMMTUpgradeAction.UpgradeFromLegacyFallback)
                {
                    var shouldDownload = await confirmUpgradeFromLegacy(plan.TargetProfile, plan.LegacyFallbackProfiles);
                    if (!shouldDownload)
                    {
                        Log.Information(
                            "User postponed local model upgrade for {TargetModel}; continuing with temporary legacy fallback.",
                            plan.TargetProfile.DisplayName);
                        return;
                    }

                    if (!downloadModel(plan.TargetProfile))
                    {
                        Log.Warning(
                            "Local model upgrade download for {TargetModel} did not complete; continuing with temporary legacy fallback.",
                            plan.TargetProfile.DisplayName);
                        return;
                    }

                    await PromptLegacyCleanupIfNeededAsync(
                        isAvailable,
                        confirmLegacyCleanup,
                        deleteLegacyProfiles,
                        getInstalledBytes);
                    return;
                }

                if (plan.Action == StartupMiLMMTUpgradeAction.DownloadMissingModel)
                {
                    var shouldDownload = await confirmMissingModelDownload(plan.TargetProfile);
                    if (!shouldDownload || !downloadModel(plan.TargetProfile))
                    {
                        Log.Information(
                            "Local model {TargetModel} is unavailable after startup prompt; falling back to Papago.",
                            plan.TargetProfile.DisplayName);
                        fallbackToPapago();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to run startup local model upgrade prompt.");
            }
            finally
            {
                Interlocked.Exchange(ref _isShowing, 0);
            }
        }

        internal static async Task PromptLegacyCleanupIfNeededAsync(
            Func<LocalModelProfile, bool> isAvailable,
            Func<IReadOnlyList<LocalModelProfile>, long, Task<bool>> confirmLegacyCleanup,
            Func<IReadOnlyList<LocalModelProfile>, Task> deleteLegacyProfiles,
            Func<LocalModelProfile, long>? getInstalledBytes = null)
        {
            var remainingLegacy = AnyderModelProfiles.GetDownloadedFallbackProfiles(isAvailable);
            if (remainingLegacy.Count == 0)
            {
                return;
            }

            var sizeResolver = getInstalledBytes ?? GetInstalledFileBytes;
            var totalBytes = remainingLegacy.Sum(sizeResolver);
            if (await confirmLegacyCleanup(remainingLegacy, totalBytes))
            {
                await deleteLegacyProfiles(remainingLegacy);
            }
        }

        internal static Task DeleteModelFileAsync(
            LocalModelProfile profile,
            Func<string, Task> unloadIfLoadedAsync)
        {
            return MiLMMTModelStorageService.DeleteModelFileAsync(profile, unloadIfLoadedAsync);
        }

        internal static long GetInstalledFileBytes(LocalModelProfile profile)
        {
            return MiLMMTModelStorageService.GetInstalledFileBytes(profile);
        }
    }
}

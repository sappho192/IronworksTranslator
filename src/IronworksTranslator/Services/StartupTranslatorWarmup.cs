using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils.Translator;
using Serilog;
using System.Diagnostics;
using System.IO;

namespace IronworksTranslator.Services
{
    internal sealed record TranslatorWarmupTarget(
        TranslatorEngine Engine,
        TranslationLanguageCode SourceLanguage,
        TranslationLanguageCode TargetLanguage,
        string SampleText);

    internal static class StartupTranslatorWarmup
    {
        internal static TranslatorWarmupTarget? CreateTarget(
            TranslatorEngine engine,
            ClientLanguage clientLanguage,
            Func<bool> hasAvailableLocalModel)
        {
            switch (engine)
            {
                case TranslatorEngine.Anyder:
                    if (!hasAvailableLocalModel())
                    {
                        return null;
                    }
                    break;

                case TranslatorEngine.Papago:
                    break;

                default:
                    // DeepL API has no local cold start and consumes user API quota.
                    return null;
            }

            var targetLanguage = (TranslationLanguageCode)clientLanguage;
            var (sourceLanguage, sampleText) = targetLanguage == TranslationLanguageCode.Japanese
                ? (TranslationLanguageCode.English, "Hello")
                : (TranslationLanguageCode.Japanese, "こんにちは");

            return new TranslatorWarmupTarget(engine, sourceLanguage, targetLanguage, sampleText);
        }

        internal static async Task RunAsync(
            TranslatorEngine engine,
            ClientLanguage clientLanguage,
            Func<bool> hasAvailableLocalModel,
            Func<TranslatorWarmupTarget, CancellationToken, Task> executeWarmupAsync,
            CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var target = CreateTarget(engine, clientLanguage, hasAvailableLocalModel);
            if (target == null)
            {
                return;
            }

            var stopwatch = Stopwatch.StartNew();
            try
            {
                await executeWarmupAsync(target, cancellationToken).ConfigureAwait(false);
                stopwatch.Stop();
                Log.Information(
                    "Startup translator warmup completed for {Engine} ({SourceLanguage}->{TargetLanguage}) in {ElapsedMs} ms.",
                    target.Engine,
                    target.SourceLanguage,
                    target.TargetLanguage,
                    stopwatch.ElapsedMilliseconds);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Log.Debug("Startup translator warmup canceled during shutdown.");
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Startup translator warmup failed for {Engine}.", target.Engine);
            }
        }

        internal static bool HasAvailableLocalModel(Func<LocalModelProfile, bool>? isFileAvailable = null)
        {
            var current = AnyderModelProfiles.GetCurrent();
            return AnyderModelProfiles.ResolveEffectiveProfile(
                current,
                isFileAvailable ?? (profile => File.Exists(profile.FilePath))) != null;
        }

        internal static Task RunAsync(
            IServiceProvider serviceProvider,
            TranslatorEngine engine,
            ClientLanguage clientLanguage,
            CancellationToken cancellationToken)
        {
            return RunAsync(
                engine,
                clientLanguage,
                () => HasAvailableLocalModel(),
                async (target, ct) =>
                {
                    switch (target.Engine)
                    {
                        case TranslatorEngine.Anyder:
                            if (serviceProvider.GetService(typeof(MiLMMTTranslator)) is MiLMMTTranslator localTranslator)
                            {
                                await localTranslator.TranslateAsync(
                                    target.SampleText,
                                    target.SourceLanguage,
                                    target.TargetLanguage,
                                    MiLMMTTranslationKind.Chat,
                                    ct).ConfigureAwait(false);
                            }
                            break;

                        case TranslatorEngine.Papago:
                            if (serviceProvider.GetService(typeof(PapagoTranslator)) is PapagoTranslator papagoTranslator)
                            {
                                await papagoTranslator.TranslateAsync(
                                    target.SampleText,
                                    target.SourceLanguage,
                                    target.TargetLanguage).ConfigureAwait(false);
                            }
                            break;
                    }
                },
                cancellationToken);
        }
    }
}

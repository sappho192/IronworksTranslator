using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Utils.Translator;
using IronworksTranslator.Utils.Translators;
using Serilog;

namespace IronworksTranslator.Services
{
    public interface ITranslationDispatcher
    {
        TranslatorBase GetTranslator(TranslatorEngine? engineOverride = null);

        Task<string> TranslateAsync(
            string input,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            TranslatorEngine? engineOverride = null,
            MiLMMTTranslationKind requestKind = MiLMMTTranslationKind.Manual,
            string? speakerName = null,
            CancellationToken cancellationToken = default);
    }

    public sealed class TranslationDispatcher : ITranslationDispatcher
    {
        private readonly PapagoTranslator _papagoTranslator;
        private readonly DeepLAPITranslator _deepLTranslator;
        private readonly MiLMMTTranslator _miLMMTTranslator;

        public TranslationDispatcher(
            PapagoTranslator papagoTranslator,
            DeepLAPITranslator deepLTranslator,
            MiLMMTTranslator miLMMTTranslator)
        {
            _papagoTranslator = papagoTranslator;
            _deepLTranslator = deepLTranslator;
            _miLMMTTranslator = miLMMTTranslator;
        }

        public TranslatorBase GetTranslator(TranslatorEngine? engineOverride = null)
        {
            var engine = engineOverride
                ?? IronworksSettings.Instance?.TranslatorSettings?.TranslatorEngine
                ?? TranslatorEngine.Papago;

            return engine switch
            {
                TranslatorEngine.DeepL_API => _deepLTranslator,
                TranslatorEngine.MiLMMT => _miLMMTTranslator,
                _ => _papagoTranslator,
            };
        }

        public async Task<string> TranslateAsync(
            string input,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            TranslatorEngine? engineOverride = null,
            MiLMMTTranslationKind requestKind = MiLMMTTranslationKind.Manual,
            string? speakerName = null,
            CancellationToken cancellationToken = default)
        {
            var engine = engineOverride
                ?? IronworksSettings.Instance?.TranslatorSettings?.TranslatorEngine
                ?? TranslatorEngine.Papago;

            Log.Debug(
                "Dispatching translation. Engine: {Engine}, Kind: {Kind}, Source: {SourceLanguage}, Target: {TargetLanguage}, Length: {Length}",
                engine,
                requestKind,
                sourceLanguage,
                targetLanguage,
                input.Length);

            if (!Enum.IsDefined(engine))
            {
                Log.Warning("Unknown translator engine {TranslatorEngine}. Returning original input.", engine);
                return input;
            }

            return engine switch
            {
                TranslatorEngine.Papago => await _papagoTranslator
                    .TranslateAsync(input, sourceLanguage, targetLanguage)
                    .ConfigureAwait(false),
                TranslatorEngine.DeepL_API => await _deepLTranslator
                    .TranslateAsync(input, sourceLanguage, targetLanguage)
                    .ConfigureAwait(false),
                TranslatorEngine.MiLMMT => await _miLMMTTranslator
                    .TranslateAsync(
                        input,
                        sourceLanguage,
                        targetLanguage,
                        requestKind,
                        cancellationToken,
                        speakerName)
                    .ConfigureAwait(false),
                _ => input,
            };
        }
    }
}

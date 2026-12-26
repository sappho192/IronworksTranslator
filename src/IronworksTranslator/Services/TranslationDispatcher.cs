using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils.Translator;
using IronworksTranslator.Utils.Translators;
using Serilog;

namespace IronworksTranslator.Services
{
    public readonly record struct TranslationBatchRequest(
        string Input,
        TranslationLanguageCode SourceLanguage,
        TranslationLanguageCode TargetLanguage,
        MiLMMTTranslationKind RequestKind = MiLMMTTranslationKind.Chat,
        string? SpeakerName = null);

    public interface ITranslationDispatcher
    {
        TranslatorBase GetTranslator(TranslatorEngine? engineOverride = null);

        Task<TranslationResult?> TranslateWithSourceAsync(
            TranslationBatchRequest request, TranslatorEngine engine, CancellationToken cancellationToken = default);

        Task<string> TranslateAsync(
            string input,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            TranslatorEngine? engineOverride = null,
            MiLMMTTranslationKind requestKind = MiLMMTTranslationKind.Manual,
            string? speakerName = null,
            CancellationToken cancellationToken = default);

        Task<IReadOnlyList<string>> TranslateBatchAsync(
            IReadOnlyList<TranslationBatchRequest> requests,
            TranslatorEngine? engineOverride = null,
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
                TranslatorEngine.Anyder => _miLMMTTranslator,
                _ => _papagoTranslator,
            };
        }

        // DeepL makes its own same-language decision using the request's auto-detect setting.
        internal static bool ShouldDispatch(TranslatorEngine engine, TranslationLanguageCode source, TranslationLanguageCode target) =>
            engine == TranslatorEngine.DeepL_API || source != target;

        public async Task<TranslationResult?> TranslateWithSourceAsync(
            TranslationBatchRequest request, TranslatorEngine engine, CancellationToken cancellationToken = default)
        {
            if (!ShouldDispatch(engine, request.SourceLanguage, request.TargetLanguage))
                return null;

            if (engine == TranslatorEngine.DeepL_API)
            {
                return await _deepLTranslator.TranslateWithSourceAsync(
                    request.Input, request.SourceLanguage, request.TargetLanguage).ConfigureAwait(false);
            }

            var text = await TranslateAsync(request.Input, request.SourceLanguage, request.TargetLanguage,
                engine, request.RequestKind, request.SpeakerName, cancellationToken).ConfigureAwait(false);
            return new TranslationResult(text, request.SourceLanguage);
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
                TranslatorEngine.Anyder => await _miLMMTTranslator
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

        public async Task<IReadOnlyList<string>> TranslateBatchAsync(
            IReadOnlyList<TranslationBatchRequest> requests,
            TranslatorEngine? engineOverride = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(requests);

            if (requests.Count == 0)
            {
                return [];
            }

            if (requests.Count == 1)
            {
                var req = requests[0];
                var single = await TranslateAsync(
                    req.Input,
                    req.SourceLanguage,
                    req.TargetLanguage,
                    engineOverride,
                    req.RequestKind,
                    req.SpeakerName,
                    cancellationToken).ConfigureAwait(false);
                return [single];
            }

            var engine = engineOverride
                ?? IronworksSettings.Instance?.TranslatorSettings?.TranslatorEngine
                ?? TranslatorEngine.Papago;

            if (!Enum.IsDefined(engine))
            {
                Log.Warning("Unknown translator engine {TranslatorEngine}. Returning original batch inputs.", engine);
                return requests.Select(r => r.Input).ToArray();
            }

            if (engine == TranslatorEngine.Anyder)
            {
                var milmmtRequests = new MiLMMTTranslationRequest[requests.Count];
                for (var i = 0; i < requests.Count; i++)
                {
                    var req = requests[i];
                    milmmtRequests[i] = new MiLMMTTranslationRequest(
                        req.Input,
                        req.SourceLanguage,
                        req.TargetLanguage,
                        req.RequestKind,
                        req.SpeakerName);
                }

                return await _miLMMTTranslator
                    .TranslateBatchAsync(milmmtRequests, cancellationToken)
                    .ConfigureAwait(false);
            }

            var outputs = new string[requests.Count];
            for (var i = 0; i < requests.Count; i++)
            {
                var req = requests[i];
                outputs[i] = await TranslateAsync(
                    req.Input,
                    req.SourceLanguage,
                    req.TargetLanguage,
                    engine,
                    req.RequestKind,
                    req.SpeakerName,
                    cancellationToken).ConfigureAwait(false);
            }

            return outputs;
        }
    }
}

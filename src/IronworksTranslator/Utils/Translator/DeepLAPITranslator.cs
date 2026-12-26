using IronworksTranslator.Models.Enums;
using IronworksTranslator.Utils.Translators;
using DeepL;
using IronworksTranslator.Models.Settings;
using Serilog;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils.Aspect;

namespace IronworksTranslator.Utils.Translator
{
    public sealed class DeepLAPITranslator : TranslatorBase, IDisposable
    {
        private readonly TranslationLanguageCode[] translationLanguages = [
            TranslationLanguageCode.Japanese, TranslationLanguageCode.English,
            TranslationLanguageCode.German, TranslationLanguageCode.French,
            TranslationLanguageCode.Korean
        ];
        public override TranslationLanguageCode[] SupportedSourceLanguages => translationLanguages;
        public override TranslationLanguageCode[] SupportedTargetLanguages => translationLanguages;

        private readonly SemaphoreSlim clientLock = new(1, 1);
        private readonly CancellationTokenSource disposeCts = new();
        private DeepL.Translator? translator;
        private string? activeApiKey;
        private int currentApiKeyIndex;
        private int disposed;
        private readonly Func<HttpClientAndDisposeFlag>? clientFactory;

        public DeepLAPITranslator() { }

        internal DeepLAPITranslator(Func<HttpClientAndDisposeFlag> clientFactory)
        {
            this.clientFactory = clientFactory;
        }

        public override string Translate(string input, TranslationLanguageCode sourceLanguage, TranslationLanguageCode targetLanguage)
        {
            // Run on the thread pool so synchronous callers on the UI thread cannot deadlock.
            return Task.Run(() => TranslateAsync(input, sourceLanguage, targetLanguage)).GetAwaiter().GetResult();
        }

        public override async Task<string> TranslateAsync(string input, TranslationLanguageCode sourceLanguage, TranslationLanguageCode targetLanguage) =>
            (await TranslateWithSourceAsync(input, sourceLanguage, targetLanguage).ConfigureAwait(false))?.Text ?? input;

        internal static TranslationResult FromDetectedLanguage(string text, string? detectedCode)
        {
            var code = detectedCode?.Split('-')[0];
            var language = TranslationLanguageList.DeepL.FirstOrDefault(
                item => string.Equals(item.WebCode, code, StringComparison.OrdinalIgnoreCase));
            return new TranslationResult(text, language?.Code);
        }

        internal async Task<TranslationResult?> TranslateWithSourceAsync(
            string input, TranslationLanguageCode sourceLanguage, TranslationLanguageCode targetLanguage)
        {
            var autoDetect = IronworksSettings.Instance?.TranslatorSettings?.DeeplAutoSourceLanguage == true;
            if (string.IsNullOrWhiteSpace(input) || (!autoDetect && sourceLanguage == targetLanguage))
            {
                return null;
            }

            if (Volatile.Read(ref disposed) != 0)
            {
                return null;
            }

            if (!SupportedSourceLanguages.Contains(sourceLanguage))
            {
                Log.Error("Unsupported sourceLanguage");
                return null;
            }
            if (!SupportedTargetLanguages.Contains(targetLanguage))
            {
                Log.Error("Unsupported targetLanguage");
                return null;
            }

            return await RequestTranslateAsync(input, sourceLanguage, targetLanguage, autoDetect, disposeCts.Token).ConfigureAwait(false);
        }

        private async Task<TranslationResult?> RequestTranslateAsync(
            string input,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            bool autoDetect,
            CancellationToken cancellationToken)
        {
            var lockAcquired = false;
            try
            {
                await clientLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                lockAcquired = true;

                if (Volatile.Read(ref disposed) != 0)
                {
                    return null;
                }

                var keys = GetConfiguredApiKeys();
                if (keys.Count == 0)
                {
                    ResetClientLocked();
                    Log.Warning("DeepL translation requested, but no DeepL API key is configured.");
                    ReportTranslationFailed();
                    return null;
                }

                // If the active key was removed from settings, discard the stale client.
                if (translator != null && (activeApiKey == null || !keys.Contains(activeApiKey, StringComparer.Ordinal)))
                {
                    ResetClientLocked();
                    currentApiKeyIndex = 0;
                }

                var sourceCode = autoDetect
                    ? null
                    : GetSourceLanguageCode(sourceLanguage);
                var targetCode = GetTargetLanguageCode(targetLanguage);
                if (string.IsNullOrEmpty(targetCode))
                {
                    Log.Error("Unsupported DeepL target language: {TargetLanguage}", targetLanguage);
                    return null;
                }

                for (var attempt = 0; attempt < 2; attempt++)
                {
                    if (translator == null)
                    {
                        var initialized = await InitTranslatorLockedAsync(testApi: true, keys, cancellationToken).ConfigureAwait(false);
                        if (!initialized || translator == null)
                        {
                            ReportTranslationFailed();
                            return null;
                        }
                    }

                    try
                    {
                        var translated = await translator.TranslateTextAsync(
                            text: input,
                            sourceLanguageCode: sourceCode,
                            targetLanguageCode: targetCode,
                            cancellationToken: cancellationToken).ConfigureAwait(false);
                        ReportTranslationSucceeded();
                        return autoDetect
                            ? FromDetectedLanguage(translated.Text, translated.DetectedSourceLanguageCode)
                            : new TranslationResult(translated.Text, sourceLanguage);
                    }
                    catch (Exception ex) when (ex is AuthorizationException or QuotaExceededException)
                    {
                        Log.Warning(
                            ex,
                            "DeepL API key {ApiKey} failed with {ExceptionType}; rotating to next key if available.",
                            MaskApiKey(activeApiKey),
                            ex.GetType().Name);
                        ResetClientLocked();
                        if (!TryGetNextApiKeyIndex(currentApiKeyIndex, keys.Count, attempt, out currentApiKeyIndex))
                        {
                            ReportTranslationFailed(ex);
                            return null;
                        }
                    }
                }

                ReportTranslationFailed();
                return null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error translating with DeepL. SourceLanguage: {SourceLanguage}, TargetLanguage: {TargetLanguage}", sourceLanguage, targetLanguage);
                ReportTranslationFailed(ex);
                return null;
            }
            finally
            {
                if (lockAcquired)
                {
                    clientLock.Release();
                }
            }
        }

        internal static bool TryGetNextApiKeyIndex(int currentIndex, int keyCount, int attempt, out int nextIndex)
        {
            if (attempt >= 1 || keyCount <= 1)
            {
                nextIndex = currentIndex;
                return false;
            }

            var normalizedIndex = currentIndex < 0 || currentIndex >= keyCount ? 0 : currentIndex;
            nextIndex = (normalizedIndex + 1) % keyCount;
            return true;
        }

        [TraceMethod]
        public bool InitTranslator(bool testApi = false)
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                return false;
            }

            return Task.Run(() => InitTranslatorAsync(testApi, disposeCts.Token)).GetAwaiter().GetResult();
        }

        public async Task<bool> InitTranslatorAsync(bool testApi = false, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                return false;
            }

            var lockAcquired = false;
            try
            {
                await clientLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                lockAcquired = true;

                if (Volatile.Read(ref disposed) != 0)
                {
                    return false;
                }

                var keys = GetConfiguredApiKeys();
                return await InitTranslatorLockedAsync(testApi, keys, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Unexpected error while initializing DeepL translator.");
                return false;
            }
            finally
            {
                if (lockAcquired)
                {
                    clientLock.Release();
                }
            }
        }

        private async Task<bool> InitTranslatorLockedAsync(
            bool testApi,
            IReadOnlyList<string> keys,
            CancellationToken cancellationToken)
        {
            // Log only: this runs on the translation path, and a modal dialog per request would pile up
            // during an outage and block the automatic engine fallback until the user dismisses it.
            if (keys.Count == 0)
            {
                ResetClientLocked();
                currentApiKeyIndex = 0;
                Log.Warning("DeepL translation requested, but no DeepL API key is configured.");
                return false;
            }

            if (currentApiKeyIndex < 0 || currentApiKeyIndex >= keys.Count)
            {
                currentApiKeyIndex = 0;
            }

            var startIndex = currentApiKeyIndex;
            for (var offset = 0; offset < keys.Count; offset++)
            {
                var candidateIndex = (startIndex + offset) % keys.Count;
                var apiKey = keys[candidateIndex];
                var options = new TranslatorOptions
                {
                    appInfo = new AppInfo
                    {
                        AppName = "IronworksTranslator",
                        AppVersion = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0"
                    }
                };

                if (clientFactory != null)
                    options.ClientFactory = clientFactory;

                DeepL.Translator candidate;
                try
                {
                    candidate = new DeepL.Translator(apiKey, options);
                }
                catch (ArgumentException ex)
                {
                    Log.Error(ex, "Invalid DeepL API key {ApiKey}", MaskApiKey(apiKey));
                    continue;
                }

                if (!testApi)
                {
                    ResetClientLocked();
                    translator = candidate;
                    activeApiKey = apiKey;
                    currentApiKeyIndex = candidateIndex;
                    return true;
                }

                if (await TestTranslatorAsync(candidate, apiKey, cancellationToken).ConfigureAwait(false))
                {
                    ResetClientLocked();
                    translator = candidate;
                    activeApiKey = apiKey;
                    currentApiKeyIndex = candidateIndex;
                    return true;
                }

                candidate.Dispose();
            }

            ResetClientLocked();
            currentApiKeyIndex = 0;
            return false;
        }

        private static async Task<bool> TestTranslatorAsync(
            DeepL.Translator candidate,
            string apiKey,
            CancellationToken cancellationToken)
        {
            try
            {
                var usage = await candidate.GetUsageAsync(cancellationToken).ConfigureAwait(false);
                if (usage.AnyLimitReached)
                {
                    Log.Warning("DeepL API usage limit reached for key {ApiKey}", MaskApiKey(apiKey));
                    return false;
                }

                var capacity = usage.Character?.Limit;
                var used = usage.Character?.Count;
                Log.Information("DeepL API usage: {Used}/{Capacity}", used, capacity);
                return true;
            }
            catch (AuthorizationException ex)
            {
                Log.Error(ex, "DeepL API key {ApiKey} was rejected", MaskApiKey(apiKey));
                return false;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "DeepL API connectivity/usage check failed for key {ApiKey}", MaskApiKey(apiKey));
                return false;
            }
        }

        private static List<string> GetConfiguredApiKeys()
        {
            var keys = IronworksSettings.Instance?.TranslatorSettings?.DeeplApiKeys;
            if (keys == null || keys.Count == 0)
            {
                return [];
            }

            return keys
                .Where(key => !string.IsNullOrWhiteSpace(key))
                .Select(key => key.Trim())
                .ToList();
        }

        private void ResetClientLocked()
        {
            translator?.Dispose();
            translator = null;
            activeApiKey = null;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            try
            {
                disposeCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            var lockAcquired = false;
            try
            {
                lockAcquired = clientLock.Wait(TimeSpan.FromSeconds(2));
                if (lockAcquired)
                {
                    ResetClientLocked();
                }
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                if (lockAcquired)
                {
                    clientLock.Release();
                }

                disposeCts.Dispose();
            }
        }

        /// <summary>
        /// Keeps enough of the key to tell keys apart in logs without recording the secret.
        /// </summary>
        internal static string MaskApiKey(string? apiKey)
        {
            if (string.IsNullOrEmpty(apiKey) || apiKey.Length <= 8)
            {
                return "****";
            }

            return $"{apiKey[..4]}****{apiKey[^4..]}";
        }

        internal static string? GetSourceLanguageCode(TranslationLanguageCode sourceLanguage)
        {
            foreach (var item in TranslationLanguageList.DeepL)
            {
                if (item.Code == sourceLanguage)
                {
                    return item.WebCode;
                }
            }
            return null;
        }

        internal static string? GetTargetLanguageCode(TranslationLanguageCode targetLanguage)
        {
            if (targetLanguage == TranslationLanguageCode.English)
            {
                // DeepL.net rejects deprecated targetLanguageCode="en"; en-US is required.
                return LanguageCode.EnglishAmerican;
            }

            return GetSourceLanguageCode(targetLanguage);
        }
    }
}

using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Services;
using IronworksTranslator.Utils.Translators;
using LLama;
using LLama.Common;
using LLama.Native;
using Serilog;
using System.IO;
using System.Text;

namespace IronworksTranslator.Utils.Translator
{
    public readonly record struct MiLMMTTranslationRequest(
        string Input,
        TranslationLanguageCode SourceLanguage,
        TranslationLanguageCode TargetLanguage,
        MiLMMTTranslationKind RequestKind = MiLMMTTranslationKind.Chat,
        string? SpeakerName = null);

    public sealed class MiLMMTTranslator : TranslatorBase, IDisposable
    {
        private const int TimeoutSeconds = 30;
        private const int TranslationCacheCapacity = 256;

        // Keep RepeatPenalty neutral (1.0) so prompt tokens like numbers/punctuation
        // are not distorted, while FrequencyPenalty over a short window terminates
        // greedy single-token repetition loops on short exclamations.
        internal const float DefaultRepeatPenalty = 1.0f;
        internal const float DefaultFrequencyPenalty = 0.30f;
        internal const float DefaultPresencePenalty = 0.0f;
        internal const int DefaultPenaltyCount = 16;

        private static readonly string[] StopTokens = ["<end_of_turn>", "<eos>", "</s>"];
        private static readonly object NativeConfigLock = new();
        private static readonly MiLMMTNativeBackendSession NativeBackendSession = new();
        private static bool isNativeConfigured;
        private static LocalModelDevicePriority? configuredDevicePriority;

        private readonly TranslationLanguageCode[] translationLanguages = [
            TranslationLanguageCode.Japanese,
            TranslationLanguageCode.English,
            TranslationLanguageCode.German,
            TranslationLanguageCode.French,
            TranslationLanguageCode.Korean
        ];

        private readonly MiLMMTGlossaryService? glossaryService;
        private readonly SemaphoreSlim inferenceLock = new(1, 1);
        private readonly CancellationTokenSource disposeCts = new();
        private readonly BoundedTranslationCache<TranslationCacheKey> translationCache = new(
            TranslationCacheCapacity,
            TimeSpan.FromMinutes(5));
        private LLamaWeights? weights;
        private MiLMMTInferenceSession? session;
        private string? loadedModelPath;
        private LocalModelDevicePriority? loadedDevicePriority;
        private MiLMMTInferenceProfile? loadedInferenceProfile;
        private Task? startupNativeBackendTask;
        private int disposed;

        public MiLMMTTranslator() : this(null)
        {
        }

        public MiLMMTTranslator(MiLMMTGlossaryService? glossaryService)
        {
            this.glossaryService = glossaryService;
        }

        public KoreanParticleNormalizerMode ParticleNormalizerMode { get; set; } = KoreanParticleNormalizerMode.Active;

        public override TranslationLanguageCode[] SupportedSourceLanguages => translationLanguages;
        public override TranslationLanguageCode[] SupportedTargetLanguages => translationLanguages;

        internal void ConfigureNativeBackendAtStartup()
        {
            if (Volatile.Read(ref disposed) != 0)
            {
                return;
            }

            var requestedPriority = GetDevicePriority();
            var probeTask = Task.Run(() =>
            {
                try
                {
                    _ = ConfigureNativeLibrary(requestedPriority);
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Failed to configure the MiLMMT native backend at startup.");
                }
            });
            Interlocked.CompareExchange(ref startupNativeBackendTask, probeTask, null);
        }

        public override string Translate(
            string input,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage)
        {
            return Translate(
                input,
                sourceLanguage,
                targetLanguage,
                MiLMMTTranslationKind.Manual);
        }

        public string Translate(
            string input,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            MiLMMTTranslationKind requestKind,
            string? speakerName = null)
        {
            // Run on the thread pool so synchronous callers on the UI thread cannot deadlock.
            return Task.Run(() => TranslateAsync(
                input,
                sourceLanguage,
                targetLanguage,
                requestKind,
                cancellationToken: default,
                speakerName: speakerName)).GetAwaiter().GetResult();
        }

        public override async Task<string> TranslateAsync(
            string input,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage)
        {
            return await TranslateAsync(
                input,
                sourceLanguage,
                targetLanguage,
                MiLMMTTranslationKind.Manual).ConfigureAwait(false);
        }

        public async Task<string> TranslateAsync(
            string input,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            MiLMMTTranslationKind requestKind,
            CancellationToken cancellationToken = default,
            string? speakerName = null,
            LocalModelProfile? modelProfileOverride = null)
        {
            if (string.IsNullOrWhiteSpace(input) || sourceLanguage == targetLanguage)
            {
                return input;
            }

            if (Volatile.Read(ref disposed) != 0)
            {
                return input;
            }

            if (!SupportedSourceLanguages.Contains(sourceLanguage))
            {
                Log.Error("Unsupported MiLMMT sourceLanguage: {SourceLanguage}", sourceLanguage);
                return input;
            }

            if (!SupportedTargetLanguages.Contains(targetLanguage))
            {
                Log.Error("Unsupported MiLMMT targetLanguage: {TargetLanguage}", targetLanguage);
                return input;
            }

            var modelProfile = ResolveActiveModelProfile(modelProfileOverride, out var configuredProfile);
            if (modelProfile == null)
            {
                Log.Error("MiLMMT model file does not exist: {ModelPath}", configuredProfile.FilePath);
                return input;
            }

            if (!modelProfile.Supports(sourceLanguage) || !modelProfile.Supports(targetLanguage))
            {
                Log.Warning(
                    "MiLMMT model {ModelName} only supports {SupportedLanguages}; requested {SourceLanguage} -> {TargetLanguage}. Returning original input.",
                    modelProfile.DisplayName,
                    modelProfile.SupportedLanguageNames,
                    sourceLanguage,
                    targetLanguage);
                return input;
            }

            if (modelProfile != configuredProfile
                && !string.Equals(loadedModelPath, modelProfile.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                Log.Information(
                    "Selected MiLMMT model {ConfiguredModel} is not downloaded yet; temporarily using installed fallback model {FallbackModel}.",
                    configuredProfile.DisplayName,
                    modelProfile.DisplayName);
            }

            var inferenceProfile = MiLMMTInferenceProfile.GameSafe;
            var maxTokens = inferenceProfile.GetMaxTokens(requestKind);
            var activeMatcher = glossaryService?.CurrentMatcher;
            var glossaryMatcher = modelProfile.SupportsGlossaryPrompt
                ? activeMatcher
                : null;
            var styleHint = ResolveNpcStyleHint(
                modelProfile,
                requestKind,
                sourceLanguage,
                targetLanguage,
                speakerName,
                activeMatcher);
            var glossaryVersion = glossaryMatcher?.Version
                ?? (styleHint != null ? activeMatcher?.Version : null)
                ?? string.Empty;
            var cacheKey = new TranslationCacheKey(
                modelProfile.Sha256,
                sourceLanguage,
                targetLanguage,
                maxTokens,
                glossaryVersion,
                styleHint ?? string.Empty,
                NormalizeForCache(input));
            if (translationCache.TryGet(cacheKey, out var cachedOutput))
            {
                return cachedOutput;
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposeCts.Token);
            var effectiveToken = linkedCts.Token;

            var pendingProbe = Volatile.Read(ref startupNativeBackendTask);
            if (pendingProbe != null && !pendingProbe.IsCompleted)
            {
                try
                {
                    await pendingProbe.WaitAsync(effectiveToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (effectiveToken.IsCancellationRequested)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }

                    return input;
                }
            }

            var lockAcquired = false;
            try
            {
                await inferenceLock.WaitAsync(effectiveToken).ConfigureAwait(false);
                lockAcquired = true;

                if (Volatile.Read(ref disposed) != 0)
                {
                    return input;
                }

                if (translationCache.TryGet(cacheKey, out cachedOutput))
                {
                    return cachedOutput;
                }

                if (!EnsureInitialized(modelProfile, inferenceProfile))
                {
                    return input;
                }

                var matchedTerms = glossaryMatcher != null
                    ? glossaryMatcher.Match(sourceLanguage, targetLanguage, input)
                    : [];
                if (matchedTerms.Count > 0 || styleHint != null)
                {
                    Log.Debug(
                        "MiLMMT prompt conditioning: {MatchedCount} glossary term(s), style='{StyleHint}' (version: {GlossaryVersion}) for {SourceLanguage} -> {TargetLanguage}.",
                        matchedTerms.Count,
                        styleHint ?? string.Empty,
                        glossaryVersion,
                        sourceLanguage,
                        targetLanguage);
                }

                var prompt = RenderPrompt(sourceLanguage, targetLanguage, input, matchedTerms, styleHint);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(effectiveToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds));
                var activeSession = session!;
                var rawOutput = await Task.Run(
                    () => activeSession.Infer(prompt, maxTokens, timeout.Token, targetLanguage),
                    timeout.Token).ConfigureAwait(false);

                var output = PostProcessOutput(rawOutput, targetLanguage, matchedTerms, ParticleNormalizerMode);
                if (string.IsNullOrWhiteSpace(output))
                {
                    return input;
                }

                if (!string.Equals(output, input, StringComparison.Ordinal))
                {
                    translationCache.Set(cacheKey, output);
                }

                return output;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Log.Debug(
                    "MiLMMT {RequestKind} translation was cancelled before completion.",
                    requestKind);
                throw;
            }
            catch (OperationCanceledException) when (Volatile.Read(ref disposed) != 0)
            {
                return input;
            }
            catch (Exception ex)
            {
                Log.Error(
                    ex,
                    "Error translating with MiLMMT. SourceLanguage: {SourceLanguage}, TargetLanguage: {TargetLanguage}",
                    sourceLanguage,
                    targetLanguage);
                return input;
            }
            finally
            {
                if (lockAcquired)
                {
                    inferenceLock.Release();
                }
            }
        }

        public async Task<IReadOnlyList<string>> TranslateBatchAsync(
            IReadOnlyList<MiLMMTTranslationRequest> requests,
            CancellationToken cancellationToken = default,
            LocalModelProfile? modelProfileOverride = null)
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
                    req.RequestKind,
                    cancellationToken,
                    req.SpeakerName,
                    modelProfileOverride).ConfigureAwait(false);
                return [single];
            }

            var results = new string[requests.Count];
            for (var i = 0; i < requests.Count; i++)
            {
                results[i] = requests[i].Input;
            }

            if (Volatile.Read(ref disposed) != 0)
            {
                return results;
            }

            var hasCandidateRequest = false;
            for (var i = 0; i < requests.Count; i++)
            {
                var req = requests[i];
                if (!string.IsNullOrWhiteSpace(req.Input)
                    && req.SourceLanguage != req.TargetLanguage
                    && SupportedSourceLanguages.Contains(req.SourceLanguage)
                    && SupportedTargetLanguages.Contains(req.TargetLanguage))
                {
                    hasCandidateRequest = true;
                    break;
                }
            }

            if (!hasCandidateRequest)
            {
                return results;
            }

            var modelProfile = ResolveActiveModelProfile(modelProfileOverride, out var configuredProfile);
            if (modelProfile == null)
            {
                Log.Error("MiLMMT model file does not exist: {ModelPath}", configuredProfile.FilePath);
                return results;
            }

            var inferenceProfile = MiLMMTInferenceProfile.GameSafe;
            var activeMatcher = glossaryService?.CurrentMatcher;
            var glossaryMatcher = modelProfile.SupportsGlossaryPrompt
                ? activeMatcher
                : null;

            var pendingIndices = new List<int>(requests.Count);
            var pendingKeys = new List<TranslationCacheKey>(requests.Count);
            var pendingStyleHints = new List<string?>(requests.Count);
            var pendingMaxTokens = new List<int>(requests.Count);
            var duplicateTargets = new Dictionary<TranslationCacheKey, List<int>>();

            for (var i = 0; i < requests.Count; i++)
            {
                var req = requests[i];
                if (string.IsNullOrWhiteSpace(req.Input) || req.SourceLanguage == req.TargetLanguage)
                {
                    continue;
                }

                if (!SupportedSourceLanguages.Contains(req.SourceLanguage)
                    || !SupportedTargetLanguages.Contains(req.TargetLanguage)
                    || !modelProfile.Supports(req.SourceLanguage)
                    || !modelProfile.Supports(req.TargetLanguage))
                {
                    continue;
                }

                var maxTokens = inferenceProfile.GetMaxTokens(req.RequestKind);
                var styleHint = ResolveNpcStyleHint(
                    modelProfile,
                    req.RequestKind,
                    req.SourceLanguage,
                    req.TargetLanguage,
                    req.SpeakerName,
                    activeMatcher);
                var glossaryVersion = glossaryMatcher?.Version
                    ?? (styleHint != null ? activeMatcher?.Version : null)
                    ?? string.Empty;
                var cacheKey = new TranslationCacheKey(
                    modelProfile.Sha256,
                    req.SourceLanguage,
                    req.TargetLanguage,
                    maxTokens,
                    glossaryVersion,
                    styleHint ?? string.Empty,
                    NormalizeForCache(req.Input));

                if (translationCache.TryGet(cacheKey, out var cachedOutput))
                {
                    results[i] = cachedOutput;
                    continue;
                }

                if (duplicateTargets.TryGetValue(cacheKey, out var dupList))
                {
                    dupList.Add(i);
                    continue;
                }

                duplicateTargets[cacheKey] = [i];
                pendingIndices.Add(i);
                pendingKeys.Add(cacheKey);
                pendingStyleHints.Add(styleHint);
                pendingMaxTokens.Add(maxTokens);
            }

            if (pendingIndices.Count == 0)
            {
                return results;
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposeCts.Token);
            var effectiveToken = linkedCts.Token;

            var pendingProbe = Volatile.Read(ref startupNativeBackendTask);
            if (pendingProbe != null && !pendingProbe.IsCompleted)
            {
                try
                {
                    await pendingProbe.WaitAsync(effectiveToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (effectiveToken.IsCancellationRequested)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }

                    return results;
                }
            }

            var lockAcquired = false;
            try
            {
                await inferenceLock.WaitAsync(effectiveToken).ConfigureAwait(false);
                lockAcquired = true;

                if (Volatile.Read(ref disposed) != 0)
                {
                    return results;
                }

                var missPositions = new List<int>(pendingIndices.Count);
                for (var p = 0; p < pendingIndices.Count; p++)
                {
                    var key = pendingKeys[p];
                    if (translationCache.TryGet(key, out var cachedOutput))
                    {
                        foreach (var targetIdx in duplicateTargets[key])
                        {
                            results[targetIdx] = cachedOutput;
                        }
                    }
                    else
                    {
                        missPositions.Add(p);
                    }
                }

                if (missPositions.Count == 0)
                {
                    return results;
                }

                if (!EnsureInitialized(modelProfile, inferenceProfile))
                {
                    return results;
                }

                var batchItems = new MiLMMTBatchItem[missPositions.Count];
                var batchMatchedTerms = new IReadOnlyList<MiLMMTGlossaryTerm>[missPositions.Count];
                for (var m = 0; m < missPositions.Count; m++)
                {
                    var p = missPositions[m];
                    var req = requests[pendingIndices[p]];
                    var matchedTerms = glossaryMatcher != null
                        ? glossaryMatcher.Match(req.SourceLanguage, req.TargetLanguage, req.Input)
                        : [];
                    batchMatchedTerms[m] = matchedTerms;
                    var prompt = RenderPrompt(
                        req.SourceLanguage,
                        req.TargetLanguage,
                        req.Input,
                        matchedTerms,
                        pendingStyleHints[p]);
                    batchItems[m] = new MiLMMTBatchItem(prompt, pendingMaxTokens[p], req.TargetLanguage);
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(effectiveToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(TimeoutSeconds * Math.Min(4, missPositions.Count)));
                var activeSession = session!;
                var rawOutputs = await Task.Run(
                    () => activeSession.InferBatch(batchItems, timeout.Token),
                    timeout.Token).ConfigureAwait(false);

                for (var m = 0; m < missPositions.Count; m++)
                {
                    var p = missPositions[m];
                    var reqIdx = pendingIndices[p];
                    var key = pendingKeys[p];
                    var output = PostProcessOutput(
                        rawOutputs[m],
                        requests[reqIdx].TargetLanguage,
                        batchMatchedTerms[m],
                        ParticleNormalizerMode);
                    if (string.IsNullOrWhiteSpace(output))
                    {
                        continue;
                    }

                    if (!string.Equals(output, requests[reqIdx].Input, StringComparison.Ordinal))
                    {
                        translationCache.Set(key, output);
                    }

                    foreach (var targetIdx in duplicateTargets[key])
                    {
                        results[targetIdx] = output;
                    }
                }

                return results;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Log.Debug("MiLMMT batched translation ({Count} items) was cancelled before completion.", requests.Count);
                throw;
            }
            catch (OperationCanceledException) when (Volatile.Read(ref disposed) != 0)
            {
                return results;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Error during batched MiLMMT translation ({Count} items).", requests.Count);
                return results;
            }
            finally
            {
                if (lockAcquired)
                {
                    inferenceLock.Release();
                }
            }
        }

        private bool EnsureInitialized(
            LocalModelProfile modelProfile,
            MiLMMTInferenceProfile inferenceProfile)
        {
            var effectiveDevicePriority = ConfigureNativeLibrary(GetDevicePriority());
            if (session != null
                && loadedModelPath == modelProfile.FilePath
                && loadedDevicePriority == effectiveDevicePriority
                && loadedInferenceProfile == inferenceProfile)
            {
                return true;
            }

            try
            {
                UnloadModel();
                var useGpu = effectiveDevicePriority is LocalModelDevicePriority.Cuda
                    or LocalModelDevicePriority.Vulkan;
                var modelParams = CreateModelParams(modelProfile.FilePath, inferenceProfile, useGpu);

                weights = LLamaWeights.LoadFromFile(modelParams);
                session = new MiLMMTInferenceSession(weights, modelParams, StopTokens);

                loadedModelPath = modelProfile.FilePath;
                loadedDevicePriority = effectiveDevicePriority;
                loadedInferenceProfile = inferenceProfile;
                Log.Information(
                    "MiLMMT model loaded from {ModelPath}. DevicePriority: {DevicePriority}. InferenceProfile: {InferenceProfile} (SwaFull={SwaFull})",
                    modelProfile.FilePath,
                    effectiveDevicePriority,
                    inferenceProfile.Name,
                    inferenceProfile.SwaFull);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to initialize MiLMMT model.");
                UnloadModel();
                return false;
            }
        }

        internal static ModelParams CreateModelParams(
            string modelPath,
            MiLMMTInferenceProfile inferenceProfile,
            bool useGpu)
        {
            var seqMax = Math.Clamp(inferenceProfile.MaxBatchSequences, 1, MiLMMTInferenceSession.MaxSupportedBatchSequences);
            return new ModelParams(modelPath)
            {
                ContextSize = checked((uint)inferenceProfile.ContextSize),
                GpuLayerCount = useGpu ? inferenceProfile.GpuLayerCount : 0,
                BatchSize = checked((uint)inferenceProfile.BatchSize),
                UBatchSize = checked((uint)inferenceProfile.UBatchSize),
                SwaFull = inferenceProfile.SwaFull,
                SeqMax = checked((uint)seqMax),
                KVUnified = seqMax > 1,
            };
        }

        private static LocalModelDevicePriority ConfigureNativeLibrary(LocalModelDevicePriority devicePriority)
        {
            lock (NativeConfigLock)
            {
                if (isNativeConfigured)
                {
                    if (configuredDevicePriority != devicePriority)
                    {
                        Log.Warning(
                            "LLamaSharp native backend is already configured as {ConfiguredDevicePriority}; requested {RequestedDevicePriority} will require app restart to change backend.",
                            configuredDevicePriority,
                            devicePriority);
                    }

                    return configuredDevicePriority ?? LocalModelDevicePriority.Cpu;
                }

                var selectedDevicePriority = NativeBackendSession.Select(
                    devicePriority,
                    System.Runtime.Intrinsics.X86.Avx2.IsSupported,
                    MiLMMTNativeBackendSelector.ProbeGpuBackend);

                if (selectedDevicePriority is LocalModelDevicePriority.Cuda
                    or LocalModelDevicePriority.Vulkan)
                {
                    var llamaPath = MiLMMTNativeBackendSelector.GetLlamaPath(
                        selectedDevicePriority,
                        AppContext.BaseDirectory);
                    if (!File.Exists(llamaPath))
                    {
                        throw new FileNotFoundException("MiLMMT native runtime pack is missing.", llamaPath);
                    }

                    NativeLibraryConfig.LLama.WithLibrary(llamaPath);
                }
                else
                {
                    NativeLibraryConfig.All
                        .WithCuda(false)
                        .WithVulkan(false)
                        .WithAutoFallback(false);
                }

                NativeLibraryConfig.All.WithLogCallback((level, message) =>
                {
                    if (ShouldLogNativeMessage(level.ToString(), message))
                    {
                        Log.Debug("LLamaSharp native:{Level}: {Message}", level, message.TrimEnd());
                    }
                });

                configuredDevicePriority = selectedDevicePriority;
                isNativeConfigured = true;
                Log.Information(
                    "MiLMMT native backend configured as {SelectedDevicePriority} for requested {RequestedDevicePriority}.",
                    selectedDevicePriority,
                    devicePriority);
                return selectedDevicePriority;
            }
        }

        private static bool ShouldLogNativeMessage(string level, string message)
        {
            return level is "Warning" or "Error"
                || message.Contains("ggml_cuda_init", StringComparison.OrdinalIgnoreCase)
                || message.Contains("ggml_vulkan", StringComparison.OrdinalIgnoreCase)
                || message.Contains("using device CUDA", StringComparison.OrdinalIgnoreCase)
                || message.Contains("Vulkan", StringComparison.OrdinalIgnoreCase);
        }

        private static LocalModelDevicePriority GetDevicePriority()
        {
            return IronworksSettings.Instance?.TranslatorSettings?.LocalModelDevicePriority
                ?? LocalModelDevicePriority.Cuda;
        }

        private static LocalModelProfile? ResolveActiveModelProfile(
            LocalModelProfile? modelProfileOverride,
            out LocalModelProfile configuredProfile)
        {
            if (modelProfileOverride != null)
            {
                configuredProfile = modelProfileOverride;
                return File.Exists(modelProfileOverride.FilePath) ? modelProfileOverride : null;
            }

#if DEBUG
            var overridePath = Environment.GetEnvironmentVariable("IRONWORKS_DEBUG_ANYDER_MODEL_PATH")
                ?? Environment.GetEnvironmentVariable("IRONWORKS_DEBUG_MILMMT_MODEL_PATH");
            if (!string.IsNullOrWhiteSpace(overridePath) && File.Exists(overridePath))
            {
                var fullPath = Path.GetFullPath(overridePath);
                var fileInfo = new FileInfo(fullPath);
                var debugProfile = new LocalModelProfile(
                    Id: "debug-override",
                    DisplayName: $"Debug Override ({Path.GetFileName(fullPath)})",
                    DirectoryName: Path.GetDirectoryName(fullPath)!,
                    Repository: "local/debug-override",
                    FileName: Path.GetFileName(fullPath),
                    FileSize: fileInfo.Length,
                    Sha256: $"debug-override:{fullPath}:{fileInfo.Length}:{fileInfo.LastWriteTimeUtc.Ticks}",
                    EstimatedMemoryGb: 4.3,
                    SupportedLanguages: AnyderModelProfiles.Default.SupportedLanguages,
                    NoteKey: AnyderModelProfiles.Default.NoteKey,
                    AnyderTier: null,
                    FallbackFamily: LocalModelFallbackFamily.Medium_4B,
                    AllowTemporaryFallback: false,
                    SupportsGlossaryPrompt: true,
                    SupportsStylePrompt: true);
                configuredProfile = debugProfile;
                return debugProfile;
            }
#endif
            configuredProfile = AnyderModelProfiles.GetCurrent();
            return AnyderModelProfiles.ResolveEffectiveProfile(
                configuredProfile,
                profile => File.Exists(profile.FilePath));
        }

        internal static string RenderPrompt(
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            string text,
            IReadOnlyList<MiLMMTGlossaryTerm>? glossaryTerms = null,
            string? styleHint = null)
        {
            var sourceName = GetLanguageName(sourceLanguage);
            var targetName = GetLanguageName(targetLanguage);
            var trimmed = SanitizePromptText(text).Trim();

            var core =
                $"Translate this from {sourceName} to {targetName}:\n" +
                $"{sourceName}: {trimmed}\n" +
                $"{targetName}:";

            var trimmedStyle = string.IsNullOrWhiteSpace(styleHint) ? null : styleHint.Trim();
            var hasGlossary = glossaryTerms != null && glossaryTerms.Count > 0;
            if (trimmedStyle == null && !hasGlossary)
            {
                return core;
            }

            var sb = new StringBuilder();
            if (trimmedStyle != null)
            {
                sb.Append("Style: ");
                sb.Append(trimmedStyle);
                if (hasGlossary)
                {
                    sb.Append('\n');
                }
            }

            if (hasGlossary)
            {
                sb.Append("Glossary:\n");
                for (var i = 0; i < glossaryTerms!.Count; i++)
                {
                    var term = glossaryTerms[i];
                    if (i > 0)
                    {
                        sb.Append('\n');
                    }

                    sb.Append(term.Source);
                    sb.Append(" => ");
                    sb.Append(term.Target);
                }
            }

            sb.Append("\n\n");
            sb.Append(core);
            return sb.ToString();
        }

        internal static bool ShouldApplyNpcStyle(
            LocalModelProfile modelProfile,
            MiLMMTTranslationKind requestKind,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage)
        {
            return modelProfile.SupportsStylePrompt
                && requestKind == MiLMMTTranslationKind.Dialogue
                && targetLanguage == TranslationLanguageCode.Korean
                && sourceLanguage is TranslationLanguageCode.English
                    or TranslationLanguageCode.German
                    or TranslationLanguageCode.French;
        }

        internal static string? ResolveNpcStyleHint(
            LocalModelProfile modelProfile,
            MiLMMTTranslationKind requestKind,
            TranslationLanguageCode sourceLanguage,
            TranslationLanguageCode targetLanguage,
            string? speakerName,
            MiLMMTGlossaryMatcher? matcher)
        {
            if (matcher == null
                || string.IsNullOrWhiteSpace(speakerName)
                || !ShouldApplyNpcStyle(modelProfile, requestKind, sourceLanguage, targetLanguage))
            {
                return null;
            }

            return matcher.TryResolveNpcStyle(sourceLanguage, targetLanguage, speakerName, out var style)
                ? style
                : null;
        }

        private static string GetLanguageName(TranslationLanguageCode language)
        {
            return language switch
            {
                TranslationLanguageCode.Japanese => "Japanese",
                TranslationLanguageCode.English => "English",
                TranslationLanguageCode.German => "German",
                TranslationLanguageCode.French => "French",
                TranslationLanguageCode.Korean => "Korean",
                _ => throw new ArgumentException($"Unsupported MiLMMT language: {language}", nameof(language)),
            };
        }

        internal static string SanitizePromptText(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            var sanitized = text;
            foreach (var stop in StopTokens)
            {
                if (sanitized.Contains(stop, StringComparison.Ordinal))
                {
                    sanitized = sanitized.Replace(stop, string.Empty, StringComparison.Ordinal);
                }
            }

            return sanitized;
        }

        internal static string PostProcessOutput(
            string rawOutput,
            TranslationLanguageCode targetLanguage,
            IReadOnlyList<MiLMMTGlossaryTerm>? matchedTerms = null,
            KoreanParticleNormalizerMode particleMode = KoreanParticleNormalizerMode.Active)
        {
            var output = StripStops(rawOutput).Trim();
            if (string.IsNullOrWhiteSpace(output)
                || targetLanguage != TranslationLanguageCode.Korean
                || particleMode == KoreanParticleNormalizerMode.Disabled)
            {
                return output;
            }

            var normResult = MiLMMTKoreanParticleNormalizer.Default.Normalize(output, matchedTerms, particleMode);
            if (normResult.DetectedEdits.Count > 0)
            {
                Log.Debug(
                    "MiLMMT Korean particle normalizer ({Mode}): detected {EditCount} closed-class particle adjustment(s) (applied={Applied}).",
                    particleMode,
                    normResult.DetectedEdits.Count,
                    normResult.AppliedToOutput);
            }

            return normResult.OutputText;
        }

        internal static string StripStops(string text)
        {
            foreach (var stop in StopTokens)
            {
                var index = text.IndexOf(stop, StringComparison.Ordinal);
                if (index >= 0)
                {
                    text = text[..index];
                }
            }

            return text;
        }

        internal static string NormalizeForCache(string input)
        {
            return string.Join(
                ' ',
                input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        public async Task UnloadModelIfLoadedAsync(string filePath, CancellationToken cancellationToken = default)
        {
            if (Volatile.Read(ref disposed) != 0 || string.IsNullOrWhiteSpace(filePath))
            {
                return;
            }

            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposeCts.Token);
            var lockAcquired = false;
            try
            {
                await inferenceLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
                lockAcquired = true;

                if (Volatile.Read(ref disposed) != 0)
                {
                    return;
                }

                if (string.Equals(loadedModelPath, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    Log.Information("Unloading MiLMMT model before file removal: {ModelPath}", filePath);
                    UnloadModel();
                }
            }
            catch (OperationCanceledException) when (Volatile.Read(ref disposed) != 0)
            {
            }
            finally
            {
                if (lockAcquired)
                {
                    inferenceLock.Release();
                }
            }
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
                lockAcquired = inferenceLock.Wait(TimeSpan.FromSeconds(5));
                if (lockAcquired)
                {
                    UnloadModel();
                }
                else
                {
                    Log.Warning("Timed out waiting for MiLMMT inference lock during Dispose; skipping unsafe native unload.");
                }
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                if (lockAcquired)
                {
                    inferenceLock.Release();
                }

                disposeCts.Dispose();
            }
        }

        private void UnloadModel()
        {
            session?.Dispose();
            session = null;
            weights?.Dispose();
            weights = null;
            loadedModelPath = null;
            loadedDevicePriority = null;
            loadedInferenceProfile = null;
        }

        private readonly record struct TranslationCacheKey(
            string ModelSha256,
            TranslationLanguageCode SourceLanguage,
            TranslationLanguageCode TargetLanguage,
            int MaxTokens,
            string GlossaryVersion,
            string StyleHint,
            string NormalizedInput);
    }
}

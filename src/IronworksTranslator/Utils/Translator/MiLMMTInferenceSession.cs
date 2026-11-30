using IronworksTranslator.Models.Enums;
using LLama;
using LLama.Common;
using LLama.Native;
using Serilog;
using System.Runtime.InteropServices;
using System.Text;

namespace IronworksTranslator.Utils.Translator
{
    /// <summary>
    /// Persistent single-sequence inference session that reuses a single <see cref="LLamaContext"/>,
    /// <see cref="LLamaBatch"/>, native sampler chain, and prefix KV cache across translation calls.
    /// When the custom MiLMMT CUDA native runtime exports the fused GPU lm_head + greedy frequency-penalty
    /// extension, decoding skips the 262k logits D2H copy and restricts lm_head rows to target-language scripts.
    /// </summary>
    internal sealed class MiLMMTInferenceSession : IDisposable
    {
        private readonly LLamaWeights weights;
        private readonly LLamaContext context;
        private readonly LLamaBatch batch;
        private readonly StreamingTokenDecoder decoder;
        private readonly SafeLLamaSamplerChainHandle sampler;
        private readonly IReadOnlyList<string> stopStrings;
        private readonly HashSet<LLamaToken> stopTokenIds;
        private readonly List<LLamaToken> cachedTokens = [];
        private readonly int contextSize;
        private readonly int batchSize;
        private readonly int stopScanWindow;

        private readonly MiLMMTFastDecodeNative? fastDecode;
        private readonly MiLMMTFrequencyPenaltyWindow? penaltyWindow;
        private readonly MiLMMTActiveVocabSets? activeVocabSets;
        private bool fastDecodeEnabled;
        private readonly bool enableActiveVocab;
        private int[]? activeRowsScratch;
        private TranslationLanguageCode? lastUploadedTarget;
        private bool lastUploadedDynamicRows;
        private bool disposed;

        internal MiLMMTInferenceSession(
            LLamaWeights weights,
            ModelParams modelParams,
            IReadOnlyList<string> stopStrings,
            bool enableFastDecode = true,
            bool enableActiveVocab = true)
        {
            ArgumentNullException.ThrowIfNull(weights);
            ArgumentNullException.ThrowIfNull(modelParams);
            ArgumentNullException.ThrowIfNull(stopStrings);

            this.weights = weights;
            this.stopStrings = stopStrings;
            this.enableActiveVocab = enableActiveVocab;
            contextSize = checked((int)(modelParams.ContextSize ?? 2048u));
            batchSize = Math.Max(1, checked((int)modelParams.BatchSize));
            stopScanWindow = ComputeStopScanWindow(stopStrings);

            LLamaContext? createdContext = null;
            SafeLLamaSamplerChainHandle? createdSampler = null;
            try
            {
                createdContext = weights.CreateContext(modelParams);
                createdSampler = CreateGreedySamplerChain();

                context = createdContext;
                sampler = createdSampler;
                batch = new LLamaBatch();
                decoder = new StreamingTokenDecoder(context);
                stopTokenIds = ResolveStopTokenIds(context, stopStrings);

                if (enableFastDecode && modelParams.GpuLayerCount > 0)
                {
                    var nativeExt = MiLMMTFastDecodeNative.TryBindLoadedLlama();
                    if (nativeExt != null && nativeExt.EnableFastDecode(context.NativeHandle.DangerousGetHandle(), 1) != 0)
                    {
                        fastDecode = nativeExt;
                        fastDecodeEnabled = true;
                        penaltyWindow = new MiLMMTFrequencyPenaltyWindow(MiLMMTTranslator.DefaultPenaltyCount);
                        if (enableActiveVocab)
                        {
                            activeVocabSets = MiLMMTActiveVocabSets.Build(context, weights);
                        }

                        Log.Information(
                            "MiLMMT fused GPU lm_head + greedy sampler enabled (ActiveVocab={ActiveVocab}, KO={KoRows}, JA={JaRows}, Latin={LatinRows}).",
                            enableActiveVocab,
                            activeVocabSets?.KoreanRowCount ?? 0,
                            activeVocabSets?.JapaneseRowCount ?? 0,
                            activeVocabSets?.LatinRowCount ?? 0);
                    }
                }
            }
            catch
            {
                createdSampler?.Dispose();
                createdContext?.Dispose();
                throw;
            }
        }

        internal bool IsFastDecodeEnabled => fastDecodeEnabled;

        internal string Infer(
            string prompt,
            int maxTokens,
            CancellationToken cancellationToken,
            TranslationLanguageCode? targetLanguage = null)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            if (string.IsNullOrEmpty(prompt) || maxTokens <= 0)
            {
                return string.Empty;
            }

            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (fastDecodeEnabled)
                {
                    penaltyWindow!.Reset();
                }
                else
                {
                    sampler.Reset();
                }

                decoder.Reset();

                var promptTokens = context.Tokenize(prompt, addBos: true, special: true);
                if (promptTokens.Length == 0)
                {
                    return string.Empty;
                }

                var effectiveMaxTokens = ComputeEffectiveMaxTokens(
                    promptTokens.Length,
                    maxTokens,
                    contextSize);
                if (effectiveMaxTokens <= 0)
                {
                    Log.Warning(
                        "MiLMMT prompt ({PromptTokens} tokens) reached or exceeded context size ({ContextSize}); returning empty output to fall back to original text.",
                        promptTokens.Length,
                        contextSize);
                    return string.Empty;
                }

                if (fastDecodeEnabled)
                {
                    ConfigureActiveVocabForRequest(targetLanguage, promptTokens);
                }

                var prefixLength = PreparePrefixKvCache(promptTokens);
                var pos = prefixLength;
                var lastLogitIndex = -1;

                while (pos < promptTokens.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var chunkLength = Math.Min(batchSize, promptTokens.Length - pos);
                    var isLastChunk = pos + chunkLength == promptTokens.Length;
                    batch.Clear();
                    for (var i = 0; i < chunkLength; i++)
                    {
                        var needLogits = isLastChunk && i == chunkLength - 1;
                        batch.Add(promptTokens[pos + i], pos + i, LLamaSeqId.Zero, needLogits);
                    }

                    var decodeResult = context.Decode(batch);
                    if (decodeResult != DecodeResult.Ok)
                    {
                        throw new InvalidOperationException(
                            $"MiLMMT prompt prefill failed with decode result {decodeResult}.");
                    }

                    if (isLastChunk)
                    {
                        lastLogitIndex = chunkLength - 1;
                    }

                    for (var i = 0; i < chunkLength; i++)
                    {
                        cachedTokens.Add(promptTokens[pos + i]);
                    }

                    pos += chunkLength;
                }

                Span<int> penIds = stackalloc int[MiLMMTTranslator.DefaultPenaltyCount];
                Span<int> penCounts = stackalloc int[MiLMMTTranslator.DefaultPenaltyCount];
                var generated = new StringBuilder(Math.Min(effectiveMaxTokens * 4, 1024));

                for (var step = 0; step < effectiveMaxTokens; step++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    LLamaToken token;
                    if (fastDecodeEnabled)
                    {
                        var nPen = penaltyWindow!.BuildUniquePenalties(penIds, penCounts);
                        var sampledId = fastDecode!.SampleGreedyFreqPenalty(
                            context.NativeHandle.DangerousGetHandle(),
                            penIds,
                            penCounts,
                            nPen,
                            MiLMMTTranslator.DefaultFrequencyPenalty);
                        if (sampledId < 0)
                        {
                            throw new InvalidOperationException(
                                "MiLMMT fused GPU lm_head sampler returned an invalid token ID.");
                        }

                        token = (LLamaToken)sampledId;
                        penaltyWindow.Accept(sampledId);
                    }
                    else
                    {
                        token = sampler.Sample(context.NativeHandle, lastLogitIndex);
                    }

                    if (token.IsEndOfGeneration(weights.Vocab) || stopTokenIds.Contains(token))
                    {
                        break;
                    }

                    decoder.Add(token);
                    var piece = decoder.Read();
                    if (piece.Length > 0)
                    {
                        generated.Append(piece);
                        if (ContainsStopSuffix(generated, stopStrings, stopScanWindow))
                        {
                            break;
                        }
                    }

                    if (step + 1 >= effectiveMaxTokens || pos >= contextSize)
                    {
                        break;
                    }

                    batch.Clear();
                    batch.Add(token, pos, LLamaSeqId.Zero, true);

                    var decodeResult = context.Decode(batch);
                    if (decodeResult != DecodeResult.Ok)
                    {
                        throw new InvalidOperationException(
                            $"MiLMMT token decode failed at position {pos} with decode result {decodeResult}.");
                    }

                    cachedTokens.Add(token);
                    pos++;
                    lastLogitIndex = 0;
                }

                return generated.ToString();
            }
            catch
            {
                InvalidateKvCache();
                throw;
            }
        }

        private void ConfigureActiveVocabForRequest(
            TranslationLanguageCode? targetLanguage,
            ReadOnlySpan<LLamaToken> promptTokens)
        {
            if (fastDecode == null)
            {
                return;
            }

            var ctxPtr = context.NativeHandle.DangerousGetHandle();
            if (!enableActiveVocab || activeVocabSets == null || targetLanguage == null)
            {
                if (lastUploadedTarget != null || lastUploadedDynamicRows)
                {
                    fastDecode.ResetActiveVocab(ctxPtr);
                    lastUploadedTarget = null;
                    lastUploadedDynamicRows = false;
                }

                return;
            }

            var rows = activeVocabSets.GetActiveRowsForRequest(
                targetLanguage.Value,
                promptTokens,
                ref activeRowsScratch,
                out var hasDynamic);

            if (!hasDynamic && !lastUploadedDynamicRows && lastUploadedTarget == targetLanguage)
            {
                return;
            }

            if (fastDecode.SetActiveVocab(ctxPtr, rows) != 0)
            {
                lastUploadedTarget = targetLanguage;
                lastUploadedDynamicRows = hasDynamic;
            }
            else
            {
                Log.Warning("Failed to upload MiLMMT active vocab rows ({RowCount}); falling back to full vocabulary.", rows.Length);
                fastDecode.ResetActiveVocab(ctxPtr);
                lastUploadedTarget = null;
                lastUploadedDynamicRows = false;
            }
        }

        private int PreparePrefixKvCache(LLamaToken[] promptTokens)
        {
            var prefixLength = ComputeReusablePrefixLength(cachedTokens, promptTokens);
            if (prefixLength > 0)
            {
                var minPos = context.NativeHandle.MemorySequenceMinPosition(LLamaSeqId.Zero).Value;
                if (!CanReusePrefixInSwaCache(prefixLength, minPos))
                {
                    prefixLength = 0;
                }
                else
                {
                    context.NativeHandle.MemorySequenceRemove(LLamaSeqId.Zero, prefixLength, -1);
                    var maxPos = context.NativeHandle.MemorySequenceMaxPosition(LLamaSeqId.Zero).Value;
                    if (maxPos != prefixLength - 1)
                    {
                        // Partial suffix removal can be rejected when sliding-window cells
                        // have already been evicted; fall back to a full clear.
                        prefixLength = 0;
                    }
                }
            }

            if (prefixLength == 0)
            {
                context.NativeHandle.MemoryClear(false);
                cachedTokens.Clear();
            }
            else if (prefixLength < cachedTokens.Count)
            {
                cachedTokens.RemoveRange(prefixLength, cachedTokens.Count - prefixLength);
            }

            return prefixLength;
        }

        private void InvalidateKvCache()
        {
            cachedTokens.Clear();
            if (disposed || context.NativeHandle.IsClosed || context.NativeHandle.IsInvalid)
            {
                return;
            }

            try
            {
                context.NativeHandle.MemoryClear(false);
            }
            catch (Exception ex)
            {
                Log.Debug(ex, "Failed to clear MiLMMT KV cache after interrupted inference.");
            }
        }

        private static SafeLLamaSamplerChainHandle CreateGreedySamplerChain()
        {
            var chain = SafeLLamaSamplerChainHandle.Create(LLamaSamplerChainParams.Default());
            try
            {
                chain.AddPenalties(
                    MiLMMTTranslator.DefaultPenaltyCount,
                    MiLMMTTranslator.DefaultRepeatPenalty,
                    MiLMMTTranslator.DefaultFrequencyPenalty,
                    MiLMMTTranslator.DefaultPresencePenalty);
                chain.AddGreedySampler();
                return chain;
            }
            catch
            {
                chain.Dispose();
                throw;
            }
        }

        private static HashSet<LLamaToken> ResolveStopTokenIds(
            LLamaContext context,
            IReadOnlyList<string> stopStrings)
        {
            var ids = new HashSet<LLamaToken>();
            for (var i = 0; i < stopStrings.Count; i++)
            {
                var tokenized = context.Tokenize(stopStrings[i], addBos: false, special: true);
                if (tokenized.Length == 1)
                {
                    ids.Add(tokenized[0]);
                }
            }

            return ids;
        }

        private static int ComputeStopScanWindow(IReadOnlyList<string> stopStrings)
        {
            var maxStopLength = 0;
            for (var i = 0; i < stopStrings.Count; i++)
            {
                if (stopStrings[i].Length > maxStopLength)
                {
                    maxStopLength = stopStrings[i].Length;
                }
            }

            return maxStopLength + 16;
        }

        internal static int ComputeReusablePrefixLength<T>(
            IReadOnlyList<T> cached,
            ReadOnlySpan<T> nextPrompt)
            where T : IEquatable<T>
        {
            if (cached.Count == 0 || nextPrompt.Length == 0)
            {
                return 0;
            }

            var limit = Math.Min(cached.Count, nextPrompt.Length);
            var common = 0;
            while (common < limit && cached[common].Equals(nextPrompt[common]))
            {
                common++;
            }

            // Always evaluate at least the last prompt token so logits are produced for sampling.
            if (common == nextPrompt.Length)
            {
                common--;
            }

            return common;
        }

        internal static bool CanReusePrefixInSwaCache(int prefixLength, int minCachedPosition)
        {
            return prefixLength > 0 && minCachedPosition <= 0;
        }

        internal static int ComputeEffectiveMaxTokens(
            int promptTokenCount,
            int requestedMaxTokens,
            int contextSize)
        {
            if (promptTokenCount <= 0 || requestedMaxTokens <= 0 || contextSize <= 0)
            {
                return 0;
            }

            var remaining = contextSize - promptTokenCount;
            return remaining <= 0 ? 0 : Math.Min(requestedMaxTokens, remaining);
        }

        internal static bool ContainsStopSuffix(
            StringBuilder generated,
            IReadOnlyList<string> stopStrings,
            int scanWindow = 32)
        {
            if (generated.Length == 0 || stopStrings.Count == 0)
            {
                return false;
            }

            var windowLength = Math.Min(generated.Length, Math.Max(1, scanWindow));
            var tail = generated.ToString(generated.Length - windowLength, windowLength);
            for (var i = 0; i < stopStrings.Count; i++)
            {
                if (tail.Contains(stopStrings[i], StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            fastDecodeEnabled = false;
            cachedTokens.Clear();
            sampler.Dispose();
            context.Dispose();
        }

        private sealed class MiLMMTFastDecodeNative
        {
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
            private static extern nint GetModuleHandleW(string lpModuleName);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int EnableFastDecodeFn(nint ctx, int enable);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int SetActiveVocabRefFn(nint ctx, ref int tokenIds, int nTokens);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int SetActiveVocabPtrFn(nint ctx, nint tokenIds, int nTokens);

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int SampleGreedyFreqPenaltyFn(
                nint ctx,
                ref int penaltyTokens,
                ref int penaltyCounts,
                int nPenalties,
                float freqPenalty);

            private readonly EnableFastDecodeFn enableFastDecode;
            private readonly SetActiveVocabRefFn setActiveVocabRef;
            private readonly SetActiveVocabPtrFn setActiveVocabPtr;
            private readonly SampleGreedyFreqPenaltyFn sampleGreedyFreqPenalty;

            private MiLMMTFastDecodeNative(
                EnableFastDecodeFn enableFastDecode,
                SetActiveVocabRefFn setActiveVocabRef,
                SetActiveVocabPtrFn setActiveVocabPtr,
                SampleGreedyFreqPenaltyFn sampleGreedyFreqPenalty)
            {
                this.enableFastDecode = enableFastDecode;
                this.setActiveVocabRef = setActiveVocabRef;
                this.setActiveVocabPtr = setActiveVocabPtr;
                this.sampleGreedyFreqPenalty = sampleGreedyFreqPenalty;
            }

            internal static MiLMMTFastDecodeNative? TryBindLoadedLlama()
            {
                var module = GetModuleHandleW("llama.dll");
                if (module == nint.Zero)
                {
                    return null;
                }

                if (!NativeLibrary.TryGetExport(module, "llama_milmmt_enable_fast_decode", out var pEnable)
                    || !NativeLibrary.TryGetExport(module, "llama_milmmt_set_active_vocab", out var pSetVocab)
                    || !NativeLibrary.TryGetExport(module, "llama_milmmt_sample_greedy_freq_penalty", out var pSample))
                {
                    return null;
                }

                return new MiLMMTFastDecodeNative(
                    Marshal.GetDelegateForFunctionPointer<EnableFastDecodeFn>(pEnable),
                    Marshal.GetDelegateForFunctionPointer<SetActiveVocabRefFn>(pSetVocab),
                    Marshal.GetDelegateForFunctionPointer<SetActiveVocabPtrFn>(pSetVocab),
                    Marshal.GetDelegateForFunctionPointer<SampleGreedyFreqPenaltyFn>(pSample));
            }

            internal int EnableFastDecode(nint ctx, int enable) => enableFastDecode(ctx, enable);

            internal int ResetActiveVocab(nint ctx) => setActiveVocabPtr(ctx, nint.Zero, 0);

            internal int SetActiveVocab(nint ctx, ReadOnlySpan<int> rows)
            {
                if (rows.IsEmpty)
                {
                    return setActiveVocabPtr(ctx, nint.Zero, 0);
                }

                return setActiveVocabRef(ctx, ref MemoryMarshal.GetReference(rows), rows.Length);
            }

            internal int SampleGreedyFreqPenalty(
                nint ctx,
                ReadOnlySpan<int> penaltyTokens,
                ReadOnlySpan<int> penaltyCounts,
                int nPenalties,
                float freqPenalty)
            {
                var dummyId = 0;
                var dummyCount = 0;
                if (nPenalties <= 0 || penaltyTokens.IsEmpty || penaltyCounts.IsEmpty)
                {
                    return sampleGreedyFreqPenalty(ctx, ref dummyId, ref dummyCount, 0, freqPenalty);
                }

                return sampleGreedyFreqPenalty(
                    ctx,
                    ref MemoryMarshal.GetReference(penaltyTokens),
                    ref MemoryMarshal.GetReference(penaltyCounts),
                    nPenalties,
                    freqPenalty);
            }
        }
    }
}

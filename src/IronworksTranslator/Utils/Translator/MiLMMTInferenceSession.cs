using IronworksTranslator.Models.Enums;
using LLama;
using LLama.Common;
using LLama.Native;
using Serilog;
using System.Runtime.InteropServices;
using System.Text;

namespace IronworksTranslator.Utils.Translator
{
    internal readonly record struct MiLMMTBatchItem(
        string Prompt,
        int MaxTokens,
        TranslationLanguageCode? TargetLanguage);

    /// <summary>
    /// Persistent inference session that reuses a single <see cref="LLamaContext"/>,
    /// <see cref="LLamaBatch"/>, native sampler chain, and prefix KV cache across translation calls,
    /// and supports multi-sequence micro-batching (SeqMax up to 4) during chat bursts.
    /// When the custom MiLMMT CUDA native runtime exports the fused GPU lm_head + greedy frequency-penalty
    /// extension, decoding skips the 262k logits D2H copy and restricts lm_head rows to target-language scripts.
    /// </summary>
    internal sealed class MiLMMTInferenceSession : IDisposable
    {
        internal const int MaxSupportedBatchSequences = 4;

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
        private readonly int maxBatchSequences;
        private readonly int stopScanWindow;

        private readonly MiLMMTFastDecodeNative? fastDecode;
        private readonly MiLMMTFrequencyPenaltyWindow? penaltyWindow;
        private readonly MiLMMTActiveVocabSets? activeVocabSets;
        private bool fastDecodeEnabled;
        private readonly bool enableActiveVocab;
        private int[]? activeRowsScratch;
        private TranslationLanguageCode? lastUploadedTarget;
        private bool lastUploadedDynamicRows;

        private StreamingTokenDecoder[]? batchDecoders;
        private MiLMMTFrequencyPenaltyWindow[]? batchPenaltyWindows;
        private SafeLLamaSamplerChainHandle[]? batchSamplers;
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
            maxBatchSequences = Math.Clamp(checked((int)Math.Max(1u, modelParams.SeqMax)), 1, MaxSupportedBatchSequences);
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
                            "MiLMMT fused GPU lm_head + greedy sampler enabled (ActiveVocab={ActiveVocab}, BatchFastDecode={BatchFastDecode}, SeqMax={SeqMax}, KO={KoRows}, JA={JaRows}, Latin={LatinRows}).",
                            enableActiveVocab,
                            nativeExt.SupportsBatchSample,
                            maxBatchSequences,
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

        internal bool IsBatchFastDecodeEnabled => fastDecodeEnabled && fastDecode is { SupportsBatchSample: true };

        internal int MaxBatchSequences => maxBatchSequences;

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

        internal string[] InferBatch(
            IReadOnlyList<MiLMMTBatchItem> items,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            ArgumentNullException.ThrowIfNull(items);

            if (items.Count == 0)
            {
                return [];
            }

            if (items.Count == 1 || maxBatchSequences <= 1 || (fastDecodeEnabled && !IsBatchFastDecodeEnabled))
            {
                var sequential = new string[items.Count];
                for (var i = 0; i < items.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    sequential[i] = Infer(
                        items[i].Prompt,
                        items[i].MaxTokens,
                        cancellationToken,
                        items[i].TargetLanguage);
                }

                return sequential;
            }

            var results = new string[items.Count];
            var tokenizedPrompts = new LLamaToken[items.Count][];
            var promptLengths = new int[items.Count];
            var effectiveMaxes = new int[items.Count];

            for (var i = 0; i < items.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrEmpty(items[i].Prompt) || items[i].MaxTokens <= 0)
                {
                    tokenizedPrompts[i] = [];
                    promptLengths[i] = 0;
                    effectiveMaxes[i] = 0;
                    results[i] = string.Empty;
                    continue;
                }

                var tokens = context.Tokenize(items[i].Prompt, addBos: true, special: true);
                tokenizedPrompts[i] = tokens;
                promptLengths[i] = tokens.Length;
                effectiveMaxes[i] = ComputeEffectiveMaxTokens(tokens.Length, items[i].MaxTokens, contextSize);
                if (effectiveMaxes[i] <= 0)
                {
                    Log.Warning(
                        "MiLMMT batch prompt ({PromptTokens} tokens) reached or exceeded context size ({ContextSize}); returning empty output to fall back to original text.",
                        tokens.Length,
                        contextSize);
                    results[i] = string.Empty;
                }
            }

            var partitions = PartitionBatchIndices(
                promptLengths,
                effectiveMaxes,
                maxBatchSequences,
                contextSize);

            foreach (var group in partitions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (group.Count == 1)
                {
                    var idx = group[0];
                    results[idx] = Infer(
                        items[idx].Prompt,
                        items[idx].MaxTokens,
                        cancellationToken,
                        items[idx].TargetLanguage);
                    continue;
                }

                InferSubBatch(items, tokenizedPrompts, effectiveMaxes, group, results, cancellationToken);
            }

            return results;
        }

        private void InferSubBatch(
            IReadOnlyList<MiLMMTBatchItem> items,
            LLamaToken[][] tokenizedPrompts,
            int[] effectiveMaxes,
            IReadOnlyList<int> groupIndices,
            string[] results,
            CancellationToken cancellationToken)
        {
            var slotCount = groupIndices.Count;
            EnsureBatchSlotResources(slotCount);

            try
            {
                // Multi-sequence micro-batching starts from a clean unified KV pool to avoid
                // cross-sequence SWA eviction conflicts.
                context.NativeHandle.MemoryClear(false);
                cachedTokens.Clear();

                if (fastDecodeEnabled)
                {
                    ConfigureActiveVocabForBatch(items, tokenizedPrompts, groupIndices);
                }

                var slotPrompts = new LLamaToken[slotCount][];
                var slotPositions = new int[slotCount];
                var slotEffectiveMax = new int[slotCount];
                var slotSteps = new int[slotCount];
                var slotGenerated = new StringBuilder[slotCount];
                var activeSlots = new int[slotCount];

                for (var s = 0; s < slotCount; s++)
                {
                    var itemIdx = groupIndices[s];
                    slotPrompts[s] = tokenizedPrompts[itemIdx];
                    slotPositions[s] = slotPrompts[s].Length;
                    slotEffectiveMax[s] = effectiveMaxes[itemIdx];
                    slotSteps[s] = 0;
                    slotGenerated[s] = new StringBuilder(Math.Min(slotEffectiveMax[s] * 4, 1024));
                    activeSlots[s] = s;

                    batchDecoders![s].Reset();
                    if (fastDecodeEnabled)
                    {
                        batchPenaltyWindows![s].Reset();
                    }
                    else
                    {
                        batchSamplers![s].Reset();
                    }
                }

                // Stage A: Prefill all non-last prompt tokens across the sub-batch (logits = false).
                batch.Clear();
                var pendingTokens = 0;
                for (var s = 0; s < slotCount; s++)
                {
                    var tokens = slotPrompts[s];
                    var bodyLen = tokens.Length - 1;
                    var seqId = (LLamaSeqId)s;
                    for (var p = 0; p < bodyLen; p++)
                    {
                        if (pendingTokens >= batchSize)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var prefillResult = context.Decode(batch);
                            if (prefillResult != DecodeResult.Ok)
                            {
                                throw new InvalidOperationException(
                                    $"MiLMMT batched prompt prefill failed with decode result {prefillResult}.");
                            }

                            batch.Clear();
                            pendingTokens = 0;
                        }

                        batch.Add(tokens[p], p, seqId, false);
                        pendingTokens++;
                    }
                }

                if (pendingTokens > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var prefillResult = context.Decode(batch);
                    if (prefillResult != DecodeResult.Ok)
                    {
                        throw new InvalidOperationException(
                            $"MiLMMT batched prompt prefill failed with decode result {prefillResult}.");
                    }
                }

                // Stage B: Decode the final prompt token of each sequence in ONE ubatch (1 token/seq, logits = true).
                cancellationToken.ThrowIfCancellationRequested();
                batch.Clear();
                for (var s = 0; s < slotCount; s++)
                {
                    var tokens = slotPrompts[s];
                    var lastPos = tokens.Length - 1;
                    batch.Add(tokens[lastPos], lastPos, (LLamaSeqId)s, true);
                }

                var firstStepResult = context.Decode(batch);
                if (firstStepResult != DecodeResult.Ok)
                {
                    throw new InvalidOperationException(
                        $"MiLMMT batched initial decode failed with decode result {firstStepResult}.");
                }

                // Stage C: Dynamic continuous-shrinking batched decode loop.
                const int penaltyStride = MiLMMTTranslator.DefaultPenaltyCount;
                Span<int> flatPenIds = stackalloc int[MaxSupportedBatchSequences * penaltyStride];
                Span<int> flatPenCounts = stackalloc int[MaxSupportedBatchSequences * penaltyStride];
                Span<int> penCountsPerSeq = stackalloc int[MaxSupportedBatchSequences];
                Span<int> sampledIds = stackalloc int[MaxSupportedBatchSequences];
                Span<LLamaToken> nextTokens = stackalloc LLamaToken[MaxSupportedBatchSequences];
                Span<int> nextActiveSlots = stackalloc int[MaxSupportedBatchSequences];
                Span<LLamaToken> nextActiveTokens = stackalloc LLamaToken[MaxSupportedBatchSequences];

                var activeCount = slotCount;
                while (activeCount > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (fastDecodeEnabled)
                    {
                        for (var k = 0; k < activeCount; k++)
                        {
                            var slot = activeSlots[k];
                            var offset = k * penaltyStride;
                            penCountsPerSeq[k] = batchPenaltyWindows![slot].BuildUniquePenalties(
                                flatPenIds.Slice(offset, penaltyStride),
                                flatPenCounts.Slice(offset, penaltyStride));
                        }

                        var ok = fastDecode!.SampleGreedyFreqPenaltyBatch(
                            context.NativeHandle.DangerousGetHandle(),
                            activeCount,
                            flatPenIds,
                            flatPenCounts,
                            penCountsPerSeq,
                            penaltyStride,
                            MiLMMTTranslator.DefaultFrequencyPenalty,
                            sampledIds);
                        if (ok == 0)
                        {
                            throw new InvalidOperationException(
                                $"MiLMMT fused batched GPU lm_head sampler failed for batch size {activeCount}.");
                        }

                        for (var k = 0; k < activeCount; k++)
                        {
                            if (sampledIds[k] < 0)
                            {
                                throw new InvalidOperationException(
                                    "MiLMMT fused batched GPU lm_head sampler returned an invalid token ID.");
                            }

                            nextTokens[k] = (LLamaToken)sampledIds[k];
                            batchPenaltyWindows![activeSlots[k]].Accept(sampledIds[k]);
                        }
                    }
                    else
                    {
                        for (var k = 0; k < activeCount; k++)
                        {
                            var slot = activeSlots[k];
                            nextTokens[k] = batchSamplers![slot].Sample(context.NativeHandle, k);
                        }
                    }

                    var nextActiveCount = 0;

                    for (var k = 0; k < activeCount; k++)
                    {
                        var slot = activeSlots[k];
                        var token = nextTokens[k];
                        var finished = token.IsEndOfGeneration(weights.Vocab) || stopTokenIds.Contains(token);

                        if (!finished)
                        {
                            var slotDecoder = batchDecoders![slot];
                            slotDecoder.Add(token);
                            var piece = slotDecoder.Read();
                            if (piece.Length > 0)
                            {
                                slotGenerated[slot].Append(piece);
                                if (ContainsStopSuffix(slotGenerated[slot], stopStrings, stopScanWindow))
                                {
                                    finished = true;
                                }
                            }
                        }

                        slotSteps[slot]++;
                        if (!finished && (slotSteps[slot] >= slotEffectiveMax[slot] || slotPositions[slot] >= contextSize))
                        {
                            finished = true;
                        }

                        if (!finished)
                        {
                            nextActiveSlots[nextActiveCount] = slot;
                            nextActiveTokens[nextActiveCount] = token;
                            nextActiveCount++;
                        }
                        else if (activeCount > 1)
                        {
                            // Free finished sequence's KV entries immediately so remaining steps do less attention work.
                            context.NativeHandle.MemorySequenceRemove((LLamaSeqId)slot, -1, -1);
                        }
                    }

                    if (nextActiveCount == 0)
                    {
                        break;
                    }

                    batch.Clear();
                    for (var k = 0; k < nextActiveCount; k++)
                    {
                        var slot = nextActiveSlots[k];
                        activeSlots[k] = slot;
                        batch.Add(nextActiveTokens[k], slotPositions[slot], (LLamaSeqId)slot, true);
                        slotPositions[slot]++;
                    }

                    activeCount = nextActiveCount;
                    var stepResult = context.Decode(batch);
                    if (stepResult != DecodeResult.Ok)
                    {
                        throw new InvalidOperationException(
                            $"MiLMMT batched token decode failed for {activeCount} active sequence(s) with decode result {stepResult}.");
                    }
                }

                for (var s = 0; s < slotCount; s++)
                {
                    results[groupIndices[s]] = slotGenerated[s].ToString();
                }

                // Clear unified KV pool cleanly after multi-sequence batch so subsequent single-sequence
                // requests rebuild an unfragmented seq-0 prefix cache.
                context.NativeHandle.MemoryClear(false);
                cachedTokens.Clear();
            }
            catch
            {
                InvalidateKvCache();
                throw;
            }
        }

        private void EnsureBatchSlotResources(int requiredSlots)
        {
            if (batchDecoders == null || batchDecoders.Length < requiredSlots)
            {
                var next = new StreamingTokenDecoder[maxBatchSequences];
                for (var i = 0; i < next.Length; i++)
                {
                    next[i] = new StreamingTokenDecoder(context);
                }

                batchDecoders = next;
            }

            if (fastDecodeEnabled)
            {
                if (batchPenaltyWindows == null || batchPenaltyWindows.Length < requiredSlots)
                {
                    var next = new MiLMMTFrequencyPenaltyWindow[maxBatchSequences];
                    for (var i = 0; i < next.Length; i++)
                    {
                        next[i] = new MiLMMTFrequencyPenaltyWindow(MiLMMTTranslator.DefaultPenaltyCount);
                    }

                    batchPenaltyWindows = next;
                }
            }
            else if (batchSamplers == null || batchSamplers.Length < requiredSlots)
            {
                var next = new SafeLLamaSamplerChainHandle[maxBatchSequences];
                try
                {
                    for (var i = 0; i < next.Length; i++)
                    {
                        next[i] = CreateGreedySamplerChain();
                    }
                }
                catch
                {
                    for (var i = 0; i < next.Length; i++)
                    {
                        next[i]?.Dispose();
                    }

                    throw;
                }

                batchSamplers = next;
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

        private void ConfigureActiveVocabForBatch(
            IReadOnlyList<MiLMMTBatchItem> items,
            LLamaToken[][] tokenizedPrompts,
            IReadOnlyList<int> groupIndices)
        {
            if (fastDecode == null)
            {
                return;
            }

            var ctxPtr = context.NativeHandle.DangerousGetHandle();
            if (!enableActiveVocab || activeVocabSets == null || groupIndices.Count == 0)
            {
                if (lastUploadedTarget != null || lastUploadedDynamicRows)
                {
                    fastDecode.ResetActiveVocab(ctxPtr);
                    lastUploadedTarget = null;
                    lastUploadedDynamicRows = false;
                }

                return;
            }

            var commonTarget = items[groupIndices[0]].TargetLanguage;
            if (commonTarget != null)
            {
                for (var i = 1; i < groupIndices.Count; i++)
                {
                    if (items[groupIndices[i]].TargetLanguage != commonTarget)
                    {
                        commonTarget = null;
                        break;
                    }
                }
            }

            if (commonTarget == null)
            {
                if (lastUploadedTarget != null || lastUploadedDynamicRows)
                {
                    fastDecode.ResetActiveVocab(ctxPtr);
                    lastUploadedTarget = null;
                    lastUploadedDynamicRows = false;
                }

                return;
            }

            var groupTokenLists = new LLamaToken[groupIndices.Count][];
            for (var i = 0; i < groupIndices.Count; i++)
            {
                groupTokenLists[i] = tokenizedPrompts[groupIndices[i]];
            }

            var rows = activeVocabSets.GetActiveRowsForBatch(
                commonTarget.Value,
                groupTokenLists,
                ref activeRowsScratch,
                out var hasDynamic);

            if (!hasDynamic && !lastUploadedDynamicRows && lastUploadedTarget == commonTarget)
            {
                return;
            }

            if (fastDecode.SetActiveVocab(ctxPtr, rows) != 0)
            {
                lastUploadedTarget = commonTarget;
                lastUploadedDynamicRows = hasDynamic;
            }
            else
            {
                Log.Warning("Failed to upload MiLMMT batched active vocab rows ({RowCount}); falling back to full vocabulary.", rows.Length);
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

        internal static List<List<int>> PartitionBatchIndices(
            ReadOnlySpan<int> promptLengths,
            ReadOnlySpan<int> effectiveMaxTokens,
            int maxBatchSequences,
            int contextSize)
        {
            var groups = new List<List<int>>();
            var limit = Math.Max(1, maxBatchSequences);
            var budget = Math.Max(1, contextSize);

            List<int>? current = null;
            var currentTokens = 0;

            for (var i = 0; i < promptLengths.Length; i++)
            {
                var promptLen = promptLengths[i];
                var maxGen = effectiveMaxTokens[i];
                if (promptLen <= 0 || maxGen <= 0)
                {
                    continue;
                }

                var itemBudget = promptLen + maxGen;
                if (current != null && (current.Count >= limit || currentTokens + itemBudget > budget))
                {
                    groups.Add(current);
                    current = null;
                    currentTokens = 0;
                }

                if (current == null)
                {
                    current = new List<int>(limit);
                }

                current.Add(i);
                currentTokens += itemBudget;
            }

            if (current != null && current.Count > 0)
            {
                groups.Add(current);
            }

            return groups;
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
            if (batchSamplers != null)
            {
                for (var i = 0; i < batchSamplers.Length; i++)
                {
                    batchSamplers[i]?.Dispose();
                }

                batchSamplers = null;
            }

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

            [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
            private delegate int SampleGreedyFreqPenaltyBatchFn(
                nint ctx,
                int nOutputs,
                ref int penaltyTokens,
                ref int penaltyCounts,
                ref int nPenalties,
                int penaltyStride,
                float freqPenalty,
                ref int outTokens);

            private readonly EnableFastDecodeFn enableFastDecode;
            private readonly SetActiveVocabRefFn setActiveVocabRef;
            private readonly SetActiveVocabPtrFn setActiveVocabPtr;
            private readonly SampleGreedyFreqPenaltyFn sampleGreedyFreqPenalty;
            private readonly SampleGreedyFreqPenaltyBatchFn? sampleGreedyFreqPenaltyBatch;

            private MiLMMTFastDecodeNative(
                EnableFastDecodeFn enableFastDecode,
                SetActiveVocabRefFn setActiveVocabRef,
                SetActiveVocabPtrFn setActiveVocabPtr,
                SampleGreedyFreqPenaltyFn sampleGreedyFreqPenalty,
                SampleGreedyFreqPenaltyBatchFn? sampleGreedyFreqPenaltyBatch)
            {
                this.enableFastDecode = enableFastDecode;
                this.setActiveVocabRef = setActiveVocabRef;
                this.setActiveVocabPtr = setActiveVocabPtr;
                this.sampleGreedyFreqPenalty = sampleGreedyFreqPenalty;
                this.sampleGreedyFreqPenaltyBatch = sampleGreedyFreqPenaltyBatch;
            }

            internal bool SupportsBatchSample => sampleGreedyFreqPenaltyBatch != null;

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

                SampleGreedyFreqPenaltyBatchFn? sampleBatch = null;
                if (NativeLibrary.TryGetExport(module, "llama_milmmt_sample_greedy_freq_penalty_batch", out var pSampleBatch))
                {
                    sampleBatch = Marshal.GetDelegateForFunctionPointer<SampleGreedyFreqPenaltyBatchFn>(pSampleBatch);
                }

                return new MiLMMTFastDecodeNative(
                    Marshal.GetDelegateForFunctionPointer<EnableFastDecodeFn>(pEnable),
                    Marshal.GetDelegateForFunctionPointer<SetActiveVocabRefFn>(pSetVocab),
                    Marshal.GetDelegateForFunctionPointer<SetActiveVocabPtrFn>(pSetVocab),
                    Marshal.GetDelegateForFunctionPointer<SampleGreedyFreqPenaltyFn>(pSample),
                    sampleBatch);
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

            internal int SampleGreedyFreqPenaltyBatch(
                nint ctx,
                int nOutputs,
                ReadOnlySpan<int> penaltyTokens,
                ReadOnlySpan<int> penaltyCounts,
                ReadOnlySpan<int> nPenalties,
                int penaltyStride,
                float freqPenalty,
                Span<int> outTokens)
            {
                if (sampleGreedyFreqPenaltyBatch == null
                    || nOutputs <= 0
                    || outTokens.Length < nOutputs
                    || nPenalties.Length < nOutputs
                    || penaltyTokens.IsEmpty
                    || penaltyCounts.IsEmpty)
                {
                    return 0;
                }

                return sampleGreedyFreqPenaltyBatch(
                    ctx,
                    nOutputs,
                    ref MemoryMarshal.GetReference(penaltyTokens),
                    ref MemoryMarshal.GetReference(penaltyCounts),
                    ref MemoryMarshal.GetReference(nPenalties),
                    penaltyStride,
                    freqPenalty,
                    ref MemoryMarshal.GetReference(outTokens));
            }
        }
    }
}

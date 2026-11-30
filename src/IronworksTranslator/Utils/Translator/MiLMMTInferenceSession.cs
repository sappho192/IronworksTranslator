using LLama;
using LLama.Common;
using LLama.Native;
using Serilog;
using System.Text;

namespace IronworksTranslator.Utils.Translator
{
    /// <summary>
    /// Persistent single-sequence inference session that reuses a single <see cref="LLamaContext"/>,
    /// <see cref="LLamaBatch"/>, native sampler chain, and prefix KV cache across translation calls.
    /// Avoiding per-request context recreation preserves CUDA graphs and Vulkan pipeline/descriptor state.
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
        private bool disposed;

        internal MiLMMTInferenceSession(
            LLamaWeights weights,
            ModelParams modelParams,
            IReadOnlyList<string> stopStrings)
        {
            ArgumentNullException.ThrowIfNull(weights);
            ArgumentNullException.ThrowIfNull(modelParams);
            ArgumentNullException.ThrowIfNull(stopStrings);

            this.weights = weights;
            this.stopStrings = stopStrings;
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
            }
            catch
            {
                createdSampler?.Dispose();
                createdContext?.Dispose();
                throw;
            }
        }

        internal string Infer(string prompt, int maxTokens, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(disposed, this);

            if (string.IsNullOrEmpty(prompt) || maxTokens <= 0)
            {
                return string.Empty;
            }

            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                sampler.Reset();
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

                var generated = new StringBuilder(Math.Min(effectiveMaxTokens * 4, 1024));
                for (var step = 0; step < effectiveMaxTokens; step++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var token = sampler.Sample(context.NativeHandle, lastLogitIndex);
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
            cachedTokens.Clear();
            sampler.Dispose();
            context.Dispose();
        }
    }
}

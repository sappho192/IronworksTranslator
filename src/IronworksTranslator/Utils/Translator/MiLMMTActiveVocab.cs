using IronworksTranslator.Models.Enums;
using LLama;
using LLama.Native;
using System.Text;

namespace IronworksTranslator.Utils.Translator
{
    /// <summary>
    /// Fixed-size sliding window that tracks the last N generated token IDs and computes
    /// unique token occurrence counts for short-window frequency penalty sampling without
    /// per-token heap allocations.
    /// </summary>
    internal sealed class MiLMMTFrequencyPenaltyWindow
    {
        private readonly int[] ring;
        private int count;
        private int head;

        internal MiLMMTFrequencyPenaltyWindow(int capacity)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(capacity), "Capacity must be positive.");
            }

            ring = new int[capacity];
        }

        internal int Capacity => ring.Length;

        internal void Reset()
        {
            count = 0;
            head = 0;
        }

        internal void Accept(int tokenId)
        {
            ring[head] = tokenId;
            head = (head + 1) % ring.Length;
            if (count < ring.Length)
            {
                count++;
            }
        }

        internal int BuildUniquePenalties(Span<int> uniqueTokenIds, Span<int> uniqueCounts)
        {
            var unique = 0;
            var limit = Math.Min(uniqueTokenIds.Length, uniqueCounts.Length);
            for (var i = 0; i < count; i++)
            {
                var tokenId = ring[i];
                var found = false;
                for (var j = 0; j < unique; j++)
                {
                    if (uniqueTokenIds[j] == tokenId)
                    {
                        uniqueCounts[j]++;
                        found = true;
                        break;
                    }
                }

                if (!found && unique < limit)
                {
                    uniqueTokenIds[unique] = tokenId;
                    uniqueCounts[unique] = 1;
                    unique++;
                }
            }

            return unique;
        }
    }

    /// <summary>
    /// Pre-classified per-target-language active row tables for Gemma 3's 262k lm_head matrix.
    /// Restricting lm_head rows to target-language scripts + ASCII/symbols/control/byte-fallback
    /// plus ASCII/Latin prompt tokens dramatically cuts VRAM read traffic without modifying GGUF files.
    /// </summary>
    internal sealed class MiLMMTActiveVocabSets
    {
        private const int BaseSpecialAndByteLimit = 512;

        private readonly int[] koreanBaseRows;
        private readonly int[] japaneseBaseRows;
        private readonly int[] latinBaseRows;
        private readonly bool[] isKoreanBase;
        private readonly bool[] isJapaneseBase;
        private readonly bool[] isLatinSafe;
        private readonly int vocabSize;

        private MiLMMTActiveVocabSets(
            int vocabSize,
            int[] koreanBaseRows,
            int[] japaneseBaseRows,
            int[] latinBaseRows,
            bool[] isKoreanBase,
            bool[] isJapaneseBase,
            bool[] isLatinSafe)
        {
            this.vocabSize = vocabSize;
            this.koreanBaseRows = koreanBaseRows;
            this.japaneseBaseRows = japaneseBaseRows;
            this.latinBaseRows = latinBaseRows;
            this.isKoreanBase = isKoreanBase;
            this.isJapaneseBase = isJapaneseBase;
            this.isLatinSafe = isLatinSafe;
        }

        internal int KoreanRowCount => koreanBaseRows.Length;
        internal int JapaneseRowCount => japaneseBaseRows.Length;
        internal int LatinRowCount => latinBaseRows.Length;

        internal static MiLMMTActiveVocabSets Build(LLamaContext context, LLamaWeights weights)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(weights);

            var vocab = weights.Vocab;
            var vocabCount = vocab.Count;
            var koRows = new List<int>(32768);
            var jaRows = new List<int>(52000);
            var latinRows = new List<int>(165000);
            var koMask = new bool[vocabCount];
            var jaMask = new bool[vocabCount];
            var latinSafeMask = new bool[vocabCount];

            Span<byte> pieceBytes = stackalloc byte[512];
            for (var id = 0; id < vocabCount; id++)
            {
                var token = (LLamaToken)id;
                var isBaseSpecial = id < BaseSpecialAndByteLimit
                    || token.IsEndOfGeneration(vocab)
                    || token.IsControl(vocab);

                string piece;
                try
                {
                    var len = context.NativeHandle.TokenToSpan(token, pieceBytes);
                    piece = len > 0 && len <= pieceBytes.Length
                        ? Encoding.UTF8.GetString(pieceBytes[..(int)len])
                        : string.Empty;
                }
                catch
                {
                    piece = string.Empty;
                }

                ClassifyPiece(
                    id,
                    piece,
                    isBaseSpecial,
                    out var inKorean,
                    out var inJapanese,
                    out var inLatin);

                if (inKorean)
                {
                    koRows.Add(id);
                    koMask[id] = true;
                }

                if (inJapanese)
                {
                    jaRows.Add(id);
                    jaMask[id] = true;
                }

                if (inLatin)
                {
                    latinRows.Add(id);
                    latinSafeMask[id] = true;
                }
            }

            return new MiLMMTActiveVocabSets(
                vocabCount,
                koRows.ToArray(),
                jaRows.ToArray(),
                latinRows.ToArray(),
                koMask,
                jaMask,
                latinSafeMask);
        }

        internal static void ClassifyPiece(
            int tokenId,
            string piece,
            bool isBaseSpecial,
            out bool inKorean,
            out bool inJapanese,
            out bool inLatin)
        {
            if (piece.StartsWith("<unused", StringComparison.Ordinal))
            {
                inKorean = false;
                inJapanese = false;
                inLatin = false;
                return;
            }

            if (isBaseSpecial)
            {
                inKorean = true;
                inJapanese = true;
                inLatin = true;
                return;
            }

            // Strip SentencePiece leading/internal space marker (U+2581) and ASCII spaces for script analysis.
            var strippedLen = 0;
            var hasHangul = false;
            var hasKana = false;
            var hasCjk = false;
            var allSymOrNum = true;
            var allAscii = true;
            var allLatinSafe = true;
            var allKoreanSafe = true;
            var allJapaneseSafe = true;

            for (var i = 0; i < piece.Length; i++)
            {
                var ch = piece[i];
                if (ch == '\u2581')
                {
                    continue;
                }

                strippedLen++;
                var cp = (int)ch;

                var isAscii = cp <= 0x007F;
                var isLatinExt = cp <= 0x024F || (cp >= 0x1E00 && cp <= 0x1EFF);
                var isGreek = cp >= 0x0370 && cp <= 0x03FF;
                var isHangul = (cp >= 0xAC00 && cp <= 0xD7AF)
                    || (cp >= 0x3130 && cp <= 0x318F)
                    || (cp >= 0x1100 && cp <= 0x11FF);
                var isKana = (cp >= 0x3040 && cp <= 0x30FF)
                    || (cp >= 0x31F0 && cp <= 0x31FF)
                    || (cp >= 0xFF66 && cp <= 0xFF9F);
                var isCjk = (cp >= 0x3005 && cp <= 0x3007)
                    || (cp >= 0x3031 && cp <= 0x303F)
                    || (cp >= 0x3200 && cp <= 0x33FF)
                    || (cp >= 0x3400 && cp <= 0x4DBF)
                    || (cp >= 0x4E00 && cp <= 0x9FFF)
                    || (cp >= 0xF900 && cp <= 0xFAFF);
                var isPunctSym = !isKana
                    && !isCjk
                    && ((cp >= 0x2000 && cp <= 0x27BF)
                        || (cp >= 0x3000 && cp <= 0x303F)
                        || (cp >= 0xFF00 && cp <= 0xFFEF));

                if (isHangul)
                {
                    hasHangul = true;
                }

                if (isKana)
                {
                    hasKana = true;
                }

                if (isCjk)
                {
                    hasCjk = true;
                }

                if (!isAscii)
                {
                    allAscii = false;
                }

                if (char.IsLetter(ch) || !(isLatinExt || isPunctSym || isGreek))
                {
                    allSymOrNum = false;
                }

                if (!(isLatinExt || isPunctSym || isGreek))
                {
                    allLatinSafe = false;
                }

                if (!(isAscii || isHangul || isPunctSym || isGreek || isLatinExt))
                {
                    allKoreanSafe = false;
                }

                if (!(isAscii || isKana || isCjk || isPunctSym || isGreek || isLatinExt))
                {
                    allJapaneseSafe = false;
                }
            }

            if (strippedLen == 0)
            {
                inKorean = true;
                inJapanese = true;
                inLatin = true;
                return;
            }

            inKorean = (hasHangul && allKoreanSafe)
                || allSymOrNum
                || (allAscii && strippedLen <= 3);

            inJapanese = ((hasKana || hasCjk) && allJapaneseSafe)
                || allSymOrNum
                || (allAscii && strippedLen <= 3);

            inLatin = allLatinSafe;
        }

        internal ReadOnlySpan<int> GetActiveRowsForRequest(
            TranslationLanguageCode targetLanguage,
            ReadOnlySpan<LLamaToken> promptTokens,
            ref int[]? scratchBuffer,
            out bool hasDynamicAdditions)
        {
            int[] baseRows;
            bool[]? baseMask;

            switch (targetLanguage)
            {
                case TranslationLanguageCode.Korean:
                    baseRows = koreanBaseRows;
                    baseMask = isKoreanBase;
                    break;
                case TranslationLanguageCode.Japanese:
                    baseRows = japaneseBaseRows;
                    baseMask = isJapaneseBase;
                    break;
                default:
                    hasDynamicAdditions = false;
                    return latinBaseRows;
            }

            // Collect any ASCII/Latin tokens appearing in the prompt that are not in the base set
            // so English proper nouns, abbreviations, or glossary targets can be copied verbatim.
            Span<int> extra = stackalloc int[256];
            var extraCount = 0;

            for (var i = 0; i < promptTokens.Length; i++)
            {
                var id = (int)promptTokens[i];
                if ((uint)id >= (uint)vocabSize || baseMask[id] || !isLatinSafe[id])
                {
                    continue;
                }

                var dup = false;
                for (var j = 0; j < extraCount; j++)
                {
                    if (extra[j] == id)
                    {
                        dup = true;
                        break;
                    }
                }

                if (!dup && extraCount < extra.Length)
                {
                    extra[extraCount++] = id;
                }
            }

            if (extraCount == 0)
            {
                hasDynamicAdditions = false;
                return baseRows;
            }

            hasDynamicAdditions = true;
            var totalLen = baseRows.Length + extraCount;
            if (scratchBuffer == null || scratchBuffer.Length < totalLen)
            {
                scratchBuffer = new int[totalLen + 256];
            }

            baseRows.AsSpan().CopyTo(scratchBuffer);
            extra[..extraCount].CopyTo(scratchBuffer.AsSpan(baseRows.Length));
            return scratchBuffer.AsSpan(0, totalLen);
        }

        internal ReadOnlySpan<int> GetActiveRowsForBatch(
            TranslationLanguageCode targetLanguage,
            IReadOnlyList<LLamaToken[]> promptTokenLists,
            ref int[]? scratchBuffer,
            out bool hasDynamicAdditions)
        {
            int[] baseRows;
            bool[]? baseMask;

            switch (targetLanguage)
            {
                case TranslationLanguageCode.Korean:
                    baseRows = koreanBaseRows;
                    baseMask = isKoreanBase;
                    break;
                case TranslationLanguageCode.Japanese:
                    baseRows = japaneseBaseRows;
                    baseMask = isJapaneseBase;
                    break;
                default:
                    hasDynamicAdditions = false;
                    return latinBaseRows;
            }

            Span<int> extra = stackalloc int[512];
            var extraCount = 0;

            for (var p = 0; p < promptTokenLists.Count; p++)
            {
                var tokens = promptTokenLists[p];
                for (var i = 0; i < tokens.Length; i++)
                {
                    var id = (int)tokens[i];
                    if ((uint)id >= (uint)vocabSize || baseMask[id] || !isLatinSafe[id])
                    {
                        continue;
                    }

                    var dup = false;
                    for (var j = 0; j < extraCount; j++)
                    {
                        if (extra[j] == id)
                        {
                            dup = true;
                            break;
                        }
                    }

                    if (!dup && extraCount < extra.Length)
                    {
                        extra[extraCount++] = id;
                    }
                }
            }

            if (extraCount == 0)
            {
                hasDynamicAdditions = false;
                return baseRows;
            }

            hasDynamicAdditions = true;
            var totalLen = baseRows.Length + extraCount;
            if (scratchBuffer == null || scratchBuffer.Length < totalLen)
            {
                scratchBuffer = new int[totalLen + 256];
            }

            baseRows.AsSpan().CopyTo(scratchBuffer);
            extra[..extraCount].CopyTo(scratchBuffer.AsSpan(baseRows.Length));
            return scratchBuffer.AsSpan(0, totalLen);
        }
    }
}

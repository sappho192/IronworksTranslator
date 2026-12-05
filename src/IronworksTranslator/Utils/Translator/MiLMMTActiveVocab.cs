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
    /// Restricting lm_head rows to target-language scripts + emoji/kaomoji/symbols/control/byte-fallback
    /// + high-frequency ASCII words plus safe prompt-token pass-through cuts VRAM read traffic
    /// without modifying GGUF files or breaking emoji/brand-word/kaomoji outputs.
    /// </summary>
    internal sealed class MiLMMTActiveVocabSets
    {
        private const int BaseSpecialAndByteLimit = 512;
        internal const int CommonAsciiTokenIdCutoff = 80000;

        private readonly int[] koreanBaseRows;
        private readonly int[] japaneseBaseRows;
        private readonly int[] latinBaseRows;
        private readonly bool[] isKoreanBase;
        private readonly bool[] isJapaneseBase;
        private readonly bool[] isLatinBase;
        private readonly bool[] isUnused;
        private readonly bool[] hasHangulScript;
        private readonly bool[] hasJapaneseScript;
        private readonly int vocabSize;

        private MiLMMTActiveVocabSets(
            int vocabSize,
            int[] koreanBaseRows,
            int[] japaneseBaseRows,
            int[] latinBaseRows,
            bool[] isKoreanBase,
            bool[] isJapaneseBase,
            bool[] isLatinBase,
            bool[] isUnused,
            bool[] hasHangulScript,
            bool[] hasJapaneseScript)
        {
            this.vocabSize = vocabSize;
            this.koreanBaseRows = koreanBaseRows;
            this.japaneseBaseRows = japaneseBaseRows;
            this.latinBaseRows = latinBaseRows;
            this.isKoreanBase = isKoreanBase;
            this.isJapaneseBase = isJapaneseBase;
            this.isLatinBase = isLatinBase;
            this.isUnused = isUnused;
            this.hasHangulScript = hasHangulScript;
            this.hasJapaneseScript = hasJapaneseScript;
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
            var koRows = new List<int>(72000);
            var jaRows = new List<int>(92000);
            var latinRows = new List<int>(172000);
            var koMask = new bool[vocabCount];
            var jaMask = new bool[vocabCount];
            var latinMask = new bool[vocabCount];
            var unusedMask = new bool[vocabCount];
            var hangulMask = new bool[vocabCount];
            var japaneseScriptMask = new bool[vocabCount];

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
                    out var inLatin,
                    out var isUnusedToken,
                    out var containsHangul,
                    out var containsJapaneseScript);

                if (isUnusedToken)
                {
                    unusedMask[id] = true;
                }

                if (containsHangul)
                {
                    hangulMask[id] = true;
                }

                if (containsJapaneseScript)
                {
                    japaneseScriptMask[id] = true;
                }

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
                    latinMask[id] = true;
                }
            }

            return new MiLMMTActiveVocabSets(
                vocabCount,
                koRows.ToArray(),
                jaRows.ToArray(),
                latinRows.ToArray(),
                koMask,
                jaMask,
                latinMask,
                unusedMask,
                hangulMask,
                japaneseScriptMask);
        }

        internal static void ClassifyPiece(
            int tokenId,
            string piece,
            bool isBaseSpecial,
            out bool inKorean,
            out bool inJapanese,
            out bool inLatin)
        {
            ClassifyPiece(
                tokenId,
                piece,
                isBaseSpecial,
                out inKorean,
                out inJapanese,
                out inLatin,
                out _,
                out _,
                out _);
        }

        internal static void ClassifyPiece(
            int tokenId,
            string piece,
            bool isBaseSpecial,
            out bool inKorean,
            out bool inJapanese,
            out bool inLatin,
            out bool isUnusedToken,
            out bool containsHangul,
            out bool containsJapaneseScript)
        {
            if (piece.StartsWith("<unused", StringComparison.Ordinal))
            {
                inKorean = false;
                inJapanese = false;
                inLatin = false;
                isUnusedToken = true;
                containsHangul = false;
                containsJapaneseScript = false;
                return;
            }

            isUnusedToken = false;

            if (isBaseSpecial)
            {
                inKorean = true;
                inJapanese = true;
                inLatin = true;
                containsHangul = false;
                containsJapaneseScript = false;
                return;
            }

            // Strip SentencePiece leading/internal space marker (U+2581) for script analysis.
            var strippedLen = 0;
            var hasHangul = false;
            var hasKana = false;
            var hasCjk = false;
            var hasEmojiOrPictograph = false;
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

                // UTF-16 surrogates (U+10000+ astral planes: emojis, pictographs, dingbats) plus
                // variation selectors (FE00..FE0F), ZWJ (200D), keycap combiner (20E3), and kaomoji glyphs.
                var isEmojiOrKaomoji = char.IsSurrogate(ch)
                    || (cp >= 0x2600 && cp <= 0x27BF)
                    || (cp >= 0xFE00 && cp <= 0xFE0F)
                    || cp == 0x200D
                    || cp == 0x20E3
                    || cp == 0x309E // hiragana voiced iteration mark used in kaomoji (^^ゞ
                    || cp == 0x30FB // katakana middle dot used heavily in kaomoji (´・ω・｀)
                    || cp == 0x30FE // katakana voiced iteration mark used in kaomoji ヾ(＾∇＾)
                    || cp == 0xFF89 // halfwidth katakana NO waving hand in kaomoji ( ･ω･)ﾉ
                    || cp == 0xFF9E // halfwidth voiced sound mark
                    || cp == 0xFF9F // halfwidth semi-voiced mark (ﾟ∀ﾟ)
                    || (cp >= 0x0250 && cp <= 0x02AF); // IPA extensions used in kaomoji (ʕ•ᴥ•ʔ)

                var isAscii = cp <= 0x007F;
                var isLatinExt = cp <= 0x024F || (cp >= 0x1E00 && cp <= 0x1EFF);
                var isGreek = cp >= 0x0370 && cp <= 0x03FF;
                var isHangul = (cp >= 0xAC00 && cp <= 0xD7AF)
                    || (cp >= 0x3130 && cp <= 0x318F)
                    || (cp >= 0x1100 && cp <= 0x11FF);
                var isKana = !isEmojiOrKaomoji
                    && ((cp >= 0x3040 && cp <= 0x30FF)
                        || (cp >= 0x31F0 && cp <= 0x31FF)
                        || (cp >= 0xFF66 && cp <= 0xFF9F));
                var isCjk = (cp >= 0x3005 && cp <= 0x3007)
                    || (cp >= 0x3031 && cp <= 0x303F)
                    || (cp >= 0x3200 && cp <= 0x33FF)
                    || (cp >= 0x3400 && cp <= 0x4DBF)
                    || (cp >= 0x4E00 && cp <= 0x9FFF)
                    || (cp >= 0xF900 && cp <= 0xFAFF);
                var isPunctSym = !isKana
                    && !isCjk
                    && (isEmojiOrKaomoji
                        || (cp >= 0x2000 && cp <= 0x27BF)
                        || (cp >= 0x3000 && cp <= 0x303F)
                        || (cp >= 0xFF00 && cp <= 0xFFEF));

                if (isEmojiOrKaomoji)
                {
                    hasEmojiOrPictograph = true;
                }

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

                if ((!isEmojiOrKaomoji && char.IsLetter(ch)) || !(isLatinExt || isPunctSym || isGreek))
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

            containsHangul = hasHangul;
            containsJapaneseScript = hasKana || hasCjk;

            if (strippedLen == 0)
            {
                inKorean = true;
                inJapanese = true;
                inLatin = true;
                return;
            }

            var isCommonAscii = allAscii && (strippedLen <= 3 || tokenId < CommonAsciiTokenIdCutoff);

            inKorean = (hasHangul && allKoreanSafe)
                || allSymOrNum
                || hasEmojiOrPictograph && allKoreanSafe
                || isCommonAscii;

            inJapanese = ((hasKana || hasCjk) && allJapaneseSafe)
                || allSymOrNum
                || hasEmojiOrPictograph && allJapaneseSafe
                || isCommonAscii;

            inLatin = allLatinSafe;
        }

        internal ReadOnlySpan<int> GetActiveRowsForRequest(
            TranslationLanguageCode targetLanguage,
            ReadOnlySpan<LLamaToken> promptTokens,
            ref int[]? scratchBuffer,
            out bool hasDynamicAdditions)
        {
            ResolveTargetTables(targetLanguage, out var baseRows, out var baseMask);

            Span<int> extra = stackalloc int[256];
            var extraCount = 0;

            for (var i = 0; i < promptTokens.Length; i++)
            {
                var id = (int)promptTokens[i];
                if (!CanPassThroughPromptToken(id, targetLanguage, baseMask))
                {
                    continue;
                }

                AppendUnique(extra, ref extraCount, id);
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
            ResolveTargetTables(targetLanguage, out var baseRows, out var baseMask);

            Span<int> extra = stackalloc int[512];
            var extraCount = 0;

            for (var p = 0; p < promptTokenLists.Count; p++)
            {
                var tokens = promptTokenLists[p];
                for (var i = 0; i < tokens.Length; i++)
                {
                    var id = (int)tokens[i];
                    if (!CanPassThroughPromptToken(id, targetLanguage, baseMask))
                    {
                        continue;
                    }

                    AppendUnique(extra, ref extraCount, id);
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

        private void ResolveTargetTables(
            TranslationLanguageCode targetLanguage,
            out int[] baseRows,
            out bool[] baseMask)
        {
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
                    baseRows = latinBaseRows;
                    baseMask = isLatinBase;
                    break;
            }
        }

        private bool CanPassThroughPromptToken(int id, TranslationLanguageCode targetLanguage, bool[] baseMask)
        {
            if ((uint)id >= (uint)vocabSize || baseMask[id] || isUnused[id])
            {
                return false;
            }

            // Allow verbatim copy of any non-target-conflict prompt token (e.g. brand words,
            // URLs, Cyrillic/foreign proper nouns, rare symbols), while blocking source-script
            // leakage from Hangul/Kana/CJK when translating into a different script.
            if (targetLanguage != TranslationLanguageCode.Korean && hasHangulScript[id])
            {
                return false;
            }

            if (targetLanguage != TranslationLanguageCode.Japanese && hasJapaneseScript[id])
            {
                return false;
            }

            return true;
        }

        private static void AppendUnique(Span<int> buffer, ref int count, int value)
        {
            for (var j = 0; j < count; j++)
            {
                if (buffer[j] == value)
                {
                    return;
                }
            }

            if (count < buffer.Length)
            {
                buffer[count++] = value;
            }
        }
    }
}

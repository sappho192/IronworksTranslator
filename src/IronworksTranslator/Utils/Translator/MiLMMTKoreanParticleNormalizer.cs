using System.Collections.Frozen;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace IronworksTranslator.Utils.Translator
{
    public enum KoreanParticleNormalizerMode
    {
        Disabled = 0,
        Shadow = 1,
        Active = 2,
    }

    public readonly record struct KoreanParticleEdit(
        string Stem,
        string FoundParticle,
        string ExpectedParticle,
        string SpanText);

    public readonly record struct KoreanParticleNormalizerTelemetrySnapshot(
        long TotalEvaluated,
        long TotalItemsWithDetectedEdits,
        long TotalEditsDetected,
        long TotalEditsApplied);

    public readonly record struct KoreanParticleNormalizationResult(
        string OutputText,
        IReadOnlyList<KoreanParticleEdit> DetectedEdits,
        bool AppliedToOutput);

    /// <summary>
    /// Deterministic closed-class Korean particle allomorph normalizer (Option 1 Hybrid Boundary).
    /// Synchronized 1:1 with <c>anyder.controllable.morphology.normalize_known_span_ko_particles</c> via
    /// shared SSOT <c>ko_josa_allomorph_spec.json</c>, <c>loanword_coda_lexicon.tsv</c>, and <c>ko_josa_golden.json</c>.
    /// Strictly scoped to active Glossary/DNT target spans and numeric version tokens with confirmed non-UNKNOWN codas;
    /// never touches ordinary Hangul prose stems, unverified foreign stems (ABSTAIN), URLs, or code blocks.
    /// </summary>
    public sealed class MiLMMTKoreanParticleNormalizer
    {
        private const string SpecResourceName = "IronworksTranslator.Resources.KoreanJosa.ko_josa_allomorph_spec.json";
        private const string LexiconResourceName = "IronworksTranslator.Resources.KoreanJosa.loanword_coda_lexicon.tsv";

        private static readonly HashSet<char> ClosingWrappers =
        [
            '"', '\'', '\u201D', '\u2019', '`', ')', ']', '}', '\u3009', '\u300B', '\u300D', '\u300F', '\u3011',
        ];

        private static readonly Regex FencedCodeRegex = new(@"```[^\n`]*\n[\s\S]*?```", RegexOptions.Compiled);
        private static readonly Regex UrlSpanRegex = new(@"https?://\S+", RegexOptions.Compiled);
        private static readonly Regex InlineCodeInternalRegex = new(
            @"`[^`\n]+`(?!(?:으로|이랑|이나|이라고|이라는|이에요|예요|이야|[이가은는을를과와로나야]))",
            RegexOptions.Compiled);
        private static readonly Regex AsciiAlphaTermRegex = new(
            @"^(?:[A-Za-z][A-Za-z0-9_.\-]*[A-Za-z0-9]|[A-Za-z])$",
            RegexOptions.Compiled);
        private static readonly Regex TailNumericRegex = new(@"(?:[vV]?\d+(?:\.\d+)+|\d+)$", RegexOptions.Compiled);
        private static readonly Regex TailAlphaRegex = new(@"[A-Za-z]+$", RegexOptions.Compiled);
        private static readonly Regex CamelSubwordsRegex = new(@"[A-Z]+(?=[A-Z][a-z]|$)|[A-Z]?[a-z]+", RegexOptions.Compiled);
        private static readonly Regex NumericVersionSpanRegex = new(
            @"(?<![A-Za-z0-9_/@.-])(?:[vV]?\d+(?:\.\d+)+|\d{1,12})(?![A-Za-z0-9_.-])",
            RegexOptions.Compiled);

        private static readonly Lazy<MiLMMTKoreanParticleNormalizer> LazyDefault = new(LoadEmbeddedDefault);

        private readonly FrozenDictionary<string, ParticleRule> _particlePairs;
        private readonly FrozenDictionary<char, string> _sinoKoreanDigitCodas;
        private readonly FrozenDictionary<char, string> _letterSpelledCodas;
        private readonly FrozenSet<string> _letterSpelledAcronyms;
        private readonly FrozenDictionary<string, string> _wordReadAcronymCodas;
        private readonly InvariantSuffixRule[] _invariantSuffixRules;
        private readonly FrozenDictionary<string, string> _loanwordCodaLexicon;
        private readonly Regex _josaAfterSpanRegex;

        private long _totalEvaluated;
        private long _totalItemsWithDetectedEdits;
        private long _totalEditsDetected;
        private long _totalEditsApplied;

        private MiLMMTKoreanParticleNormalizer(
            FrozenDictionary<string, ParticleRule> particlePairs,
            FrozenDictionary<char, string> sinoKoreanDigitCodas,
            FrozenDictionary<char, string> letterSpelledCodas,
            FrozenSet<string> letterSpelledAcronyms,
            FrozenDictionary<string, string> wordReadAcronymCodas,
            InvariantSuffixRule[] invariantSuffixRules,
            FrozenDictionary<string, string> loanwordCodaLexicon,
            Regex josaAfterSpanRegex)
        {
            _particlePairs = particlePairs;
            _sinoKoreanDigitCodas = sinoKoreanDigitCodas;
            _letterSpelledCodas = letterSpelledCodas;
            _letterSpelledAcronyms = letterSpelledAcronyms;
            _wordReadAcronymCodas = wordReadAcronymCodas;
            _invariantSuffixRules = invariantSuffixRules;
            _loanwordCodaLexicon = loanwordCodaLexicon;
            _josaAfterSpanRegex = josaAfterSpanRegex;
        }

        public static MiLMMTKoreanParticleNormalizer Default => LazyDefault.Value;

        public KoreanParticleNormalizerTelemetrySnapshot GetTelemetrySnapshot()
        {
            return new KoreanParticleNormalizerTelemetrySnapshot(
                Interlocked.Read(ref _totalEvaluated),
                Interlocked.Read(ref _totalItemsWithDetectedEdits),
                Interlocked.Read(ref _totalEditsDetected),
                Interlocked.Read(ref _totalEditsApplied));
        }

        public static MiLMMTKoreanParticleNormalizer FromPayloads(string specJson, string lexiconTsv)
        {
            if (string.IsNullOrWhiteSpace(specJson))
            {
                throw new InvalidDataException("Korean particle specification JSON cannot be empty.");
            }

            if (string.IsNullOrWhiteSpace(lexiconTsv))
            {
                throw new InvalidDataException("Korean loanword coda lexicon TSV cannot be empty.");
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(specJson);
            }
            catch (JsonException ex)
            {
                throw new InvalidDataException("Malformed Korean particle specification JSON.", ex);
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("particle_pairs", out var pairsElem)
                    || pairsElem.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("sino_korean_digits", out var digitsElem)
                    || digitsElem.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException("Missing required sections ('particle_pairs' or 'sino_korean_digits') in Korean particle specification.");
                }

                var validCodas = new HashSet<string>(StringComparer.Ordinal) { "V", "L", "C" };

                var pairs = new Dictionary<string, ParticleRule>(StringComparer.Ordinal);
                foreach (var prop in pairsElem.EnumerateObject())
                {
                    if (prop.Value.ValueKind != JsonValueKind.Object
                        || !prop.Value.TryGetProperty("opposite", out var oppElem)
                        || oppElem.ValueKind != JsonValueKind.String
                        || !prop.Value.TryGetProperty("allowed_codas", out var allowedElem)
                        || allowedElem.ValueKind != JsonValueKind.Array)
                    {
                        throw new InvalidDataException($"Malformed particle_pairs entry '{prop.Name}'.");
                    }

                    var opp = oppElem.GetString();
                    if (string.IsNullOrWhiteSpace(opp))
                    {
                        throw new InvalidDataException($"Empty opposite particle for '{prop.Name}'.");
                    }

                    var allowed = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var cElem in allowedElem.EnumerateArray())
                    {
                        var cStr = cElem.GetString() ?? string.Empty;
                        if (!validCodas.Contains(cStr))
                        {
                            throw new InvalidDataException($"Invalid coda '{cStr}' in particle_pairs['{prop.Name}'].");
                        }

                        allowed.Add(cStr);
                    }

                    pairs[prop.Name] = new ParticleRule(opp, allowed.ToFrozenSet(StringComparer.Ordinal));
                }

                if (pairs.Count == 0)
                {
                    throw new InvalidDataException("particle_pairs must contain at least one rule.");
                }

                var digits = new Dictionary<char, string>();
                foreach (var prop in digitsElem.EnumerateObject())
                {
                    if (prop.Name.Length != 1
                        || !char.IsAsciiDigit(prop.Name[0])
                        || prop.Value.ValueKind != JsonValueKind.Object
                        || !prop.Value.TryGetProperty("coda", out var cElem))
                    {
                        throw new InvalidDataException($"Malformed sino_korean_digits entry '{prop.Name}'.");
                    }

                    var cStr = cElem.GetString() ?? string.Empty;
                    if (!validCodas.Contains(cStr))
                    {
                        throw new InvalidDataException($"Invalid coda '{cStr}' in sino_korean_digits['{prop.Name}'].");
                    }

                    digits[prop.Name[0]] = cStr;
                }

                var letterCodas = new Dictionary<char, string>();
                if (root.TryGetProperty("letter_spelled_codas", out var lcElem) && lcElem.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in lcElem.EnumerateObject())
                    {
                        var cStr = prop.Value.GetString() ?? string.Empty;
                        if (prop.Name.Length != 1 || !validCodas.Contains(cStr))
                        {
                            throw new InvalidDataException($"Malformed letter_spelled_codas entry '{prop.Name}'.");
                        }

                        letterCodas[char.ToUpperInvariant(prop.Name[0])] = cStr;
                    }
                }

                var letterAcronyms = new HashSet<string>(StringComparer.Ordinal);
                if (root.TryGetProperty("letter_spelled_acronyms", out var laElem) && laElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in laElem.EnumerateArray())
                    {
                        var s = item.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(s))
                        {
                            letterAcronyms.Add(s);
                        }
                    }
                }

                var wordAcronyms = new Dictionary<string, string>(StringComparer.Ordinal);
                if (root.TryGetProperty("word_read_acronyms", out var waElem) && waElem.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in waElem.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Object
                            || !prop.Value.TryGetProperty("coda", out var cElem))
                        {
                            throw new InvalidDataException($"Malformed word_read_acronyms entry '{prop.Name}'.");
                        }

                        var cStr = cElem.GetString() ?? string.Empty;
                        if (!validCodas.Contains(cStr))
                        {
                            throw new InvalidDataException($"Invalid coda '{cStr}' in word_read_acronyms['{prop.Name}'].");
                        }

                        wordAcronyms[prop.Name] = cStr;
                    }
                }

                var suffixRules = new List<InvariantSuffixRule>();
                if (root.TryGetProperty("invariant_suffix_codas", out var sufElem) && sufElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in sufElem.EnumerateArray())
                    {
                        var suf = item.GetProperty("suffix").GetString() ?? string.Empty;
                        var minLen = item.GetProperty("min_len").GetInt32();
                        var coda = item.GetProperty("coda").GetString() ?? string.Empty;
                        if (string.IsNullOrEmpty(suf) || !validCodas.Contains(coda))
                        {
                            throw new InvalidDataException($"Malformed invariant_suffix_codas entry for '{suf}'.");
                        }

                        suffixRules.Add(new InvariantSuffixRule(suf, minLen, coda));
                    }
                }

                var lexicon = new Dictionary<string, string>(StringComparer.Ordinal);
                using (var reader = new StringReader(lexiconTsv))
                {
                    string? rawLine;
                    var lineNo = 0;
                    while ((rawLine = reader.ReadLine()) != null)
                    {
                        lineNo++;
                        var trimmed = rawLine.Trim();
                        if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                        {
                            continue;
                        }

                        var parts = trimmed.Split('\t');
                        if (parts.Length != 4)
                        {
                            throw new InvalidDataException($"Malformed loanword_coda_lexicon.tsv entry at line {lineNo}: '{rawLine}'.");
                        }

                        var stem = parts[0].Trim().ToLowerInvariant();
                        var coda = parts[2].Trim();
                        if (stem.Length == 0 || !validCodas.Contains(coda))
                        {
                            throw new InvalidDataException($"Invalid loanword_coda_lexicon.tsv coda '{coda}' at line {lineNo}.");
                        }

                        lexicon[stem] = coda;
                    }
                }

                var josaAlts = string.Join(
                    "|",
                    pairs.Keys
                        .OrderByDescending(static k => k.Length)
                        .ThenBy(static k => k, StringComparer.Ordinal)
                        .Select(Regex.Escape));
                var josaAfterRegex = new Regex(
                    @"^([`'""\u201D\u2019)\]\}]?)(" + josaAlts + @")(?=$|[\s.,!?;:)\]}\u201D\u2019'""])",
                    RegexOptions.Compiled);

                return new MiLMMTKoreanParticleNormalizer(
                    pairs.ToFrozenDictionary(StringComparer.Ordinal),
                    digits.ToFrozenDictionary(),
                    letterCodas.ToFrozenDictionary(),
                    letterAcronyms.ToFrozenSet(StringComparer.Ordinal),
                    wordAcronyms.ToFrozenDictionary(StringComparer.Ordinal),
                    [.. suffixRules],
                    lexicon.ToFrozenDictionary(StringComparer.Ordinal),
                    josaAfterRegex);
            }
        }

        public string? ResolveStemCoda(string? stem)
        {
            if (string.IsNullOrWhiteSpace(stem))
            {
                return null;
            }

            var s = stem.AsSpan().Trim();
            while (s.Length > 0 && ClosingWrappers.Contains(s[^1]))
            {
                s = s[..^1].Trim();
            }

            if (s.Length == 0)
            {
                return null;
            }

            var lastCh = s[^1];
            if (lastCh is >= '\uAC00' and <= '\uD7A3')
            {
                var coda = (lastCh - '\uAC00') % 28;
                return coda switch
                {
                    0 => "V",
                    8 => "L",
                    _ => "C",
                };
            }

            var trimmedStr = s.ToString();
            if (char.IsAsciiDigit(lastCh))
            {
                var numMatch = TailNumericRegex.Match(trimmedStr);
                if (!numMatch.Success)
                {
                    return null;
                }

                var digitCount = 0;
                foreach (var ch in numMatch.Value)
                {
                    if (char.IsAsciiDigit(ch))
                    {
                        digitCount++;
                    }
                }

                if (digitCount is 0 or > 12)
                {
                    return null;
                }

                return _sinoKoreanDigitCodas.TryGetValue(lastCh, out var digitCoda) ? digitCoda : null;
            }

            var alphaMatch = TailAlphaRegex.Match(trimmedStr);
            if (!alphaMatch.Success)
            {
                return null;
            }

            var word = alphaMatch.Value;

            // 1. Exact acronym match
            if (_wordReadAcronymCodas.TryGetValue(word, out var wordAcronymCoda))
            {
                return wordAcronymCoda;
            }

            if (_letterSpelledAcronyms.Contains(word)
                && _letterSpelledCodas.TryGetValue(char.ToUpperInvariant(word[^1]), out var acronymLetterCoda))
            {
                return acronymLetterCoda;
            }

            if (word.Length == 1
                && char.IsAsciiLetterUpper(word[0])
                && _letterSpelledCodas.TryGetValue(word[0], out var singleLetterCoda))
            {
                return singleLetterCoda;
            }

            // 2. Exact full-word lexicon match
            var lowerWord = word.ToLowerInvariant();
            if (_loanwordCodaLexicon.TryGetValue(lowerWord, out var lexCoda))
            {
                return lexCoda;
            }

            // 3. CamelCase / PascalCase tail component (`ChronoMesh` -> `Mesh`, `PostgreSQL` -> `SQL`, `SimpleWeb` -> `Web`)
            var subMatches = CamelSubwordsRegex.Matches(word);
            if (subMatches.Count >= 2)
            {
                var tail = subMatches[^1].Value;
                if (_wordReadAcronymCodas.TryGetValue(tail, out var tailWordAcronymCoda))
                {
                    return tailWordAcronymCoda;
                }

                if (IsAllAsciiUpper(tail)
                    && _letterSpelledAcronyms.Contains(tail)
                    && _letterSpelledCodas.TryGetValue(tail[^1], out var tailLetterCoda))
                {
                    return tailLetterCoda;
                }

                if (tail.Length >= 3 && _loanwordCodaLexicon.TryGetValue(tail.ToLowerInvariant(), out var tailLexCoda))
                {
                    return tailLexCoda;
                }
            }

            // 4. Strictly invariant morphological suffixes
            foreach (var rule in _invariantSuffixRules)
            {
                if (lowerWord.Length >= rule.MinLength && lowerWord.EndsWith(rule.Suffix, StringComparison.Ordinal))
                {
                    return rule.Coda;
                }
            }

            // 5. Unverified or ambiguous stem -> ABSTAIN (`null`)
            return null;
        }

        public KoreanParticleNormalizationResult Normalize(
            string? text,
            IReadOnlyList<MiLMMTGlossaryTerm>? activeGlossaryTerms = null,
            KoreanParticleNormalizerMode mode = KoreanParticleNormalizerMode.Active,
            bool allowNumericVersions = true)
        {
            if (string.IsNullOrWhiteSpace(text) || mode == KoreanParticleNormalizerMode.Disabled)
            {
                return new KoreanParticleNormalizationResult(text ?? string.Empty, [], false);
            }

            Interlocked.Increment(ref _totalEvaluated);

            var masked = MaskNonProse(text);
            var candidateSpans = new List<CandidateSpan>();
            var occupied = new List<(int Start, int End)>();

            // (a) Active Glossary / DNT target spans (longest-first)
            if (activeGlossaryTerms != null && activeGlossaryTerms.Count > 0)
            {
                var distinctTargets = activeGlossaryTerms
                    .Select(static t => t.Target?.Trim() ?? string.Empty)
                    .Where(static t => t.Length >= 1)
                    .Distinct(StringComparer.Ordinal)
                    .OrderByDescending(static t => t.Length)
                    .ToArray();

                foreach (var term in distinctTargets)
                {
                    var isAscii = AsciiAlphaTermRegex.IsMatch(term);
                    var searchFrom = 0;
                    while (searchFrom < masked.Length)
                    {
                        var idx = masked.IndexOf(term, searchFrom, StringComparison.Ordinal);
                        if (idx < 0)
                        {
                            break;
                        }

                        var end = idx + term.Length;
                        // Enforce ASCII word boundary (do NOT use char.IsLetterOrDigit because Hangul particles attach directly!)
                        if (isAscii
                            && ((idx > 0 && IsAsciiAlnum(masked[idx - 1]))
                                || (end < masked.Length && IsAsciiAlnum(masked[end]))))
                        {
                            searchFrom = idx + 1;
                            continue;
                        }

                        if (!OverlapsAny(occupied, idx, end))
                        {
                            occupied.Add((idx, end));
                            candidateSpans.Add(new CandidateSpan(idx, end, term));
                        }

                        searchFrom = end;
                    }
                }
            }

            // (b) Numeric version spans (`v2.0`, `3.14`) outside URLs/code
            if (allowNumericVersions)
            {
                foreach (Match vm in NumericVersionSpanRegex.Matches(masked))
                {
                    var tokTxt = vm.Value;
                    if (!tokTxt.Contains('.', StringComparison.Ordinal)
                        && !tokTxt.StartsWith('v')
                        && !tokTxt.StartsWith('V'))
                    {
                        continue;
                    }

                    var sIdx = vm.Index;
                    var eIdx = vm.Index + vm.Length;
                    if (!OverlapsAny(occupied, sIdx, eIdx))
                    {
                        occupied.Add((sIdx, eIdx));
                        candidateSpans.Add(new CandidateSpan(sIdx, eIdx, tokTxt));
                    }
                }
            }

            if (candidateSpans.Count == 0)
            {
                return new KoreanParticleNormalizationResult(text, [], false);
            }

            candidateSpans.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));

            var replacements = new List<(int JosaStart, int JosaEnd, string ExpectedJosa, KoreanParticleEdit Edit)>();
            foreach (var span in candidateSpans)
            {
                var coda = ResolveStemCoda(span.StemText);
                if (coda == null || span.End >= masked.Length)
                {
                    continue;
                }

                var mJosa = _josaAfterSpanRegex.Match(masked[span.End..]);
                if (!mJosa.Success)
                {
                    continue;
                }

                var wrapper = mJosa.Groups[1].Value;
                var foundJosa = mJosa.Groups[2].Value;
                if (wrapper == "`" && (span.Start == 0 || text[span.Start - 1] != '`'))
                {
                    continue;
                }

                var rule = _particlePairs[foundJosa];
                if (rule.AllowedCodas.Contains(coda))
                {
                    continue;
                }

                var jStart = span.End + wrapper.Length;
                var jEnd = jStart + foundJosa.Length;
                var edit = new KoreanParticleEdit(
                    span.StemText,
                    foundJosa,
                    rule.Opposite,
                    text[span.Start..jEnd]);
                replacements.Add((jStart, jEnd, rule.Opposite, edit));
            }

            if (replacements.Count == 0)
            {
                return new KoreanParticleNormalizationResult(text, [], false);
            }

            Interlocked.Increment(ref _totalItemsWithDetectedEdits);
            Interlocked.Add(ref _totalEditsDetected, replacements.Count);

            var edits = replacements.Select(static r => r.Edit).ToArray();
            if (mode == KoreanParticleNormalizerMode.Shadow)
            {
                return new KoreanParticleNormalizationResult(text, edits, false);
            }

            var sb = new StringBuilder(text);
            for (var i = replacements.Count - 1; i >= 0; i--)
            {
                var (jStart, jEnd, expJosa, _) = replacements[i];
                sb.Remove(jStart, jEnd - jStart);
                sb.Insert(jStart, expJosa);
            }

            Interlocked.Add(ref _totalEditsApplied, replacements.Count);
            return new KoreanParticleNormalizationResult(sb.ToString(), edits, true);
        }

        private static string MaskNonProse(string text)
        {
            var chars = text.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (chars[i] == '\r')
                {
                    chars[i] = ' ';
                }
            }

            var working = new string(chars);

            BlankRegexMatches(chars, working, FencedCodeRegex);
            working = new string(chars);

            var unclosedIdx = working.IndexOf("```", StringComparison.Ordinal);
            if (unclosedIdx >= 0)
            {
                Array.Fill(chars, ' ', unclosedIdx, chars.Length - unclosedIdx);
                working = new string(chars);
            }

            BlankRegexMatches(chars, working, UrlSpanRegex);
            working = new string(chars);

            BlankRegexMatches(chars, working, InlineCodeInternalRegex);
            return new string(chars);
        }

        private static void BlankRegexMatches(char[] buffer, string current, Regex pattern)
        {
            foreach (Match m in pattern.Matches(current))
            {
                if (m.Length > 0)
                {
                    Array.Fill(buffer, ' ', m.Index, m.Length);
                }
            }
        }

        private static bool IsAsciiAlnum(char ch)
        {
            return ch <= 0x7F && char.IsAsciiLetterOrDigit(ch);
        }

        private static bool IsAllAsciiUpper(string value)
        {
            if (value.Length == 0)
            {
                return false;
            }

            foreach (var ch in value)
            {
                if (!char.IsAsciiLetterUpper(ch))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool OverlapsAny(List<(int Start, int End)> occupied, int start, int end)
        {
            for (var i = 0; i < occupied.Count; i++)
            {
                var (s, e) = occupied[i];
                if (!(end <= s || start >= e))
                {
                    return true;
                }
            }

            return false;
        }

        private static MiLMMTKoreanParticleNormalizer LoadEmbeddedDefault()
        {
            var assembly = typeof(MiLMMTKoreanParticleNormalizer).Assembly;
            var specJson = ReadRequiredEmbeddedText(assembly, SpecResourceName);
            var lexiconTsv = ReadRequiredEmbeddedText(assembly, LexiconResourceName);
            return FromPayloads(specJson, lexiconTsv);
        }

        private static string ReadRequiredEmbeddedText(Assembly assembly, string resourceName)
        {
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidDataException($"Missing required embedded Korean particle resource '{resourceName}'.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }

        private readonly record struct ParticleRule(string Opposite, FrozenSet<string> AllowedCodas);
        private readonly record struct InvariantSuffixRule(string Suffix, int MinLength, string Coda);
        private readonly record struct CandidateSpan(int Start, int End, string StemText);
    }
}

using IronworksTranslator.Models.Enums;
using IronworksTranslator.Utils.Translator;
using System.IO;
using System.Text.Json;

namespace IronworksTranslator.Tests.Utils;

public class MiLMMTKoreanParticleNormalizerTests
{
    private sealed record GoldenJosaCase(
        string Id,
        string Text,
        string[][] Glossary,
        string ExpectVerdict,
        string ExpectNormalized);

    private static IReadOnlyList<GoldenJosaCase> LoadGoldenCases()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "TestData", "ko_josa_golden.json");
        Assert.True(File.Exists(path), $"Missing shared golden vector file: {path}");

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        };
        var cases = JsonSerializer.Deserialize<List<GoldenJosaCase>>(File.ReadAllText(path), options);
        Assert.NotNull(cases);
        Assert.Equal(10, cases!.Count);
        return cases;
    }

    [Fact]
    public void SharedGoldenVectors_MatchPythonNormalizeKnownSpanKoParticles100Percent()
    {
        var normalizer = MiLMMTKoreanParticleNormalizer.Default;
        var cases = LoadGoldenCases();

        foreach (var item in cases)
        {
            var terms = item.Glossary
                .Select(static pair => new MiLMMTGlossaryTerm(pair[0], pair[1]))
                .ToArray();

            // 1. Active mode must produce the exact 1:1 normalized output expected by Python pytest
            var active = normalizer.Normalize(item.Text, terms, KoreanParticleNormalizerMode.Active);
            Assert.Equal(item.ExpectNormalized, active.OutputText);

            var expectedChanged = !string.Equals(item.Text, item.ExpectNormalized, StringComparison.Ordinal);
            Assert.Equal(expectedChanged, active.AppliedToOutput);
            Assert.Equal(expectedChanged, active.DetectedEdits.Count > 0);

            // 2. Shadow mode must detect the exact same edits while leaving OutputText untouched
            var shadow = normalizer.Normalize(item.Text, terms, KoreanParticleNormalizerMode.Shadow);
            Assert.Equal(item.Text, shadow.OutputText);
            Assert.False(shadow.AppliedToOutput);
            Assert.Equal(active.DetectedEdits, shadow.DetectedEdits);
        }
    }

    [Fact]
    public void ResolveStemCoda_CoversModernTechLoanwordsAcronymsAndAbstainsOnUnknown()
    {
        var normalizer = MiLMMTKoreanParticleNormalizer.Default;

        // Epenthetic-vowel loanwords (`V`) vs Rieul (`L`) vs consonant (`C`) vs unknown (`null`)
        Assert.Equal("V", normalizer.ResolveStemCoda("Rust"));
        Assert.Equal("V", normalizer.ResolveStemCoda("Redis"));
        Assert.Equal("V", normalizer.ResolveStemCoda("GitHub"));
        Assert.Equal("V", normalizer.ResolveStemCoda("Valkey"));
        Assert.Equal("L", normalizer.ResolveStemCoda("OpenSSL"));
        Assert.Equal("L", normalizer.ResolveStemCoda("PostgreSQL"));
        Assert.Equal("L", normalizer.ResolveStemCoda("Vercel"));
        Assert.Equal("C", normalizer.ResolveStemCoda("Steam Deck"));
        Assert.Equal("C", normalizer.ResolveStemCoda("Prototype"));
        Assert.Equal("C", normalizer.ResolveStemCoda("Webpack"));
        Assert.Equal("C", normalizer.ResolveStemCoda("v2.0"));
        Assert.Equal("L", normalizer.ResolveStemCoda("v2.1"));
        Assert.Null(normalizer.ResolveStemCoda("Klarblick"));
        Assert.Null(normalizer.ResolveStemCoda("Hook"));
    }

    [Fact]
    public void PostProcessOutput_AppliesOnlyToKoreanTargetAndStripsStopTokens()
    {
        var terms = new[] { new MiLMMTGlossaryTerm("Steam Deck", "Steam Deck") };

        var koActive = MiLMMTTranslator.PostProcessOutput(
            "  Steam Deck와 호환됩니다.<end_of_turn>extra",
            TranslationLanguageCode.Korean,
            terms,
            KoreanParticleNormalizerMode.Active);
        Assert.Equal("Steam Deck과 호환됩니다.", koActive);

        var koShadow = MiLMMTTranslator.PostProcessOutput(
            "  Steam Deck와 호환됩니다.<eos>",
            TranslationLanguageCode.Korean,
            terms,
            KoreanParticleNormalizerMode.Shadow);
        Assert.Equal("Steam Deck와 호환됩니다.", koShadow);

        // Non-Korean targets never invoke Korean particle post-processing
        var enOut = MiLMMTTranslator.PostProcessOutput(
            "  Compatible with Steam Deck.</s>",
            TranslationLanguageCode.English,
            terms,
            KoreanParticleNormalizerMode.Active);
        Assert.Equal("Compatible with Steam Deck.", enOut);
    }

    [Fact]
    public void FromPayloads_FailsFastOnMalformedSpecOrLexicon()
    {
        Assert.Throws<InvalidDataException>(() =>
            MiLMMTKoreanParticleNormalizer.FromPayloads("{\"schema_version\":\"1.0\"}", "check\t체크\tV\tnikl"));

        const string minimalValidSpec = """
            {
              "particle_pairs": {
                "이": {"opposite": "가", "allowed_codas": ["C", "L"]},
                "가": {"opposite": "이", "allowed_codas": ["V"]}
              },
              "sino_korean_digits": {
                "0": {"reading": "영", "coda": "C"}
              }
            }
            """;

        // Malformed TSV column count and invalid coda class both fail fast with explicit InvalidDataException
        Assert.Throws<InvalidDataException>(() =>
            MiLMMTKoreanParticleNormalizer.FromPayloads(minimalValidSpec, "broken_two_col\t체크"));
        Assert.Throws<InvalidDataException>(() =>
            MiLMMTKoreanParticleNormalizer.FromPayloads(minimalValidSpec, "check\t체크\tZ_INVALID\tnikl"));
    }
}

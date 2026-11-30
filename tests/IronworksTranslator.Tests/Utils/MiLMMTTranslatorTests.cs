using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils.Translator;
using LLama.Sampling;

namespace IronworksTranslator.Tests.Utils;

public class MiLMMTTranslatorTests
{
    [Fact]
    public void SupportedLanguages_IncludeMiLMMTSupportedLanguages()
    {
        var translator = new MiLMMTTranslator();
        var expected = new[]
        {
            TranslationLanguageCode.Japanese,
            TranslationLanguageCode.English,
            TranslationLanguageCode.German,
            TranslationLanguageCode.French,
            TranslationLanguageCode.Korean,
        };

        Assert.Equal(expected, translator.SupportedSourceLanguages);
        Assert.Equal(expected, translator.SupportedTargetLanguages);
    }

    [Fact]
    public void RenderPrompt_UsesSourceTargetLanguageNamesAndTrimmedText()
    {
        var prompt = MiLMMTTranslator.RenderPrompt(
            TranslationLanguageCode.Japanese,
            TranslationLanguageCode.Korean,
            "  こんにちは  ");

        Assert.Equal(
            "Translate this from Japanese to Korean:\nJapanese: こんにちは\nKorean:",
            prompt);
    }

    [Fact]
    public void RenderPrompt_SupportsGermanAndFrenchLanguageNames()
    {
        var prompt = MiLMMTTranslator.RenderPrompt(
            TranslationLanguageCode.German,
            TranslationLanguageCode.French,
            "  Guten Morgen  ");

        Assert.Equal(
            "Translate this from German to French:\nGerman: Guten Morgen\nFrench:",
            prompt);
    }

    [Theory]
    [InlineData("translated<end_of_turn>ignored", "translated")]
    [InlineData("translated<eos>ignored", "translated")]
    [InlineData("translated</s>ignored", "translated")]
    [InlineData("translated", "translated")]
    public void StripStops_RemovesKnownStopTokens(string value, string expected)
    {
        Assert.Equal(expected, MiLMMTTranslator.StripStops(value));
    }

    [Fact]
    public void RenderPrompt_StripsInjectedStopTokensFromInputText()
    {
        var prompt = MiLMMTTranslator.RenderPrompt(
            TranslationLanguageCode.English,
            TranslationLanguageCode.Korean,
            "Hello<end_of_turn> world<eos></s>!");

        Assert.Equal(
            "Translate this from English to Korean:\nEnglish: Hello world!\nKorean:",
            prompt);
    }

    [Fact]
    public void CreateInferenceParams_ConfiguresGreedyDecodingWithShortWindowFrequencyPenalty()
    {
        var inferenceParams = MiLMMTTranslator.CreateInferenceParams(64);

        Assert.Equal(64, inferenceParams.MaxTokens);
        var pipeline = Assert.IsType<DefaultSamplingPipeline>(inferenceParams.SamplingPipeline);
        Assert.Equal(0.0f, pipeline.Temperature);
        Assert.Equal(1, pipeline.TopK);
        Assert.Equal(1.0f, pipeline.RepeatPenalty);
        Assert.Equal(0.30f, pipeline.FrequencyPenalty);
        Assert.Equal(0.0f, pipeline.PresencePenalty);
        Assert.Equal(16, pipeline.PenaltyCount);
    }

    [Fact]
    public void RenderPrompt_WithGlossaryTerms_MatchesVerifiedSftFormat()
    {
        var prompt = MiLMMTTranslator.RenderPrompt(
            TranslationLanguageCode.Japanese,
            TranslationLanguageCode.Korean,
            "  ギアセット20「踊り子」に装備変更しました。 ",
            [new MiLMMTGlossaryTerm("踊り子", "무도가")]);

        Assert.Equal(
            "Glossary:\n踊り子 => 무도가\n\nTranslate this from Japanese to Korean:\nJapanese: ギアセット20「踊り子」に装備変更しました。\nKorean:",
            prompt);
    }

    [Fact]
    public void BuildPromptForProfile_OnlyInjectsGlossaryWhenProfileSupportsGlossaryPrompt()
    {
        var matcher = MiLMMTGlossaryMatcher.FromJson("""
            {
              "version": "2026-11-27.1",
              "pairs": {
                "Japanese->Korean": [
                  { "source": "踊り子", "target": "무도가" }
                ]
              }
            }
            """);

        var baseProfile = MiLMMTModelProfiles.Retired.Single(p => p.FileName == "MiLMMT-46-1B-v1.0.Q8_0.gguf");
        Assert.False(baseProfile.SupportsGlossaryPrompt);

        var basePrompt = MiLMMTTranslator.BuildPromptForProfile(
            baseProfile,
            TranslationLanguageCode.Japanese,
            TranslationLanguageCode.Korean,
            "ギアセット20「踊り子」に装備変更しました。",
            matcher);
        Assert.DoesNotContain("Glossary:", basePrompt);

        var glossaryProfile = MiLMMTModelProfiles.Get(MiLMMTModelSize.Ironworks_1B, MiLMMTQuantization.Q8_0);
        Assert.True(glossaryProfile.SupportsGlossaryPrompt);
        var glossaryPrompt = MiLMMTTranslator.BuildPromptForProfile(
            glossaryProfile,
            TranslationLanguageCode.Japanese,
            TranslationLanguageCode.Korean,
            "ギアセット20「踊り子」に装備変更しました。",
            matcher);
        Assert.StartsWith("Glossary:\n踊り子 => 무도가\n\nTranslate this from Japanese to Korean:", glossaryPrompt);
    }

    [Fact]
    public void RenderPrompt_WithStyleHint_MatchesVerifiedV02SftFormat()
    {
        var styleOnly = MiLMMTTranslator.RenderPrompt(
            TranslationLanguageCode.English,
            TranslationLanguageCode.Korean,
            "We must depart at once.",
            glossaryTerms: null,
            styleHint: "하십시오체");
        Assert.Equal(
            "Style: 하십시오체\n\nTranslate this from English to Korean:\nEnglish: We must depart at once.\nKorean:",
            styleOnly);

        var styleAndGlossary = MiLMMTTranslator.RenderPrompt(
            TranslationLanguageCode.English,
            TranslationLanguageCode.Korean,
            "Return to the Waking Sands.",
            [new MiLMMTGlossaryTerm("Waking Sands", "모래의 집")],
            styleHint: "해요체");
        Assert.Equal(
            "Style: 해요체\nGlossary:\nWaking Sands => 모래의 집\n\nTranslate this from English to Korean:\nEnglish: Return to the Waking Sands.\nKorean:",
            styleAndGlossary);
    }

    [Fact]
    public void BuildPromptForProfile_AppliesNpcStyleOnlyForLatinToKoreanDialogueOnStyleCapableProfiles()
    {
        var matcher = MiLMMTGlossaryMatcher.FromJson("""
            {
              "version": "2026-11-27.4",
              "pairs": {
                "English->Korean": [
                  { "source": "Waking Sands", "target": "모래의 집" }
                ]
              },
              "npc_styles": {
                "English->Korean": {
                  "Y'shtola": "해요체",
                  "Tataru": "애교 존댓말"
                },
                "German->Korean": {
                  "Y'shtola": "해요체"
                },
                "Japanese->Korean": {
                  "ヤ・シュトラ": "해요체"
                }
              }
            }
            """);

        var v01Profile = MiLMMTModelProfiles.Retired.Single(p => p.FileName == "ironworks-translator-4b-v0.1.Q4_K_M.gguf");
        Assert.True(v01Profile.SupportsGlossaryPrompt);
        Assert.False(v01Profile.SupportsStylePrompt);
        var v02Profile = MiLMMTModelProfiles.Get(MiLMMTModelSize.Ironworks_4B, MiLMMTQuantization.Q5_K_M);
        Assert.True(v02Profile.SupportsGlossaryPrompt);
        Assert.True(v02Profile.SupportsStylePrompt);

        // v0.1 profile must never emit Style:
        var v01Prompt = MiLMMTTranslator.BuildPromptForProfile(
            v01Profile,
            TranslationLanguageCode.English,
            TranslationLanguageCode.Korean,
            "Return to the Waking Sands.",
            matcher,
            speakerName: "Y'shtola",
            requestKind: MiLMMTTranslationKind.Dialogue);
        Assert.DoesNotContain("Style:", v01Prompt);
        Assert.StartsWith("Glossary:\nWaking Sands => 모래의 집\n\n", v01Prompt);

        // v0.2 profile injects Style: + Glossary: for EN->KO Dialogue
        var v02EnPrompt = MiLMMTTranslator.BuildPromptForProfile(
            v02Profile,
            TranslationLanguageCode.English,
            TranslationLanguageCode.Korean,
            "Return to the Waking Sands.",
            matcher,
            speakerName: "Y'shtola",
            requestKind: MiLMMTTranslationKind.Dialogue);
        Assert.StartsWith("Style: 해요체\nGlossary:\nWaking Sands => 모래의 집\n\n", v02EnPrompt);

        // v0.2 profile injects Style: alone for DE->KO Dialogue without glossary match
        var v02DePrompt = MiLMMTTranslator.BuildPromptForProfile(
            v02Profile,
            TranslationLanguageCode.German,
            TranslationLanguageCode.Korean,
            "Wir müssen sofort aufbrechen.",
            matcher,
            speakerName: "Y'shtola",
            requestKind: MiLMMTTranslationKind.Dialogue);
        Assert.StartsWith("Style: 해요체\n\nTranslate this from German to Korean:", v02DePrompt);

        // JA->KO Dialogue must NOT inject Style: (preserves Japanese source nuance)
        var v02JaPrompt = MiLMMTTranslator.BuildPromptForProfile(
            v02Profile,
            TranslationLanguageCode.Japanese,
            TranslationLanguageCode.Korean,
            "砂の家へ戻りましょう。",
            matcher,
            speakerName: "ヤ・シュトラ",
            requestKind: MiLMMTTranslationKind.Dialogue);
        Assert.DoesNotContain("Style:", v02JaPrompt);

        // Non-Dialogue (Chat) must NOT inject Style:
        var v02ChatPrompt = MiLMMTTranslator.BuildPromptForProfile(
            v02Profile,
            TranslationLanguageCode.English,
            TranslationLanguageCode.Korean,
            "Hello everyone!",
            matcher,
            speakerName: "Tataru",
            requestKind: MiLMMTTranslationKind.Chat);
        Assert.DoesNotContain("Style:", v02ChatPrompt);
    }

    [Theory]
    [InlineData(true, 99)]
    [InlineData(false, 0)]
    public void CreateModelParams_AppliesInferenceProfileAndSwaFull(bool useGpu, int expectedGpuLayers)
    {
        var profile = MiLMMTInferenceProfile.GameSafe;

        var modelParams = MiLMMTTranslator.CreateModelParams("model.gguf", profile, useGpu);

        Assert.Equal("model.gguf", modelParams.ModelPath);
        Assert.Equal(2048u, modelParams.ContextSize);
        Assert.Equal(expectedGpuLayers, modelParams.GpuLayerCount);
        Assert.Equal(512u, modelParams.BatchSize);
        Assert.Equal(128u, modelParams.UBatchSize);
        Assert.Equal(false, modelParams.SwaFull);
        Assert.Null(modelParams.TypeK);
        Assert.Null(modelParams.TypeV);
    }

    [Fact]
    public void ComputeReusablePrefixLength_HandlesEmptyPartialAndIdenticalPrompts()
    {
        Assert.Equal(0, MiLMMTInferenceSession.ComputeReusablePrefixLength(Array.Empty<int>(), [1, 2, 3]));
        Assert.Equal(0, MiLMMTInferenceSession.ComputeReusablePrefixLength([1, 2, 3], ReadOnlySpan<int>.Empty));
        Assert.Equal(0, MiLMMTInferenceSession.ComputeReusablePrefixLength([1, 2, 3], [9, 2, 3]));
        Assert.Equal(2, MiLMMTInferenceSession.ComputeReusablePrefixLength([1, 2, 3, 4], [1, 2, 9, 8]));
        // Identical prompt must re-evaluate at least the final token so logits are produced.
        Assert.Equal(2, MiLMMTInferenceSession.ComputeReusablePrefixLength([1, 2, 3, 4], [1, 2, 3]));
        Assert.Equal(0, MiLMMTInferenceSession.ComputeReusablePrefixLength([1], [1]));
    }

    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(8, 0, true)]
    [InlineData(8, -1, true)]
    [InlineData(8, 1, false)]
    [InlineData(8, 64, false)]
    public void CanReusePrefixInSwaCache_RejectsEvictedWindowState(int prefixLength, int minCachedPos, bool expected)
    {
        Assert.Equal(expected, MiLMMTInferenceSession.CanReusePrefixInSwaCache(prefixLength, minCachedPos));
    }

    [Theory]
    [InlineData(100, 64, 2048, 64)]
    [InlineData(2000, 256, 2048, 48)]
    [InlineData(2048, 64, 2048, 0)]
    [InlineData(2500, 64, 2048, 0)]
    [InlineData(0, 64, 2048, 0)]
    [InlineData(100, 0, 2048, 0)]
    public void ComputeEffectiveMaxTokens_CapsOutputWithinContextWindow(
        int promptTokens,
        int requestedMaxTokens,
        int contextSize,
        int expected)
    {
        Assert.Equal(
            expected,
            MiLMMTInferenceSession.ComputeEffectiveMaxTokens(promptTokens, requestedMaxTokens, contextSize));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("안녕하세요.", false)]
    [InlineData("안녕하세요.<end_of_turn>", true)]
    [InlineData("안녕하세요.<eos>tail", true)]
    [InlineData("안녕하세요.</s>", true)]
    public void ContainsStopSuffix_DetectsStopStringsInTrailingWindow(string text, bool expected)
    {
        var sb = new System.Text.StringBuilder(text);
        string[] stops = ["<end_of_turn>", "<eos>", "</s>"];

        Assert.Equal(expected, MiLMMTInferenceSession.ContainsStopSuffix(sb, stops, scanWindow: 32));
    }

    [Fact]
    public void FrequencyPenaltyWindow_TracksRollingWindowAndCountsDuplicates()
    {
        var window = new MiLMMTFrequencyPenaltyWindow(capacity: 4);
        Span<int> ids = stackalloc int[4];
        Span<int> counts = stackalloc int[4];

        Assert.Equal(0, window.BuildUniquePenalties(ids, counts));

        window.Accept(10);
        window.Accept(20);
        window.Accept(10);
        window.Accept(30);
        var n1 = window.BuildUniquePenalties(ids, counts);
        Assert.Equal(3, n1);
        Assert.Equal(2, counts[ids[..n1].IndexOf(10)]);
        Assert.Equal(1, counts[ids[..n1].IndexOf(20)]);
        Assert.Equal(1, counts[ids[..n1].IndexOf(30)]);

        // Adding 5th token evicts the oldest token (10)
        window.Accept(20);
        var n2 = window.BuildUniquePenalties(ids, counts);
        Assert.Equal(3, n2);
        Assert.Equal(1, counts[ids[..n2].IndexOf(10)]);
        Assert.Equal(2, counts[ids[..n2].IndexOf(20)]);

        window.Reset();
        Assert.Equal(0, window.BuildUniquePenalties(ids, counts));
    }

    [Theory]
    [InlineData(1, "<eos>", true, true, true, true)]
    [InlineData(200, "<0xEE>", true, true, true, true)]
    [InlineData(10000, "<unused123>", false, false, false, false)]
    [InlineData(50000, "\u2581안녕", false, true, false, false)]
    [InlineData(60000, "\u2581こんにちは", false, false, true, false)]
    [InlineData(70000, "\u2581踊り子", false, false, true, false)]
    [InlineData(238763, "々", false, false, true, false)]
    [InlineData(242282, "ﾝ", false, false, true, false)]
    [InlineData(239000, "🎉", false, true, true, true)]
    [InlineData(239001, "🐱", false, true, true, true)]
    [InlineData(239002, "・", false, true, true, true)]
    [InlineData(239003, "ﾟ", false, true, true, true)]
    [InlineData(239004, "ʕ", false, true, true, true)]
    [InlineData(8582, "\u2581YouTube", false, true, true, true)]
    [InlineData(80000, "\u2581HQ", false, true, true, true)]
    [InlineData(90000, "\u2581Eorzea", false, false, false, true)]
    [InlineData(100000, "「", false, true, true, true)]
    [InlineData(110000, "\u2581Привет", false, false, false, false)]
    public void ActiveVocabClassifyPiece_RoutesScriptsToExpectedTargetSets(
        int tokenId,
        string piece,
        bool isBaseSpecial,
        bool expectedKorean,
        bool expectedJapanese,
        bool expectedLatin)
    {
        MiLMMTActiveVocabSets.ClassifyPiece(
            tokenId,
            piece,
            isBaseSpecial,
            out var inKorean,
            out var inJapanese,
            out var inLatin);

        Assert.Equal(expectedKorean, inKorean);
        Assert.Equal(expectedJapanese, inJapanese);
        Assert.Equal(expectedLatin, inLatin);
    }

    [Fact]
    public void CreateModelParams_ConfiguresUnifiedKvAndMultiSequenceBatching()
    {
        var modelParams = MiLMMTTranslator.CreateModelParams(
            "dummy.gguf",
            MiLMMTInferenceProfile.GameSafe,
            useGpu: true);

        Assert.Equal(2048u, modelParams.ContextSize);
        Assert.False(modelParams.SwaFull);
        Assert.Equal(4u, modelParams.SeqMax);
        Assert.True(modelParams.KVUnified);
    }

    [Fact]
    public void PartitionBatchIndices_RespectsMaxSequencesAndContextBudget()
    {
        // 6 short chat prompts (~100 tokens each) -> splits into [0,1,2,3] and [4,5]
        var groups = MiLMMTInferenceSession.PartitionBatchIndices(
            [40, 35, 50, 45, 30, 40],
            [64, 64, 64, 64, 64, 64],
            maxBatchSequences: 4,
            contextSize: 2048);

        Assert.Equal(2, groups.Count);
        Assert.Equal([0, 1, 2, 3], groups[0]);
        Assert.Equal([4, 5], groups[1]);

        // Huge prompt (1200 + 512 = 1712) cannot share 2048 context with next 600-token item
        var budgetGroups = MiLMMTInferenceSession.PartitionBatchIndices(
            [1200, 300, 0, 200],
            [512, 300, 64, 200],
            maxBatchSequences: 4,
            contextSize: 2048);

        Assert.Equal(2, budgetGroups.Count);
        Assert.Equal([0], budgetGroups[0]);
        Assert.Equal([1, 3], budgetGroups[1]);
    }

    [Fact]
    public async Task TranslateBatchAsync_EmptyOrSameLanguageRequestsReturnPassthroughWithoutLoadingModel()
    {
        using var translator = new MiLMMTTranslator();

        var empty = await translator.TranslateBatchAsync([], TestContext.Current.CancellationToken);
        Assert.Empty(empty);

        var passthrough = await translator.TranslateBatchAsync(
            [
                new MiLMMTTranslationRequest("hello", TranslationLanguageCode.English, TranslationLanguageCode.English),
                new MiLMMTTranslationRequest("   ", TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean),
            ],
            TestContext.Current.CancellationToken);

        Assert.Equal(["hello", "   "], passthrough);
    }
}

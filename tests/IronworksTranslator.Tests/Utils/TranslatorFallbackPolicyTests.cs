using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils.Translator;
using IronworksTranslator.Utils.Translators;

namespace IronworksTranslator.Tests.Utils;

public class TranslatorFallbackPolicyTests
{
    private static readonly LocalModelProfile Anyder1B =
        AnyderModelProfiles.Get(AnyderModelTier.Anyder_1B);
    private static readonly LocalModelProfile AnyderE2B =
        AnyderModelProfiles.Get(AnyderModelTier.Anyder_E2B);
    private static readonly LocalModelProfile AnyderE4B =
        AnyderModelProfiles.Get(AnyderModelTier.Anyder_E4B);

    private static Func<TranslatorEngine, bool> Unavailable(params TranslatorEngine[] engines) =>
        engine => engines.Contains(engine);

    private static Func<LocalModelProfile, bool> Downloaded(params LocalModelProfile[] profiles) =>
        profile => profiles.Contains(profile);

    [Fact]
    public void Tracker_MarksEngineUnavailableAfterConsecutiveFailures()
    {
        var tracker = new CloudTranslatorFailureTracker(failureThreshold: 3);

        Assert.Equal(1, tracker.RecordFailure(TranslatorEngine.Papago));
        Assert.Equal(2, tracker.RecordFailure(TranslatorEngine.Papago));
        Assert.False(tracker.IsUnavailable(TranslatorEngine.Papago));
        Assert.Equal(3, tracker.RecordFailure(TranslatorEngine.Papago));

        Assert.True(tracker.IsUnavailable(TranslatorEngine.Papago));
        Assert.False(tracker.IsUnavailable(TranslatorEngine.DeepL_API));
    }

    [Fact]
    public void Tracker_SuccessResetsConsecutiveFailures()
    {
        var tracker = new CloudTranslatorFailureTracker(failureThreshold: 2);
        tracker.RecordFailure(TranslatorEngine.Papago);
        tracker.RecordFailure(TranslatorEngine.Papago);

        tracker.RecordSuccess(TranslatorEngine.Papago);

        Assert.False(tracker.IsUnavailable(TranslatorEngine.Papago));
        Assert.Equal(1, tracker.RecordFailure(TranslatorEngine.Papago));
    }

    [Fact]
    public void Tracker_RejectsNonPositiveThreshold()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new CloudTranslatorFailureTracker(0));
    }

    [Fact]
    public void Decide_PapagoDownWithoutDeepLKeysOrModel_DownloadsLightweight1BModel()
    {
        var decision = TranslatorFallbackPolicy.Decide(
            TranslatorEngine.Papago,
            TranslatorEngine.Papago,
            Unavailable(TranslatorEngine.Papago),
            deeplApiKeyCount: 0,
            AnyderE2B,
            Downloaded());

        Assert.Equal(TranslatorFallbackActionKind.DownloadLocalModel, decision.Kind);
        Assert.Equal(TranslatorEngine.Anyder, decision.Engine);
        Assert.Equal(Anyder1B, decision.Profile);
    }

    [Fact]
    public void Decide_PapagoDownWithDownloadedModel_UsesItWithoutDownloading()
    {
        var decision = TranslatorFallbackPolicy.Decide(
            TranslatorEngine.Papago,
            TranslatorEngine.Papago,
            Unavailable(TranslatorEngine.Papago),
            deeplApiKeyCount: 0,
            AnyderE2B,
            Downloaded(AnyderE2B));

        Assert.Equal(TranslatorFallbackActionKind.UseLocalModel, decision.Kind);
        Assert.Equal(TranslatorEngine.Anyder, decision.Engine);
        Assert.Equal(AnyderE2B, decision.Profile);
    }

    [Fact]
    public void Decide_PapagoDownWithHealthyDeepLKeys_SwitchesToDeepLFirst()
    {
        var decision = TranslatorFallbackPolicy.Decide(
            TranslatorEngine.Papago,
            TranslatorEngine.Papago,
            Unavailable(TranslatorEngine.Papago),
            deeplApiKeyCount: 1,
            AnyderE2B,
            Downloaded());

        Assert.Equal(TranslatorFallbackActionKind.SwitchCloudEngine, decision.Kind);
        Assert.Equal(TranslatorEngine.DeepL_API, decision.Engine);
        Assert.Null(decision.Profile);
    }

    [Fact]
    public void Decide_DeepLDownAfterPapagoAlsoFailed_FallsBackToLocalModel()
    {
        var decision = TranslatorFallbackPolicy.Decide(
            TranslatorEngine.DeepL_API,
            TranslatorEngine.DeepL_API,
            Unavailable(TranslatorEngine.Papago, TranslatorEngine.DeepL_API),
            deeplApiKeyCount: 1,
            AnyderE2B,
            Downloaded());

        Assert.Equal(TranslatorFallbackActionKind.DownloadLocalModel, decision.Kind);
        Assert.Equal(TranslatorEngine.Anyder, decision.Engine);
        Assert.Equal(Anyder1B, decision.Profile);
    }

    [Fact]
    public void Decide_DeepLDownWhilePapagoHealthy_SwitchesToPapago()
    {
        var decision = TranslatorFallbackPolicy.Decide(
            TranslatorEngine.DeepL_API,
            TranslatorEngine.DeepL_API,
            Unavailable(TranslatorEngine.DeepL_API),
            deeplApiKeyCount: 1,
            AnyderE2B,
            Downloaded());

        Assert.Equal(TranslatorFallbackActionKind.SwitchCloudEngine, decision.Kind);
        Assert.Equal(TranslatorEngine.Papago, decision.Engine);
    }

    [Theory]
    [InlineData(TranslatorEngine.Papago, TranslatorEngine.Anyder)]
    [InlineData(TranslatorEngine.Papago, TranslatorEngine.DeepL_API)]
    [InlineData(TranslatorEngine.Anyder, TranslatorEngine.Anyder)]
    public void Decide_IgnoresFailuresOfInactiveOrLocalEngines(
        TranslatorEngine failedEngine,
        TranslatorEngine activeEngine)
    {
        var decision = TranslatorFallbackPolicy.Decide(
            failedEngine,
            activeEngine,
            Unavailable(failedEngine),
            deeplApiKeyCount: 0,
            Anyder1B,
            Downloaded());

        Assert.Equal(TranslatorFallbackActionKind.None, decision.Kind);
    }

    [Fact]
    public void Decide_DoesNothingBeforeThresholdIsReached()
    {
        var decision = TranslatorFallbackPolicy.Decide(
            TranslatorEngine.Papago,
            TranslatorEngine.Papago,
            Unavailable(),
            deeplApiKeyCount: 0,
            Anyder1B,
            Downloaded());

        Assert.Equal(TranslatorFallbackActionKind.None, decision.Kind);
    }

    [Fact]
    public void Decide_LargeSelectedModelMissing_DownloadsDefault1BInstead()
    {
        var decision = TranslatorFallbackPolicy.Decide(
            TranslatorEngine.Papago,
            TranslatorEngine.Papago,
            Unavailable(TranslatorEngine.Papago),
            deeplApiKeyCount: 0,
            AnyderE4B,
            Downloaded());

        Assert.Equal(TranslatorFallbackActionKind.DownloadLocalModel, decision.Kind);
        Assert.Equal(TranslatorEngine.Anyder, decision.Engine);
        Assert.Equal(Anyder1B, decision.Profile);
    }

    [Fact]
    public void FindAvailableLocalProfile_PrefersCurrentThenSmallestOfficialAnyder()
    {
        var currentAvailable = TranslatorFallbackPolicy.FindAvailableLocalProfile(
            AnyderE4B,
            Downloaded(Anyder1B, AnyderE4B));
        var smallestOfficial = TranslatorFallbackPolicy.FindAvailableLocalProfile(
            AnyderE4B,
            Downloaded(Anyder1B, AnyderE2B));

        Assert.Equal(AnyderE4B, currentAvailable);
        Assert.Equal(Anyder1B, smallestOfficial);
    }

    [Fact]
    public void FindAvailableLocalProfile_FallsBackToRetiredV03TemporaryFallbackProfile()
    {
        var retiredV034B = RetiredLocalModelProfiles.All.Single(p =>
            p.FileName == "ironworks-translator-4b-v0.3.Q5_K_M.gguf");

        var resolved = TranslatorFallbackPolicy.FindAvailableLocalProfile(
            AnyderE2B,
            Downloaded(retiredV034B));

        Assert.Equal(retiredV034B, resolved);
    }

    [Fact]
    public void OutcomeReported_ListenerFailureDoesNotBreakTranslation()
    {
        var translator = new FakeTranslator();
        translator.OutcomeReported += (_, _) => throw new InvalidOperationException("listener failure");

        var result = translator.Translate("text", TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean);

        Assert.Equal("text", result);
    }

    [Fact]
    public void OutcomeReported_ReportsSuccessAndFailureWithError()
    {
        var translator = new FakeTranslator();
        var outcomes = new List<TranslatorOutcomeEventArgs>();
        translator.OutcomeReported += (_, e) => outcomes.Add(e);

        translator.Translate("ok", TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean);
        translator.Translate("fail", TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean);

        Assert.Collection(
            outcomes,
            first => Assert.True(first.Succeeded),
            second =>
            {
                Assert.False(second.Succeeded);
                Assert.IsType<TimeoutException>(second.Error);
            });
    }

    private sealed class FakeTranslator : TranslatorBase
    {
        public override TranslationLanguageCode[] SupportedSourceLanguages => [TranslationLanguageCode.Japanese];
        public override TranslationLanguageCode[] SupportedTargetLanguages => [TranslationLanguageCode.Korean];

        public override string Translate(string input, TranslationLanguageCode sourceLanguage, TranslationLanguageCode targetLanguage)
        {
            if (input == "fail")
            {
                ReportTranslationFailed(new TimeoutException());
            }
            else
            {
                ReportTranslationSucceeded();
            }

            return input;
        }

        public override Task<string> TranslateAsync(string input, TranslationLanguageCode sourceLanguage, TranslationLanguageCode targetLanguage)
        {
            return Task.FromResult(Translate(input, sourceLanguage, targetLanguage));
        }
    }
}

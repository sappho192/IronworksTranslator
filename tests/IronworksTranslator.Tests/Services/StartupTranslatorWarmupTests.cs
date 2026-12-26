using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Services;

namespace IronworksTranslator.Tests.Services;

public class StartupTranslatorWarmupTests
{
    [Fact]
    public void CreateTarget_SkipsDeepLAndAnyderWithoutDownloadedModel()
    {
        Assert.False(StartupTranslatorWarmup.HasAvailableLocalModel(_ => false));
        Assert.True(StartupTranslatorWarmup.HasAvailableLocalModel(
            profile => profile.Id == AnyderModelProfiles.GetCurrent().Id));

        Assert.Null(StartupTranslatorWarmup.CreateTarget(
            TranslatorEngine.DeepL_API,
            ClientLanguage.Korean,
            hasAvailableLocalModel: () => true));

        Assert.Null(StartupTranslatorWarmup.CreateTarget(
            TranslatorEngine.Anyder,
            ClientLanguage.Korean,
            hasAvailableLocalModel: () => StartupTranslatorWarmup.HasAvailableLocalModel(_ => false)));
    }

    [Theory]
    [InlineData(TranslatorEngine.Anyder, ClientLanguage.Korean, TranslationLanguageCode.Japanese, TranslationLanguageCode.Korean, "こんにちは")]
    [InlineData(TranslatorEngine.Anyder, ClientLanguage.Japanese, TranslationLanguageCode.English, TranslationLanguageCode.Japanese, "Hello")]
    [InlineData(TranslatorEngine.Papago, ClientLanguage.English, TranslationLanguageCode.Japanese, TranslationLanguageCode.English, "こんにちは")]
    public void CreateTarget_PicksDistinctSourceLanguageAndSampleText(
        TranslatorEngine engine,
        ClientLanguage clientLanguage,
        TranslationLanguageCode expectedSource,
        TranslationLanguageCode expectedTarget,
        string expectedSampleText)
    {
        var target = StartupTranslatorWarmup.CreateTarget(
            engine,
            clientLanguage,
            hasAvailableLocalModel: () => true);

        Assert.NotNull(target);
        Assert.Equal(engine, target.Engine);
        Assert.Equal(expectedSource, target.SourceLanguage);
        Assert.Equal(expectedTarget, target.TargetLanguage);
        Assert.Equal(expectedSampleText, target.SampleText);
    }

    [Fact]
    public async Task RunAsync_SwallowsWarmupFailuresAndSkipsWhenCanceled()
    {
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        var invoked = false;
        await StartupTranslatorWarmup.RunAsync(
            TranslatorEngine.Papago,
            ClientLanguage.Korean,
            hasAvailableLocalModel: () => true,
            (_, _) =>
            {
                invoked = true;
                return Task.CompletedTask;
            },
            canceled.Token);
        Assert.False(invoked);

        await StartupTranslatorWarmup.RunAsync(
            TranslatorEngine.Anyder,
            ClientLanguage.Korean,
            hasAvailableLocalModel: () => true,
            (_, _) => throw new InvalidOperationException("warmup failed"),
            TestContext.Current.CancellationToken);
    }
}

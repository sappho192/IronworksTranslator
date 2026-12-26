using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Services;
using IronworksTranslator.Tests.TestSupport;
using System.Net;
using System.Net.Http;
using System.Web;
using IronworksTranslator.Utils.Translator;

namespace IronworksTranslator.Tests.Utils;

public class DeepLAPITranslatorTests
{
    [Fact]
    public void MaskApiKey_KeepsOnlyEdgesOfKey()
    {
        var masked = DeepLAPITranslator.MaskApiKey("abcd1234-5678-90ef-ghij-klmnopqrstuv:fx");

        Assert.Equal("abcd****v:fx", masked);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("12345678")]
    public void MaskApiKey_HidesShortOrMissingKeysEntirely(string? apiKey)
    {
        Assert.Equal("****", DeepLAPITranslator.MaskApiKey(apiKey));
    }

    [Fact]
    public void LanguageCodes_UseEnForSourceAndEnUsForTargetEnglish()
    {
        Assert.Equal("en", DeepLAPITranslator.GetSourceLanguageCode(TranslationLanguageCode.English));
        Assert.Equal("en-US", DeepLAPITranslator.GetTargetLanguageCode(TranslationLanguageCode.English));
        Assert.Equal("ja", DeepLAPITranslator.GetTargetLanguageCode(TranslationLanguageCode.Japanese));
        Assert.Equal("ko", DeepLAPITranslator.GetTargetLanguageCode(TranslationLanguageCode.Korean));
        Assert.Equal("de", DeepLAPITranslator.GetTargetLanguageCode(TranslationLanguageCode.German));
        Assert.Equal("fr", DeepLAPITranslator.GetTargetLanguageCode(TranslationLanguageCode.French));
    }

    [Theory]
    [InlineData(true, TranslationLanguageCode.English, null, TranslationLanguageCode.French)]
    [InlineData(false, TranslationLanguageCode.German, "DE", TranslationLanguageCode.German)]
    public async Task TranslateWithSource_UsesSdkLanguageContract(
        bool autoDetect, TranslationLanguageCode channel, string? expectedSource, TranslationLanguageCode expectedResult)
    {
        using var scope = IronworksSettings.SuppressAutoSave();
        var previous = IronworksSettings.Instance;
        try
        {
            IronworksSettings.Instance = IronworksSettings.CreateDefault();
            var settings = IronworksSettings.Instance.TranslatorSettings!;
            settings.DeeplApiKeys = ["00000000-0000-0000-0000-000000000000:fx"];
            settings.DeeplAutoSourceLanguage = autoDetect;
            string? body = null;
            using var handler = new DelegateHttpMessageHandler(async (request, token) =>
            {
                if (request.RequestUri!.AbsolutePath == "/v2/usage")
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent("""{"character_count":1,"character_limit":1000}""")
                    };

                if (request.Method != HttpMethod.Post || request.RequestUri.AbsolutePath != "/v2/translate")
                    return new HttpResponseMessage(HttpStatusCode.NotFound);

                body = await request.Content!.ReadAsStringAsync(token);
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"translations":[{"detected_source_language":"FR","text":"Hello"}]}""")
                };
            });
            using var client = new HttpClient(handler);
            using var translator = new DeepLAPITranslator(() => new() { HttpClient = client, DisposeClient = false });
            var dispatcher = new TranslationDispatcher(null!, translator, null!);
            var request = new TranslationBatchRequest("Bonjour", channel, TranslationLanguageCode.English);
            var result = await dispatcher.TranslateWithSourceAsync(
                request, TranslatorEngine.DeepL_API, TestContext.Current.CancellationToken);

            Assert.NotNull(body);
            var form = HttpUtility.ParseQueryString(body);
            Assert.Equal("Bonjour", form["text"]);
            Assert.Equal("EN-US", form["target_lang"], ignoreCase: true);
            Assert.Equal(expectedSource, form["source_lang"], ignoreCase: true);
            Assert.Equal("Hello", result?.Text);
            Assert.Equal(expectedResult, result?.SourceLanguage);
        }
        finally
        {
            IronworksSettings.Instance = previous;
        }
    }

    [Fact]
    public async Task AutoDetect_SameChannelAndTargetWithoutKey_ReportsFailure()
    {
        using var scope = IronworksSettings.SuppressAutoSave();
        var previous = IronworksSettings.Instance;
        try
        {
            IronworksSettings.Instance = IronworksSettings.CreateDefault();
            var settings = IronworksSettings.Instance.TranslatorSettings!;
            settings.DeeplApiKeys = [];
            settings.DeeplAutoSourceLanguage = true;
            using var translator = new DeepLAPITranslator();
            var outcomes = new List<bool>();
            translator.OutcomeReported += (_, outcome) => outcomes.Add(outcome.Succeeded);

            // Reaching the missing-key fallback proves dispatch without contacting DeepL.
            var dispatcher = new TranslationDispatcher(null!, translator, null!);
            var request = new TranslationBatchRequest("テスト", TranslationLanguageCode.Korean, TranslationLanguageCode.Korean);
            var result = await dispatcher.TranslateWithSourceAsync(
                request, TranslatorEngine.DeepL_API, TestContext.Current.CancellationToken);
            Assert.Null(result);
            Assert.False(Assert.Single(outcomes));
        }
        finally
        {
            IronworksSettings.Instance = previous;
        }
    }

    [Fact]
    public async Task TranslateAsync_ShortCircuitsWhitespaceAndSameLanguageWithoutReportingFailure()
    {
        using var translator = new DeepLAPITranslator();
        var outcomeCount = 0;
        translator.OutcomeReported += (_, _) => outcomeCount++;

        Assert.Equal("   ", await translator.TranslateAsync("   ", TranslationLanguageCode.Japanese, TranslationLanguageCode.English));
        Assert.Equal("Hello", await translator.TranslateAsync("Hello", TranslationLanguageCode.English, TranslationLanguageCode.English));
        Assert.Equal(0, outcomeCount);
    }

    [Theory]
    [InlineData(0, 2, 0, true, 1)]
    [InlineData(1, 2, 0, true, 0)]
    [InlineData(0, 1, 0, false, 0)]
    [InlineData(0, 2, 1, false, 0)]
    public void TryGetNextApiKeyIndex_WrapsAroundMultipleKeysOncePerRequest(
        int currentIndex,
        int keyCount,
        int attempt,
        bool expectedCanRetry,
        int expectedNextIndex)
    {
        var canRetry = DeepLAPITranslator.TryGetNextApiKeyIndex(
            currentIndex,
            keyCount,
            attempt,
            out var nextIndex);

        Assert.Equal(expectedCanRetry, canRetry);
        Assert.Equal(expectedNextIndex, nextIndex);
    }
}

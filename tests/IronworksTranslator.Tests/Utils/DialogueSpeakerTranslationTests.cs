using IronworksTranslator.Utils.Translator;

namespace IronworksTranslator.Tests.Utils;

public class DialogueSpeakerTranslationTests
{
    [Fact]
    public async Task TranslateOrOriginalAsync_TranslatesTrimmedSpeakerSeparately()
    {
        string? observedInput = null;

        var result = await DialogueSpeakerTranslation.TranslateOrOriginalAsync(
            "  Alphinaud  ",
            (input, _) =>
            {
                observedInput = input;
                return Task.FromResult("  알피노  ");
            },
            CancellationToken.None);

        Assert.Equal("Alphinaud", observedInput);
        Assert.Equal("알피노", result);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task TranslateOrOriginalAsync_EmptySpeakerSkipsTranslation(string? speaker)
    {
        var called = false;

        var result = await DialogueSpeakerTranslation.TranslateOrOriginalAsync(
            speaker,
            (_, _) =>
            {
                called = true;
                return Task.FromResult("translated");
            },
            CancellationToken.None);

        Assert.False(called);
        Assert.Equal(string.Empty, result);
    }

    [Fact]
    public async Task TranslateOrOriginalAsync_FailureKeepsOriginalSpeaker()
    {
        Exception? observedException = null;

        var result = await DialogueSpeakerTranslation.TranslateOrOriginalAsync(
            "Alphinaud",
            (_, _) => throw new InvalidOperationException("translation failed"),
            CancellationToken.None,
            ex => observedException = ex);

        Assert.Equal("Alphinaud", result);
        Assert.IsType<InvalidOperationException>(observedException);
    }

    [Fact]
    public async Task TranslateOrOriginalAsync_EmptyResultKeepsOriginalSpeaker()
    {
        var result = await DialogueSpeakerTranslation.TranslateOrOriginalAsync(
            "Alphinaud",
            (_, _) => Task.FromResult("   "),
            CancellationToken.None);

        Assert.Equal("Alphinaud", result);
    }

    [Fact]
    public async Task TranslateOrOriginalAsync_RequestedCancellationPropagates()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => DialogueSpeakerTranslation.TranslateOrOriginalAsync(
                "Alphinaud",
                (_, token) => Task.FromCanceled<string>(token),
                cancellation.Token));
    }

    [Fact]
    public async Task TranslateOrOriginalAsync_UsesOfficialNpcNameWithoutCallingTranslator()
    {
        var translatorCalled = false;

        var result = await DialogueSpeakerTranslation.TranslateOrOriginalAsync(
            "  Urianger  ",
            (_, _) =>
            {
                translatorCalled = true;
                return Task.FromResult("유리앙거");
            },
            CancellationToken.None,
            tryResolveOfficialName: speaker => speaker == "Urianger" ? "위리앙제" : null);

        Assert.False(translatorCalled);
        Assert.Equal("위리앙제", result);
    }

    [Fact]
    public async Task TranslateOrOriginalAsync_FallsBackToTranslatorWhenOfficialNameMissing()
    {
        var translatorCalled = false;

        var result = await DialogueSpeakerTranslation.TranslateOrOriginalAsync(
            "Mysterious Stranger",
            (_, _) =>
            {
                translatorCalled = true;
                return Task.FromResult("수수께끼의 이방인");
            },
            CancellationToken.None,
            tryResolveOfficialName: _ => null);

        Assert.True(translatorCalled);
        Assert.Equal("수수께끼의 이방인", result);
    }
}

using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.ViewModels.Windows;
using IronworksTranslator.Models;
using IronworksTranslator.Models.Settings;
using IronworksTranslator.Views.Windows;
using Sharlayan.Core;

namespace IronworksTranslator.Tests.ViewModels;

public class ChatWindowViewModelHelperTests
{
    [Theory]
    [InlineData("Author: body", "Author")]
    [InlineData("Author: meet at 12:30", "Author")]
    [InlineData(":leading", "")]
    [InlineData("No delimiter", "")]
    [InlineData("", "")]
    public void GetAuthorFromLine_ReturnsTextBeforeColon(string line, string expected)
    {
        Assert.Equal(expected, ChatWindowViewModel.GetAuthorFromLine(line));
    }

    [Theory]
    [InlineData("Author: body", "body")]
    [InlineData("Author: meet at 12:30", "meet at 12:30")]
    [InlineData(":leading", ":leading")]
    [InlineData("No delimiter", "No delimiter")]
    [InlineData("", "")]
    public void GetBodyFromLine_ReturnsTextAfterColon(string line, string expected)
    {
        Assert.Equal(expected, ChatWindowViewModel.GetBodyFromLine(line));
    }

    [Theory]
    [InlineData("Author: waves hello", "waves hello")]
    [InlineData("Author waves hello", "waves hello")]
    [InlineData("Author：waves hello", "waves hello")]
    [InlineData("AuthorTonberry waves hello", "waves hello")]
    [InlineData("Author", "")]
    [InlineData("Someone else waves", "Someone else waves")]
    public void StripAuthorPrefix_RemovesKnownAuthorPrefix(string value, string expected)
    {
        Assert.Equal(expected, ChatWindowViewModel.StripAuthorPrefix(value, "Author"));
    }

    [Fact]
    public void GetEmoteBody_PrefersDecodedMessageAndRemovesAuthor()
    {
        var raw = new ChatLogItem
        {
            Line = "Raw Player: raw body",
            Message = "Raw Player raw body",
            PlayerName = "Raw Player",
            PlayerCharacterName = "Raw Player"
        };
        var decoded = new ChatLogItem
        {
            Line = "Decoded Player: decoded body",
            Message = "Decoded Player decoded body",
            PlayerName = "Decoded Player",
            PlayerCharacterName = "Decoded Player"
        };

        var result = ChatWindowViewModel.GetEmoteBody(raw, decoded);

        Assert.Equal("decoded body", result);
    }

    [Theory]
    [InlineData("salue le groupe", ClientLanguage.French, ClientLanguage.French)]
    [InlineData("winkt der Gruppe zu", ClientLanguage.German, ClientLanguage.German)]
    [InlineData("waves hello", ClientLanguage.Japanese, ClientLanguage.English)]
    [InlineData("こんにちは hello", ClientLanguage.Japanese, ClientLanguage.Japanese)]
    [InlineData("안녕 hello", ClientLanguage.Japanese, ClientLanguage.Japanese)]
    [InlineData("123 !!!", ClientLanguage.Japanese, ClientLanguage.Japanese)]
    public void ResolveEmoteSourceLanguage_UsesEnglishOnlyForPureEnglishEmotes(
        string sentence,
        ClientLanguage configuredLanguage,
        ClientLanguage expected)
    {
        var result = ChatWindowViewModel.ResolveEmoteSourceLanguage(sentence, configuredLanguage);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void CreateDialogueEntry_PreservesAuthorAsSpeaker()
    {
        var translation = new TranslationText(
            "Welcome back.",
            TranslationLanguageCode.English,
            TranslationLanguageCode.Korean)
        {
            Author = "Alphinaud",
            TranslatedText = "어서 와.",
        };

        var entry = ChatWindowViewModel.CreateDialogueEntry(translation);

        Assert.NotNull(entry);
        Assert.Equal(DialogueKind.ChatLog, entry.Kind);
        Assert.Equal("Alphinaud", entry.Speaker);
        Assert.Equal("어서 와.", entry.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void CreateDialogueEntry_MissingTranslation_PreservesOriginalAndSpeaker(string? result)
    {
        var text = new TranslationText("Sample", TranslationLanguageCode.English, TranslationLanguageCode.Korean)
        {
            Author = "Speaker",
            TranslatedText = result
        };

        var entry = ChatWindowViewModel.CreateDialogueEntry(text);
        Assert.NotNull(entry);
        Assert.Equal(text.OriginalText, entry.Text);
        Assert.Equal(text.Author, entry.Speaker);
        Assert.Equal(result, text.TranslatedText);
    }

    [Theory]
    [InlineData("DPSテスト", ClientLanguage.English, false)]
    [InlineData("Merci beaucoup", ClientLanguage.English, false)]
    [InlineData("Guten Morgen", ClientLanguage.English, false)]
    [InlineData("こんにちは ㅋㅋ", ClientLanguage.Korean, false)]
    [InlineData("Test テスト", ClientLanguage.Japanese, false)]
    [InlineData("테스트 123!", ClientLanguage.Korean, true)]
    [InlineData("テスト。", ClientLanguage.Japanese, true)]
    public void IsTargetLanguageText_OnlySkipsUnambiguousText(string input, ClientLanguage target, bool skip)
    {
        Assert.Equal(skip, ChatWindowViewModel.IsTargetLanguageText(input, target));
    }

    [Theory]
    [InlineData(DialogueTranslationMethod.MemorySearch, false, false)]
    [InlineData(DialogueTranslationMethod.MemorySearch, true, true)]
    [InlineData(DialogueTranslationMethod.ChatMessage, true, false)]
    public void MemoryDialogue_RequiresEnabledChannelAndMemoryMode(
        DialogueTranslationMethod method, bool show, bool expected)
    {
        using var scope = IronworksSettings.SuppressAutoSave();
        var channel = new ChatChannel { Show = show };
        Assert.Equal(expected, DialogueWindow.ShouldTranslateMemoryDialogue(method, channel));
    }

    [Theory]
    [InlineData(false, true, true, false)]
    [InlineData(true, false, true, false)]
    [InlineData(true, true, false, false)]
    [InlineData(true, true, true, true)]
    public async Task MemoryDialogue_ChecksChannelBeforeTranslationAndAtDisplay(
        bool initiallyEnabled, bool enabledAtCompletion, bool stayEnabledOnUi, bool shouldDisplay)
    {
        using var scope = IronworksSettings.SuppressAutoSave();
        var channel = new ChatChannel { Show = initiallyEnabled };
        var settings = new TranslatorSettings { DialogueTranslationMethod = DialogueTranslationMethod.MemorySearch };
        var pending = new TaskCompletionSource<TranslationText?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var text = new TranslationText("Sample", TranslationLanguageCode.English, TranslationLanguageCode.Korean);
        TranslationText? displayed = null;
        var started = false;

        var delivery = DialogueWindow.DeliverMemoryDialogueAsync(channel, settings,
            () =>
            {
                started = true;
                return pending.Task;
            },
            update =>
            {
                if (!stayEnabledOnUi)
                    channel.Show = false;
                update();
                return Task.CompletedTask;
            },
            item => displayed = item);

        channel.Show = enabledAtCompletion;
        pending.SetResult(text);
        await delivery.WaitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(initiallyEnabled, started);
        Assert.Same(shouldDisplay ? text : null, displayed);
    }
}

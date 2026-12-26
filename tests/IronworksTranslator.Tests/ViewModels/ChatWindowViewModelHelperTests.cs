using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.ViewModels.Windows;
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

    [Fact]
    public void CreateDialogueEntry_WithoutTranslatedText_ReturnsNull()
    {
        var translation = new TranslationText(
            "Welcome back.",
            TranslationLanguageCode.English,
            TranslationLanguageCode.Korean);

        Assert.Null(ChatWindowViewModel.CreateDialogueEntry(translation));
    }
}

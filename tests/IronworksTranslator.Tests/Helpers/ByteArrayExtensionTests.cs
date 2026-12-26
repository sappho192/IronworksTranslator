using IronworksTranslator.Helpers.Extensions;
using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Services.FFXIV;
using IronworksTranslator.ViewModels.Windows;
using System.Text;

namespace IronworksTranslator.Tests.Helpers;

public class ByteArrayExtensionTests
{
    [Theory]
    [InlineData(new byte[] { 0x02 })]
    [InlineData(new byte[] { 0x02, 0x2E })]
    [InlineData(new byte[] { 0x02, 0x2E, 0x00, 0x03 })]
    [InlineData(new byte[] { 0x02, 0x2E, 0x04, 0x02, 0xCA, 0x03 })]
    [InlineData(new byte[] { 0x02, 0x2E, 0x03, 0x02, 0xCA, 0x00 })]
    [InlineData(new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F })]
    public void DecodeAutoTranslateAll_IgnoresMalformedOrPlainBytesWithoutAutoTranslate(byte[] bodyBytes)
    {
        var rawMessage = BuildSayMessage(bodyBytes);

        var (marker, source, target) = rawMessage.DecodeAutoTranslateAll(
            ClientLanguage.English,
            ClientLanguage.Korean);

        Assert.False(marker.HasAutoTranslate);
        Assert.Empty(marker.Blocks);
        Assert.Same(marker, source);
        Assert.Same(marker, target);
    }

    [Theory]
    [InlineData(new byte[] { 0x02, 0xCA }, 0x2CAL)]
    [InlineData(new byte[] { 0x02, 0xF0, 0xCF }, 0x2F0CFL)]
    [InlineData(new byte[] { 0x04, 0xF2, 0x01, 0x95 }, 0x4F20195L)]
    public void TryGetAutoTranslatePayloadKey_UsesBigEndianPayloads(byte[] payload, long expected)
    {
        var result = ByteArrayExtension.TryGetAutoTranslatePayloadKey(payload, out var key);

        Assert.True(result);
        Assert.Equal((ulong)expected, key);
    }

    [Theory]
    [InlineData(0x2CAUL, ClientLanguage.English, "Nice to meet you.")]
    [InlineData(0x2CAUL, ClientLanguage.Japanese, "\u306F\u3058\u3081\u307E\u3057\u3066\u3002")]
    [InlineData(0x2CAUL, ClientLanguage.Korean, "\uCC98\uC74C \uBD59\uACA0\uC2B5\uB2C8\uB2E4.")]
    [InlineData(0x2F0CFUL, ClientLanguage.Korean, "\uC7AC\uBBF8\uC788\uC5C8\uC5B4\uC694.")]
    [InlineData(0x4F20195UL, ClientLanguage.Korean, "\uC54C\uACA0\uC2B5\uB2C8\uB2E4.")]
    public void AutoTranslateDictionary_ResolvesGeneratedCompletionData(
        ulong key,
        ClientLanguage language,
        string expected)
    {
        var result = AutoTranslateDictionary.TryResolve(key, language, out var text);

        Assert.True(result);
        Assert.Equal(expected, text);
    }

    [Fact]
    public void AutoTranslateDictionary_FallsBackToSpecifiedLanguageWhenEntryIsMissing()
    {
        const ulong key = 0x14F20629UL;

        var exactResult = AutoTranslateDictionary.TryResolve(key, ClientLanguage.Korean, out _);
        var fallbackResult = AutoTranslateDictionary.TryResolveWithFallback(
            key,
            ClientLanguage.Korean,
            ClientLanguage.Japanese,
            out var text,
            out var resolvedLanguage);

        Assert.False(exactResult);
        Assert.True(fallbackResult);
        Assert.Equal("\u30B3\u30DF\u30E5\u30CB\u30C6\u30A3\u30D5\u30A1\u30A4\u30F3\u30C0\u30FC", text);
        Assert.Equal(ClientLanguage.Japanese, resolvedLanguage);
    }

    [Fact]
    public void IsPureAutoTranslateMessage_ReturnsTrueForMarkerOnlyBody()
    {
        var rawMessage = BuildSayMessage(CreateAutoTranslateBlock(0x02, 0xCA));

        var (markerDecode, _, _) = rawMessage.DecodeAutoTranslateAll(
            ClientLanguage.English,
            ClientLanguage.Korean);

        Assert.True(ChatWindowViewModel.IsPureAutoTranslateMessage(markerDecode));
    }

    [Fact]
    public void IsPureAutoTranslateMessage_ReturnsFalseForMixedBody()
    {
        var rawMessage = BuildSayMessage(
            Encoding.UTF8.GetBytes("Hello "),
            CreateAutoTranslateBlock(0x02, 0xCA));

        var (markerDecode, _, _) = rawMessage.DecodeAutoTranslateAll(
            ClientLanguage.English,
            ClientLanguage.Korean);

        Assert.False(ChatWindowViewModel.IsPureAutoTranslateMessage(markerDecode));
    }

    [Fact]
    public void DecodeAutoTranslateAll_UsesChannelLanguageFallbackForKnownKeyMissingInTargetLanguage()
    {
        var rawMessage = BuildSayMessage(CreateAutoTranslateBlock(0x14, 0xF2, 0x06, 0x29));

        var (_, source, target) = rawMessage.DecodeAutoTranslateAll(
            ClientLanguage.Japanese,
            ClientLanguage.Korean);

        var block = Assert.Single(target.Blocks);
        Assert.Equal(
            "\u30B3\u30DF\u30E5\u30CB\u30C6\u30A3\u30D5\u30A1\u30A4\u30F3\u30C0\u30FC",
            ChatWindowViewModel.GetBodyFromLine(source.DecodedChat.Line));
        Assert.Equal(
            "\u30B3\u30DF\u30E5\u30CB\u30C6\u30A3\u30D5\u30A1\u30A4\u30F3\u30C0\u30FC",
            ChatWindowViewModel.GetBodyFromLine(target.DecodedChat.Line));
        Assert.True(block.SourceResolved);
        Assert.True(block.TargetResolved);
        Assert.Equal(
            "\u30B3\u30DF\u30E5\u30CB\u30C6\u30A3\u30D5\u30A1\u30A4\u30F3\u30C0\u30FC",
            block.TargetText);
    }

    [Fact]
    public void DecodeAutoTranslateAll_UsesFallbackForUnknownKeys()
    {
        var rawMessage = BuildSayMessage(CreateAutoTranslateBlock(0xFF, 0xFF, 0xFF));

        var (_, source, target) = rawMessage.DecodeAutoTranslateAll(
            ClientLanguage.English,
            ClientLanguage.Korean);

        var block = Assert.Single(target.Blocks);
        Assert.Equal(AutoTranslateDictionary.FallbackText, ChatWindowViewModel.GetBodyFromLine(source.DecodedChat.Line));
        Assert.Equal(AutoTranslateDictionary.FallbackText, ChatWindowViewModel.GetBodyFromLine(target.DecodedChat.Line));
        Assert.False(block.SourceResolved);
        Assert.False(block.TargetResolved);
    }

    [Fact]
    public void DecodeAutoTranslateAll_DecodesMarkerSourceAndTargetLiteralsInSinglePass()
    {
        var rawMessage = BuildSayMessage(
            Encoding.UTF8.GetBytes("Hi "),
            CreateAutoTranslateBlock(0x02, 0xCA),
            Encoding.UTF8.GetBytes(" !"));

        var (markerCombined, sourceCombined, targetCombined) = rawMessage.DecodeAutoTranslateAll(
            ClientLanguage.English,
            ClientLanguage.Korean);

        Assert.True(markerCombined.HasAutoTranslate);
        Assert.Equal("Hi [定型文] !", ChatWindowViewModel.GetBodyFromLine(markerCombined.DecodedChat.Line));
        Assert.Equal("Hi Nice to meet you. !", ChatWindowViewModel.GetBodyFromLine(sourceCombined.DecodedChat.Line));
        Assert.Equal("Hi 처음 뵙겠습니다. !", ChatWindowViewModel.GetBodyFromLine(targetCombined.DecodedChat.Line));
        var block = Assert.Single(markerCombined.Blocks);
        Assert.Equal(0x2CAUL, block.PayloadKey);
        Assert.True(block.SourceResolved);
        Assert.True(block.TargetResolved);
        Assert.Equal("Nice to meet you.", block.SourceText);
        Assert.Equal("처음 뵙겠습니다.", block.TargetText);
    }

    [Fact]
    public void DecodeAutoTranslateAll_HandlesUnparseablePayloadWithoutThrowing()
    {
        var rawMessage = BuildSayMessage(CreateAutoTranslateBlock(1, 2, 3, 4, 5, 6, 7, 8, 9));

        var (markerCombined, _, _) = rawMessage.DecodeAutoTranslateAll(
            ClientLanguage.English,
            ClientLanguage.Korean);

        Assert.True(markerCombined.HasAutoTranslate);
        var block = Assert.Single(markerCombined.Blocks);
        Assert.False(block.SourceResolved);
        Assert.False(block.TargetResolved);
        Assert.Equal(AutoTranslateDictionary.FallbackText, block.TargetText);
    }

    private static byte[] BuildSayMessage(params byte[][] bodyParts)
    {
        List<byte> bytes = [0x00, 0x00, 0x00, 0x00, 0x0A, 0x00, 0x00, 0x00];
        bytes.AddRange(Encoding.UTF8.GetBytes(":Python Volca:"));
        foreach (var bodyPart in bodyParts)
        {
            bytes.AddRange(bodyPart);
        }

        return [.. bytes];
    }

    private static byte[] CreateAutoTranslateBlock(params byte[] payload)
    {
        List<byte> bytes = [0x02, 0x2E, (byte)(payload.Length + 1)];
        bytes.AddRange(payload);
        bytes.Add(0x03);
        return [.. bytes];
    }
}

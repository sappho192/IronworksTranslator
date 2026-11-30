using IronworksTranslator.Services.FFXIV;

namespace IronworksTranslator.Tests.Services.FFXIV;

public class ChatLookupServiceTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void HasAnyDialogueCapability_StartsForEachIndependentSource(
        bool standardTalk,
        bool battleTalk)
    {
        Assert.True(
            ChatLookupService.HasAnyDialogueCapability(
                standardTalk,
                battleTalk));
    }

    [Fact]
    public void HasAnyDialogueCapability_StopsWhenNoSourceIsReady()
    {
        Assert.False(ChatLookupService.HasAnyDialogueCapability(false, false));
    }

    [Theory]
    [InlineData(@"C:\Games\FFXIV\game\ffxiv_dx11.exe", @"C:\Games\FFXIV\boot\ffxivboot.exe", true)]
    [InlineData(@"C:\Games\FFXIV\Game\FFXIV_DX11.exe", @"C:\Games\FFXIV\boot\ffxivboot.exe", true)]
    [InlineData(@"C:\Games\FFXIV_KR\Game\ffxiv_dx11.exe", @"C:\Games\FFXIV_KR\game\ffxiv_dx11.exe", false)]
    public void IsGlobalFfxivExecutablePath_ChecksBootExecutableCaseInsensitively(
        string exePath,
        string existingFile,
        bool expected)
    {
        var result = ChatLookupService.IsGlobalFfxivExecutablePath(
            exePath,
            candidate => string.Equals(candidate, existingFile, StringComparison.OrdinalIgnoreCase));

        Assert.Equal(expected, result);
    }
}

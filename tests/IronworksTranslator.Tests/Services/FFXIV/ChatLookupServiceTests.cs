using IronworksTranslator.Services.FFXIV;

namespace IronworksTranslator.Tests.Services.FFXIV;

public class ChatLookupServiceTests
{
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

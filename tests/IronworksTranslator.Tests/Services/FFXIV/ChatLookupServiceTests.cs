using IronworksTranslator.Services.FFXIV;

namespace IronworksTranslator.Tests.Services.FFXIV;

public class ChatLookupServiceTests
{
    [Theory]
    [InlineData(@"C:\Games\FFXIV\game\ffxiv_dx11.exe", @"C:\Games\FFXIV\boot\ffxivboot.exe", true)]
    [InlineData(@"C:\Games\FFXIV_KR\Game\ffxiv_dx11.exe", @"C:\Games\FFXIV_KR\game\ffxiv_dx11.exe", false)]
    [InlineData(@"C:\ffxiv_dx11.exe", @"C:\boot\ffxivboot.exe", false)]
    [InlineData("", @"C:\Games\FFXIV\boot\ffxivboot.exe", false)]
    [InlineData("   ", @"C:\Games\FFXIV\boot\ffxivboot.exe", false)]
    [InlineData(null, @"C:\Games\FFXIV\boot\ffxivboot.exe", false)]
    public void IsGlobalFfxivExecutablePath_ChecksSiblingBootExecutableAndRejectsInvalidPaths(
        string? exePath,
        string existingFile,
        bool expected)
    {
        var result = ChatLookupService.IsGlobalFfxivExecutablePath(
            exePath,
            candidate => string.Equals(candidate, existingFile, StringComparison.Ordinal));

        Assert.Equal(expected, result);
    }
}

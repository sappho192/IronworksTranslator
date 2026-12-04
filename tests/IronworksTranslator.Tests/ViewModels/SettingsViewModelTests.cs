using IronworksTranslator.ViewModels.Pages;

namespace IronworksTranslator.Tests.ViewModels;

public class SettingsViewModelTests
{
    [Theory]
    [InlineData(0, "0B")]
    [InlineData(1, "1Bytes")]
    [InlineData(1024, "1KB")]
    [InlineData(1048576, "1MB")]
    public void FormatBytes_UsesReadableUnits(long bytes, string expected)
    {
        Assert.Equal(expected, SettingsViewModel.FormatBytes(bytes));
    }
}

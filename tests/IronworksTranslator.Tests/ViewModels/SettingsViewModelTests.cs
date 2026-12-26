using IronworksTranslator.ViewModels.Pages;
using System.Globalization;

namespace IronworksTranslator.Tests.ViewModels;

public class SettingsViewModelTests
{
    [Theory]
    [InlineData(0, "0B")]
    [InlineData(1, "1Bytes")]
    [InlineData(1023, "1023Bytes")]
    [InlineData(1024, "1KB")]
    [InlineData(1536, "1.5KB")]
    [InlineData(1048576, "1MB")]
    [InlineData(1073741824, "1GB")]
    public void FormatBytes_UsesReadableInvariantUnits(long bytes, string expected)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            Assert.Equal(expected, SettingsViewModel.FormatBytes(bytes));
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }
}

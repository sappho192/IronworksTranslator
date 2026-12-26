using IronworksTranslator.Utils.UI;
using System.Windows;

namespace IronworksTranslator.Tests.Utils;

public class WindowCheckerTests
{
    [Theory]
    [InlineData(0, 0, 400, 200, 0, 0, 1920, 1040, true)]
    [InlineData(100, 0, 400, 200, 0, 0, 1920, 1040, true)]
    [InlineData(0, 100, 400, 200, 0, 0, 1920, 1040, true)]
    [InlineData(100, 100, 0, double.NaN, 0, 0, 1920, 1040, true)]
    [InlineData(100, 100, -50, 0, 0, 0, 1920, 1040, true)]
    [InlineData(-1800, 100, 400, 200, -1920, 0, 1920, 1040, true)]
    [InlineData(1920, 100, 400, 200, 0, 0, 1920, 1040, false)]
    [InlineData(100, 1040, 400, 200, 0, 0, 1920, 1040, false)]
    [InlineData(3000, 100, 400, 200, 0, 0, 1920, 1040, false)]
    [InlineData(-1000, 100, 400, 200, 0, 0, 1920, 1040, false)]
    [InlineData(100, 2000, 400, 200, 0, 0, 1920, 1040, false)]
    [InlineData(100, -500, 400, 200, 0, 0, 1920, 1040, false)]
    [InlineData(double.NaN, 100, 400, 200, 0, 0, 1920, 1040, false)]
    [InlineData(100, double.PositiveInfinity, 400, 200, 0, 0, 1920, 1040, false)]
    public void ShouldApplySavedPosition_ValidatesVisibleOverlapAndFallbackDimensions(
        double savedLeft,
        double savedTop,
        double width,
        double height,
        double screenLeft,
        double screenTop,
        double screenWidth,
        double screenHeight,
        bool expected)
    {
        var screen = new Rect(screenLeft, screenTop, screenWidth, screenHeight);

        Assert.Equal(
            expected,
            WindowChecker.ShouldApplySavedPosition(savedLeft, savedTop, width, height, screen));
    }
}

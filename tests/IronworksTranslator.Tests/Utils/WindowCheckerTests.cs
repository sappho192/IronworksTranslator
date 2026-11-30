using IronworksTranslator.Utils.UI;
using System.Windows;

namespace IronworksTranslator.Tests.Utils;

public class WindowCheckerTests
{
    [Fact]
    public void ShouldApplySavedPosition_AllowsZeroDockedPositionOnScreen()
    {
        var screen = new Rect(0, 0, 1920, 1040);

        Assert.True(WindowChecker.ShouldApplySavedPosition(0, 0, 400, 200, screen));
        Assert.True(WindowChecker.ShouldApplySavedPosition(100, 0, 400, 200, screen));
        Assert.True(WindowChecker.ShouldApplySavedPosition(0, 100, 400, 200, screen));
    }

    [Fact]
    public void ShouldApplySavedPosition_RejectsOffScreenAndInvalidCoordinates()
    {
        var screen = new Rect(0, 0, 1920, 1040);

        Assert.False(WindowChecker.ShouldApplySavedPosition(3000, 100, 400, 200, screen));
        Assert.False(WindowChecker.ShouldApplySavedPosition(-1000, 100, 400, 200, screen));
        Assert.False(WindowChecker.ShouldApplySavedPosition(double.NaN, 100, 400, 200, screen));
        Assert.False(WindowChecker.ShouldApplySavedPosition(100, double.PositiveInfinity, 400, 200, screen));
    }
}

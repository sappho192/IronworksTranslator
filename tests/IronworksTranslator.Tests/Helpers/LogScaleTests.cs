using IronworksTranslator.Helpers;

namespace IronworksTranslator.Tests.Helpers;

public class LogScaleTests
{
    [Theory]
    [InlineData(0.01, 0.0)]
    [InlineData(0.03162277660168379, 0.0625)]
    [InlineData(0.1, 0.25)]
    [InlineData(1.0, 1.0)]
    public void ScaleAndInvert_MapExpectedLogarithmicPoints(double raw, double expectedScaled)
    {
        var scale = new LogScale(0.01, 1.0);

        Assert.Equal(expectedScaled, scale.Scale(raw), precision: 10);
        Assert.Equal(raw, scale.Invert(expectedScaled), precision: 10);
    }
}

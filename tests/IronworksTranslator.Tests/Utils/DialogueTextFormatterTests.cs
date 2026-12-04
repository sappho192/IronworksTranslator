using IronworksTranslator.Utils.UI;

namespace IronworksTranslator.Tests.Utils;

public class DialogueTextFormatterTests
{
    [Theory]
    [InlineData("Alphinaud", "Welcome back.", "Alphinaud: Welcome back.")]
    [InlineData(null, "Welcome back.", "Welcome back.")]
    [InlineData("", "Welcome back.", "Welcome back.")]
    [InlineData("   ", "Welcome back.", "Welcome back.")]
    public void Format_IncludesSpeakerPrefixOnlyWhenNonBlank(string? speaker, string text, string expected)
    {
        Assert.Equal(expected, DialogueTextFormatter.Format(speaker, text));
    }
}

using IronworksTranslator.Helpers.Extensions;

namespace IronworksTranslator.Tests.Helpers;

public class StringExtensionTests
{
    [Theory]
    [InlineData("가", true)]
    [InlineData("힣", true)]
    [InlineData("ㄱ", true)]
    [InlineData("ㆎ", true)]
    [InlineData("안녕하세요", true)]
    [InlineData("\uABFF\uD7A4\u3130\u318F", false)]
    [InlineData("hello", false)]
    public void HasKorean_DetectsHangulRanges(string value, bool expected)
    {
        Assert.Equal(expected, value.HasKorean());
    }

    [Theory]
    [InlineData("ぁ", true)]
    [InlineData("ゟ", true)]
    [InlineData("゠", true)]
    [InlineData("ー", true)]
    [InlineData("ヿ", true)]
    [InlineData("一", true)]
    [InlineData("こんにちは", true)]
    [InlineData("カタカナ", true)]
    [InlineData("漢字", true)]
    [InlineData("\u303F\u3100\u4DFF", false)]
    [InlineData("hello", false)]
    public void HasJapanese_DetectsJapaneseRanges(string value, bool expected)
    {
        Assert.Equal(expected, value.HasJapanese());
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("z", true)]
    [InlineData("A", true)]
    [InlineData("Z", true)]
    [InlineData("hello", true)]
    [InlineData("HELLO", true)]
    [InlineData("^_^", false)]
    [InlineData("@[]{}", false)]
    [InlineData("12345", false)]
    public void HasEnglish_DetectsAsciiLetters(string value, bool expected)
    {
        Assert.Equal(expected, value.HasEnglish());
    }
}

using IronworksTranslator.Utils.Translator;

namespace IronworksTranslator.Tests.Utils;

public class GlossaryHintParserTests
{
    [Fact]
    public void Parse_ReturnsEmptyForBlankInput()
    {
        Assert.Empty(GlossaryHintParser.Parse(null));
        Assert.Empty(GlossaryHintParser.Parse(""));
        Assert.Empty(GlossaryHintParser.Parse("   \r\n  "));
    }

    [Fact]
    public void Parse_SupportsCommonSeparatorsAndDeduplicates()
    {
        const string input = """
            暁の血盟 -> 새벽의 혈맹
            G'raha Tia => 그라하 티아
            Eorzea → 에오르제아
            Scion: 혈맹원
            暁の血盟 -> 새벽의 혈맹
            invalid line without separator
            -> missing source
            missing target ->
            """;

        var terms = GlossaryHintParser.Parse(input);

        Assert.Equal(4, terms.Count);
        Assert.Equal(("暁の血盟", "새벽의 혈맹"), (terms[0].Source, terms[0].Target));
        Assert.Equal(("G'raha Tia", "그라하 티아"), (terms[1].Source, terms[1].Target));
        Assert.Equal(("Eorzea", "에오르제아"), (terms[2].Source, terms[2].Target));
        Assert.Equal(("Scion", "혈맹원"), (terms[3].Source, terms[3].Target));
    }

    [Fact]
    public void Parse_CapsAtWorkerLimitAndDropsOverlongTerms()
    {
        var lines = Enumerable.Range(1, 25)
            .Select(i => $"term{i} -> 번역{i}");

        var terms = GlossaryHintParser.Parse(string.Join("\n", lines));

        Assert.Equal(20, terms.Count);
        Assert.Equal("term1", terms[0].Source);
        Assert.Equal("term20", terms[^1].Source);

        var maxLen = new string('a', 120);
        var tooLong = new string('b', 121);
        var bounded = GlossaryHintParser.Parse(
            $"{maxLen} -> {maxLen}\n{tooLong} -> ok\nok -> {tooLong}");

        var kept = Assert.Single(bounded);
        Assert.Equal(maxLen, kept.Source);
        Assert.Equal(maxLen, kept.Target);

        Assert.False(GlossaryHintParser.TryFindOverlongTermLine($"{maxLen} -> {maxLen}", out _));
        Assert.True(GlossaryHintParser.TryFindOverlongTermLine($"valid -> ok\n{tooLong} -> ok", out var badSourceLine));
        Assert.Equal(2, badSourceLine);
        Assert.True(GlossaryHintParser.TryFindOverlongTermLine($"valid -> ok\n\nok -> {tooLong}", out var badTargetLine));
        Assert.Equal(3, badTargetLine);
    }
}

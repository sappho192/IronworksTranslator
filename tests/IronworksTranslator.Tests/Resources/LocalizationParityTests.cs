using IronworksTranslator.Models.Translator;
using IronworksTranslator.Utils;
using Lepo.i18n.DependencyInjection;
using Lepo.i18n.Yaml;
using Microsoft.Extensions.DependencyInjection;
using System.IO;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace IronworksTranslator.Tests.Resources;

public class LocalizationParityTests
{
    private static readonly Regex FormatPlaceholderRegex = new(@"\{(\d+)(?:[^}]*)\}", RegexOptions.Compiled);

    [Fact]
    public void LocalizationYamlResources_HaveExactKeyAndPlaceholderParity()
    {
        var koEntries = LoadEmbeddedYaml("IronworksTranslator.Resources.Strings.ko-KR.yaml");
        var enEntries = LoadEmbeddedYaml("IronworksTranslator.Resources.Strings.en-US.yaml");

        var missingInEn = koEntries.Keys.Except(enEntries.Keys, StringComparer.Ordinal).OrderBy(k => k).ToArray();
        var missingInKo = enEntries.Keys.Except(koEntries.Keys, StringComparer.Ordinal).OrderBy(k => k).ToArray();

        Assert.Empty(missingInEn);
        Assert.Empty(missingInKo);

        foreach (var (key, koValue) in koEntries)
        {
            var enValue = enEntries[key];
            Assert.False(string.IsNullOrWhiteSpace(koValue), $"ko-KR key '{key}' is blank.");
            Assert.False(string.IsNullOrWhiteSpace(enValue), $"en-US key '{key}' is blank.");

            var koPlaceholders = ExtractPlaceholderIndices(koValue);
            var enPlaceholders = ExtractPlaceholderIndices(enValue);
            Assert.Equal(koPlaceholders, enPlaceholders);
        }

        foreach (var profile in AnyderModelProfiles.AllKnown)
        {
            Assert.True(
                koEntries.ContainsKey(profile.NoteKey),
                $"Model profile '{profile.Id}' references missing NoteKey '{profile.NoteKey}'.");
        }
    }

    [Fact]
    public void Localizer_ResolvesRegisteredStringsAcrossCulturesAndFallsBackToKey()
    {
        var assembly = typeof(Localizer).Assembly;
        new ServiceCollection().AddStringLocalizer(builder =>
        {
            builder.FromYaml(assembly, "Resources/Strings/ko-KR.yaml", new("ko-KR"));
            builder.FromYaml(assembly, "Resources/Strings/en-US.yaml", new("en-US"));
        });

        try
        {
            Localizer.ChangeLanguage("en-US");
            Assert.Equal("Confirm", Localizer.GetString("confirm"));

            Localizer.ChangeLanguage("ko-KR");
            Assert.Equal("확인", Localizer.GetString("confirm"));

            const string missingKey = "tests.nonexistent.localization.key";
            Assert.Equal(missingKey, Localizer.GetString(missingKey));
            Assert.Equal(string.Empty, Localizer.GetString(string.Empty));
        }
        finally
        {
            Localizer.ChangeLanguage("ko-KR");
        }
    }

    private static Dictionary<string, string> LoadEmbeddedYaml(string resourceName)
    {
        var assembly = typeof(Localizer).Assembly;
        using var stream = assembly.GetManifestResourceStream(resourceName);
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream!);
        var yaml = new YamlStream();
        yaml.Load(reader);

        var root = Assert.IsType<YamlMappingNode>(yaml.Documents[0].RootNode);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in root.Children)
        {
            var key = ((YamlScalarNode)entry.Key).Value!;
            var value = ((YamlScalarNode)entry.Value).Value ?? string.Empty;
            Assert.True(entries.TryAdd(key, value), $"Duplicate key '{key}' in {resourceName}.");
        }

        return entries;
    }

    private static int[] ExtractPlaceholderIndices(string value)
    {
        return FormatPlaceholderRegex.Matches(value)
            .Select(m => int.Parse(m.Groups[1].Value))
            .Distinct()
            .OrderBy(i => i)
            .ToArray();
    }
}

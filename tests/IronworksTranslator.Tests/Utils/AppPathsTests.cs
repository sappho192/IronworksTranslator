using IronworksTranslator.Tests.TestSupport;
using IronworksTranslator.Utils;
using System.IO;

namespace IronworksTranslator.Tests.Utils;

public class AppPathsTests
{
    [Fact]
    public void FindSettingsMigrationSourcePath_UsesNewestEarlierSchemaWithoutChangingIt()
    {
        using var directory = new TempDirectoryScope();
        var legacyPath = directory.FilePath("settings.yaml");
        var version2Path = AppPaths.GetSettingsFilePath(directory.Path, 2);
        var version3Path = AppPaths.GetSettingsFilePath(directory.Path, 3);
        File.WriteAllText(legacyPath, "legacy");
        File.WriteAllText(version2Path, "version 2");
        File.WriteAllText(version3Path, "version 3");

        var source = AppPaths.FindSettingsMigrationSourcePath(
            directory.Path,
            currentSchemaVersion: 4);

        Assert.Equal(version3Path, source);
        Assert.Equal("legacy", File.ReadAllText(legacyPath));
        Assert.Equal("version 2", File.ReadAllText(version2Path));
        Assert.Equal("version 3", File.ReadAllText(version3Path));
    }

    [Fact]
    public void FindSettingsMigrationSourcePath_FallsBackToUnversionedLegacySettings()
    {
        using var directory = new TempDirectoryScope();
        var legacyPath = directory.FilePath("settings.yaml");
        File.WriteAllText(legacyPath, "legacy");

        var source = AppPaths.FindSettingsMigrationSourcePath(
            directory.Path,
            currentSchemaVersion: 2);

        Assert.Equal(legacyPath, source);
    }
}

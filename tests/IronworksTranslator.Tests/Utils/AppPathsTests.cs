using IronworksTranslator.Tests.TestSupport;
using IronworksTranslator.Utils;
using System.IO;

namespace IronworksTranslator.Tests.Utils;

public class AppPathsTests
{
    [Fact]
    public void FindSettingsMigrationSourcePath_UsesNewestEarlierSchemaAndSkipsCurrentOrNewer()
    {
        using var directory = new TempDirectoryScope();
        var legacyPath = directory.FilePath("settings.yaml");
        var version2Path = directory.FilePath("settings.v2.yaml");
        var version3Path = directory.FilePath("settings.v3.yaml");
        var version4Path = directory.FilePath("settings.v4.yaml");
        File.WriteAllText(legacyPath, "legacy");
        File.WriteAllText(version2Path, "version 2");
        File.WriteAllText(version3Path, "version 3");
        File.WriteAllText(version4Path, "version 4");

        var source = AppPaths.FindSettingsMigrationSourcePath(
            directory.Path,
            currentSchemaVersion: 4);

        Assert.Equal(version3Path, source);
    }

    [Fact]
    public void FindSettingsMigrationSourcePath_FallsBackToLegacyOrNullWhenNoEarlierFileExists()
    {
        using var directory = new TempDirectoryScope();
        Assert.Null(AppPaths.FindSettingsMigrationSourcePath(
            directory.Path,
            currentSchemaVersion: 2));

        var legacyPath = directory.FilePath("settings.yaml");
        File.WriteAllText(legacyPath, "legacy");

        var source = AppPaths.FindSettingsMigrationSourcePath(
            directory.Path,
            currentSchemaVersion: 2);

        Assert.Equal(legacyPath, source);
    }
}

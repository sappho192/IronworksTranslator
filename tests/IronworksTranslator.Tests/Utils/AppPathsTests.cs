using IronworksTranslator.Models.Settings;
using IronworksTranslator.Tests.TestSupport;
using IronworksTranslator.Utils;
using System.IO;

namespace IronworksTranslator.Tests.Utils;

[Collection(GlobalSettingsStateCollection.Name)]
public class AppPathsTests
{
    [Fact]
    public void LocalBuild_IsolatesSettingsLogsAndCachesButSharesModels()
    {
        // Local Release builds must use the same isolated profile as Debug.
        const string profile = "IronworksTranslator.Debug";
        var roaming = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), profile);
        var localRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var local = Path.Combine(localRoot, profile);

        Assert.Equal(Path.Combine(roaming, $"settings.v{AppPaths.SettingsSchemaVersion}.yaml"), AppPaths.SettingsFilePath);
        Assert.Equal(Path.Combine(roaming, "settings.yaml"), AppPaths.LegacySettingsFilePath);
        Assert.Equal(Path.Combine(local, "logs"), AppPaths.LogsDirectory);
        Assert.Equal(Path.Combine(local, "data", "sharlayan"), AppPaths.SharlayanCacheDirectory);
        Assert.Equal(Path.Combine(local, "data", "glossary", "glossary.json"), AppPaths.GlossaryCacheFilePath);
        Assert.Equal(Path.Combine(local, "data", "glossary", "glossary.meta.json"), AppPaths.GlossaryMetaFilePath);
        Assert.Equal(Path.Combine(localRoot, "IronworksTranslator", "data", "model"), AppPaths.ModelDirectory);
    }

    [Fact]
    public void DevelopmentFirstRun_CopiesCurrentSettingsOnceAndKeepsSubsequentWritesIndependent()
    {
        using var scope = IronworksSettings.SuppressAutoSave();
        using var stable = new TempDirectoryScope();
        using var debug = new TempDirectoryScope();
        var source = stable.FilePath("settings.v7.yaml");
        var destination = debug.FilePath("settings.v7.yaml");
        var original = IronworksSettings.SerializeSettings(IronworksSettings.CreateDefault());
        File.WriteAllText(source, original);
        File.WriteAllText(stable.FilePath("settings.v6.yaml"), "older");

        AppPaths.InitializeDevelopmentSettings(stable.Path, debug.Path, 7);

        Assert.Equal(original, File.ReadAllText(destination));
        Assert.False(File.Exists(debug.FilePath("settings.v6.yaml")));
        var copy = IronworksSettings.DeserializeSettings(File.ReadAllText(destination));
        copy.ChatUiSettings!.ShowDialogueInChat = !copy.ChatUiSettings.ShowDialogueInChat;
        IronworksSettings.EnqueuePendingSave(copy);
        IronworksSettings.FlushPendingSave(destination);
        Assert.Equal(original, File.ReadAllText(source));

        File.WriteAllText(source, "new stable settings");
        AppPaths.InitializeDevelopmentSettings(stable.Path, debug.Path, 7);
        var restored = IronworksSettings.DeserializeSettings(File.ReadAllText(destination));
        Assert.Equal(copy.ChatUiSettings.ShowDialogueInChat, restored.ChatUiSettings!.ShowDialogueInChat);

        File.WriteAllText(stable.FilePath("settings.v8.yaml"), "upgraded stable settings");
        AppPaths.InitializeDevelopmentSettings(stable.Path, debug.Path, 8);
        Assert.False(File.Exists(debug.FilePath("settings.v8.yaml")));
        Assert.Equal(destination, AppPaths.FindSettingsMigrationSourcePath(debug.Path, 8));

        File.Delete(destination);
        AppPaths.InitializeDevelopmentSettings(stable.Path, debug.Path, 7);
        Assert.False(File.Exists(destination));
    }

    [Theory]
    [InlineData("settings.v6.yaml")]
    [InlineData("settings.yaml")]
    public void DevelopmentFirstRun_PreservesOlderSchemaForLocalMigration(string name)
    {
        using var stable = new TempDirectoryScope();
        using var debug = new TempDirectoryScope();
        File.WriteAllText(stable.FilePath(name), "compatible");
        File.WriteAllText(stable.FilePath("settings.v8.yaml"), "future");

        AppPaths.InitializeDevelopmentSettings(stable.Path, debug.Path, 7);

        Assert.Equal(debug.FilePath(name), AppPaths.FindSettingsMigrationSourcePath(debug.Path, 7));
        Assert.Equal("compatible", File.ReadAllText(debug.FilePath(name)));
        Assert.False(File.Exists(debug.FilePath("settings.v8.yaml")));
    }

    [Theory]
    [InlineData("settings.yaml")]
    [InlineData("settings.v6.yaml")]
    [InlineData("settings.v8.yaml")]
    [InlineData(null)]
    public void DevelopmentProfile_DoesNotImportStableAfterFirstRunOrOverExistingSettings(string? existing)
    {
        using var stable = new TempDirectoryScope();
        using var debug = new TempDirectoryScope();
        if (existing != null)
            File.WriteAllText(debug.FilePath(existing), "debug");
        else
            AppPaths.InitializeDevelopmentSettings(stable.Path, debug.Path, 7);

        File.WriteAllText(stable.FilePath("settings.v7.yaml"), "stable");
        AppPaths.InitializeDevelopmentSettings(stable.Path, debug.Path, 7);
        Assert.False(File.Exists(debug.FilePath("settings.v7.yaml")));
        if (existing != null)
            Assert.Equal("debug", File.ReadAllText(debug.FilePath(existing)));
    }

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

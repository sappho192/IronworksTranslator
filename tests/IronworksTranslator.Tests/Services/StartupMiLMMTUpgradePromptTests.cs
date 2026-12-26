using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Services;
using IronworksTranslator.Tests.TestSupport;
using System.IO;

namespace IronworksTranslator.Tests.Services;

public class StartupMiLMMTUpgradePromptTests
{
    private static readonly LocalModelProfile TargetE2B =
        AnyderModelProfiles.Get(AnyderModelTier.Anyder_E2B);
    private static readonly LocalModelProfile LegacyV034B =
        RetiredLocalModelProfiles.All.Single(p =>
            p.AllowTemporaryFallback && p.FileName == "ironworks-translator-4b-v0.3.Q5_K_M.gguf");

    [Theory]
    [InlineData(TranslatorEngine.Papago)]
    [InlineData(TranslatorEngine.DeepL_API)]
    public void Evaluate_IgnoresNonLocalEngines(TranslatorEngine engine)
    {
        var plan = StartupMiLMMTUpgradePrompt.Evaluate(
            engine,
            TargetE2B,
            p => p == LegacyV034B);

        Assert.Equal(StartupMiLMMTUpgradeAction.None, plan.Action);
    }

    [Fact]
    public void Evaluate_ReturnsNoneWhenTargetAnyderModelIsAlreadyAvailable()
    {
        var plan = StartupMiLMMTUpgradePrompt.Evaluate(
            TranslatorEngine.Anyder,
            TargetE2B,
            p => p == TargetE2B || p == LegacyV034B);

        Assert.Equal(StartupMiLMMTUpgradeAction.None, plan.Action);
    }

    [Fact]
    public void Evaluate_ReturnsUpgradeFromLegacyWhenOnlyRetiredV03Exists()
    {
        var plan = StartupMiLMMTUpgradePrompt.Evaluate(
            TranslatorEngine.Anyder,
            TargetE2B,
            p => p == LegacyV034B);

        Assert.Equal(StartupMiLMMTUpgradeAction.UpgradeFromLegacyFallback, plan.Action);
        Assert.Equal(TargetE2B, plan.TargetProfile);
        Assert.Equal([LegacyV034B], plan.LegacyFallbackProfiles);
    }

    [Fact]
    public void Evaluate_ReturnsDownloadMissingModelWhenNoModelExists()
    {
        var plan = StartupMiLMMTUpgradePrompt.Evaluate(
            TranslatorEngine.Anyder,
            TargetE2B,
            _ => false);

        Assert.Equal(StartupMiLMMTUpgradeAction.DownloadMissingModel, plan.Action);
        Assert.Equal(TargetE2B, plan.TargetProfile);
        Assert.Empty(plan.LegacyFallbackProfiles);
    }

    [Fact]
    public async Task RunIfNeededAsync_UpgradeAcceptedAndCleanupAccepted_DownloadsAndDeletesLegacy()
    {
        var prompt = new StartupMiLMMTUpgradePrompt();
        var downloaded = new List<LocalModelProfile>();
        var deleted = new List<LocalModelProfile>();
        var fellBackToPapago = false;
        long reportedBytes = 0;

        await prompt.RunIfNeededAsync(
            TranslatorEngine.Anyder,
            TargetE2B,
            p => p == LegacyV034B || downloaded.Contains(p),
            (_, _) => Task.FromResult(true),
            _ => throw new InvalidOperationException("Unexpected missing-model prompt."),
            profile =>
            {
                downloaded.Add(profile);
                return true;
            },
            (_, totalBytes) =>
            {
                reportedBytes = totalBytes;
                return Task.FromResult(true);
            },
            profiles =>
            {
                deleted.AddRange(profiles);
                return Task.CompletedTask;
            },
            () => fellBackToPapago = true,
            p => p.FileSize);

        Assert.Equal([TargetE2B], downloaded);
        Assert.Equal(LegacyV034B.FileSize, reportedBytes);
        Assert.Equal([LegacyV034B], deleted);
        Assert.False(fellBackToPapago);
    }

    [Fact]
    public async Task RunIfNeededAsync_UpgradePostponed_KeepsV03FallbackWithoutSwitchingEngine()
    {
        var prompt = new StartupMiLMMTUpgradePrompt();
        var downloadCalled = false;
        var cleanupCalled = false;
        var fellBackToPapago = false;

        await prompt.RunIfNeededAsync(
            TranslatorEngine.Anyder,
            TargetE2B,
            p => p == LegacyV034B,
            (_, _) => Task.FromResult(false),
            _ => throw new InvalidOperationException("Unexpected missing-model prompt."),
            _ =>
            {
                downloadCalled = true;
                return true;
            },
            (_, _) =>
            {
                cleanupCalled = true;
                return Task.FromResult(true);
            },
            _ => Task.CompletedTask,
            () => fellBackToPapago = true);

        Assert.False(downloadCalled);
        Assert.False(cleanupCalled);
        Assert.False(fellBackToPapago);
    }

    [Fact]
    public async Task RunIfNeededAsync_UpgradeDownloadFails_SkipsCleanupAndKeepsV03Fallback()
    {
        var prompt = new StartupMiLMMTUpgradePrompt();
        var cleanupCalled = false;
        var fellBackToPapago = false;

        await prompt.RunIfNeededAsync(
            TranslatorEngine.Anyder,
            TargetE2B,
            p => p == LegacyV034B,
            (_, _) => Task.FromResult(true),
            _ => throw new InvalidOperationException("Unexpected missing-model prompt."),
            _ => false,
            (_, _) =>
            {
                cleanupCalled = true;
                return Task.FromResult(true);
            },
            _ => Task.CompletedTask,
            () => fellBackToPapago = true);

        Assert.False(cleanupCalled);
        Assert.False(fellBackToPapago);
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, true, false)]
    public async Task RunIfNeededAsync_NoModelAtAll_PromptsDownloadAndFallsBackOnlyWhenUnavailable(
        bool confirmDownload,
        bool downloadSucceeds,
        bool expectDownloadCall,
        bool expectPapagoFallback)
    {
        var prompt = new StartupMiLMMTUpgradePrompt();
        var downloadCalled = false;
        var fellBackToPapago = false;

        await prompt.RunIfNeededAsync(
            TranslatorEngine.Anyder,
            TargetE2B,
            _ => false,
            (_, _) => throw new InvalidOperationException("Unexpected legacy upgrade prompt."),
            _ => Task.FromResult(confirmDownload),
            _ =>
            {
                downloadCalled = true;
                return downloadSucceeds;
            },
            (_, _) => Task.FromResult(false),
            _ => Task.CompletedTask,
            () => fellBackToPapago = true);

        Assert.Equal(expectDownloadCall, downloadCalled);
        Assert.Equal(expectPapagoFallback, fellBackToPapago);
    }

    [Fact]
    public async Task DeleteModelFileAsync_UnloadsBeforeDeletingFileAndTempFileAndEmptyDirectory()
    {
        using var tempDir = new TempDirectoryScope("iw-anyder-test");

        var profile = new LocalModelProfile(
            Id: "test-profile",
            DisplayName: "Test Model",
            DirectoryName: tempDir.Path,
            Repository: "test/repo",
            FileName: "model.gguf",
            FileSize: 4,
            Sha256: "0000",
            EstimatedMemoryGb: 1.0,
            SupportedLanguages: [TranslationLanguageCode.Korean],
            NoteKey: "note");

        File.WriteAllText(profile.FilePath, "data");
        File.WriteAllText($"{profile.FilePath}.download", "part");

        var events = new List<string>();
        await MiLMMTModelStorageService.DeleteModelFileAsync(
            profile,
            path =>
            {
                Assert.True(File.Exists(path));
                events.Add($"unload:{path}");
                return Task.CompletedTask;
            });

        Assert.Equal([$"unload:{profile.FilePath}"], events);
        Assert.False(File.Exists(profile.FilePath));
        Assert.False(File.Exists($"{profile.FilePath}.download"));
        Assert.False(Directory.Exists(tempDir.Path));
    }
}

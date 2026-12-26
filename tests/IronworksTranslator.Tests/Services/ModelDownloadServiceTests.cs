using IronworksTranslator.Models.Enums;
using IronworksTranslator.Models.Translator;
using IronworksTranslator.Services;
using IronworksTranslator.Tests.TestSupport;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace IronworksTranslator.Tests.Services;

public class ModelDownloadServiceTests
{
    [Fact]
    public async Task PrepareMiLMMTModelAsync_DownloadsVerifiesInstallsAndSkipsRedownloadWhenValid()
    {
        using var tempDir = new TempDirectoryScope("IronworksTranslator.DownloadTests");
        var payload = Encoding.UTF8.GetBytes("verified-model-bytes");
        var expectedSha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var profile = CreateProfile(tempDir.Path, "test.gguf", payload.Length, expectedSha);
        var requestCount = 0;

        using var handler = new DelegateHttpMessageHandler((_, _) =>
        {
            requestCount++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            });
        });
        using var httpClient = new HttpClient(handler);
        var service = new ModelDownloadService(httpClient);

        await service.PrepareMiLMMTModelAsync(profile, progress: null, TestContext.Current.CancellationToken);

        Assert.Equal(1, requestCount);
        Assert.True(File.Exists(profile.FilePath));
        Assert.Equal(payload, File.ReadAllBytes(profile.FilePath));
        Assert.False(File.Exists($"{profile.FilePath}.download"));

        await service.PrepareMiLMMTModelAsync(profile, progress: null, TestContext.Current.CancellationToken);
        Assert.Equal(1, requestCount);
    }

    [Theory]
    [InlineData("wrong-sha256", true)]
    [InlineData("wrong-size", false)]
    public async Task PrepareMiLMMTModelAsync_DeletesTempFileAndDoesNotInstallWhenIntegrityFails(
        string scenario,
        bool sameSize)
    {
        using var tempDir = new TempDirectoryScope("IronworksTranslator.DownloadTests");
        var expectedPayload = Encoding.UTF8.GetBytes("expected-model-bytes");
        var corruptedPayload = sameSize
            ? Encoding.UTF8.GetBytes("corrupt!-model-bytes")
            : Encoding.UTF8.GetBytes("short");
        var expectedSha = Convert.ToHexString(SHA256.HashData(expectedPayload)).ToLowerInvariant();
        var profile = CreateProfile(tempDir.Path, $"{scenario}.gguf", expectedPayload.Length, expectedSha);

        using var handler = new DelegateHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(corruptedPayload),
            }));
        using var httpClient = new HttpClient(handler);
        var service = new ModelDownloadService(httpClient);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.PrepareMiLMMTModelAsync(profile, progress: null, TestContext.Current.CancellationToken));

        Assert.False(File.Exists(profile.FilePath));
        Assert.False(File.Exists($"{profile.FilePath}.download"));
    }

    private static LocalModelProfile CreateProfile(string directory, string fileName, long fileSize, string sha256)
    {
        return new LocalModelProfile(
            Id: "test-model",
            DisplayName: "Test Model",
            DirectoryName: directory,
            Repository: "test/repo",
            FileName: fileName,
            FileSize: fileSize,
            Sha256: sha256,
            EstimatedMemoryGb: 1.0,
            SupportedLanguages: [TranslationLanguageCode.Korean, TranslationLanguageCode.English],
            NoteKey: "settings.translator.engine.milmmt.note.1b");
    }
}

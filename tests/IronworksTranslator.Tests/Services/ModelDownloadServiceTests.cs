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
    public async Task DownloadModelAsync_VerifiesAndInstallsAtomicallyAndRemovesTempFile()
    {
        using var tempDir = new TempDirectoryScope("IronworksTranslator.DownloadTests");
        var payload = Encoding.UTF8.GetBytes("verified-model-bytes");
        var expectedSha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var fileName = "test.gguf";
        var targetPath = tempDir.FilePath(fileName);

        using var handler = new DelegateHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            }));
        using var httpClient = new HttpClient(handler);
        var service = new ModelDownloadService(httpClient);

        await service.DownloadModelAsync(
            "https://models.test/test.gguf",
            tempDir.Path,
            fileName,
            payload.Length,
            "Test Model",
            path => ModelDownloadService.CheckSha256(path, expectedSha),
            progress: null,
            TestContext.Current.CancellationToken);

        Assert.True(File.Exists(targetPath));
        Assert.Equal(payload, File.ReadAllBytes(targetPath));
        Assert.False(File.Exists($"{targetPath}.download"));
    }

    [Fact]
    public async Task DownloadModelAsync_DeletesTempFileAndDoesNotInstallWhenIntegrityFails()
    {
        using var tempDir = new TempDirectoryScope("IronworksTranslator.DownloadTests");
        var payload = Encoding.UTF8.GetBytes("corrupted-model-bytes");
        var fileName = "test.gguf";
        var targetPath = tempDir.FilePath(fileName);

        using var handler = new DelegateHttpMessageHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(payload),
            }));
        using var httpClient = new HttpClient(handler);
        var service = new ModelDownloadService(httpClient);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.DownloadModelAsync(
                "https://models.test/test.gguf",
                tempDir.Path,
                fileName,
                payload.Length,
                "Test Model",
                _ => false,
                progress: null,
                TestContext.Current.CancellationToken));

        Assert.False(File.Exists(targetPath));
        Assert.False(File.Exists($"{targetPath}.download"));
    }
}

using IronworksTranslator.Services;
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
        var tempDir = CreateTempDirectory();
        var payload = Encoding.UTF8.GetBytes("verified-model-bytes");
        var expectedSha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var fileName = "test.gguf";
        var targetPath = Path.Combine(tempDir, fileName);

        try
        {
            using var handler = new DelegateHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payload),
                }));
            using var httpClient = new HttpClient(handler);
            var service = new ModelDownloadService(httpClient);

            await service.DownloadModelAsync(
                "https://models.test/test.gguf",
                tempDir,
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
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task DownloadModelAsync_DeletesTempFileAndDoesNotInstallWhenIntegrityFails()
    {
        var tempDir = CreateTempDirectory();
        var payload = Encoding.UTF8.GetBytes("corrupted-model-bytes");
        var fileName = "test.gguf";
        var targetPath = Path.Combine(tempDir, fileName);

        try
        {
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
                    tempDir,
                    fileName,
                    payload.Length,
                    "Test Model",
                    _ => false,
                    progress: null,
                    TestContext.Current.CancellationToken));

            Assert.False(File.Exists(targetPath));
            Assert.False(File.Exists($"{targetPath}.download"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var directory = Path.Combine(
            Path.GetTempPath(),
            $"IronworksTranslator.DownloadTests.{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed class DelegateHttpMessageHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            return handler(request, cancellationToken);
        }
    }
}

using IronworksTranslator.Models.Translator;
using Serilog;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;

namespace IronworksTranslator.Services
{
    public enum ModelDownloadStage
    {
        Preparing,
        Downloading,
        Verifying,
        Completed,
    }

    public sealed record ModelDownloadProgress(
        ModelDownloadStage Stage,
        int OverallPercent,
        double DownloadPercent,
        string? DisplayName,
        long DownloadedBytes,
        long? TotalBytes);

    public sealed class ModelDownloadService
    {
        internal static readonly TimeSpan DownloadStallTimeout = TimeSpan.FromSeconds(60);

        private static readonly Lazy<HttpClient> SharedHttpClient = new(
            CreateHttpClient,
            LazyThreadSafetyMode.ExecutionAndPublication);

        private readonly HttpClient _httpClient;

        public ModelDownloadService()
            : this(SharedHttpClient.Value)
        {
        }

        internal ModelDownloadService(HttpClient httpClient)
        {
            _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        }

        public async Task PrepareMiLMMTModelAsync(
            MiLMMTModelProfile profile,
            IProgress<ModelDownloadProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(profile);

            progress?.Report(new ModelDownloadProgress(
                ModelDownloadStage.Preparing,
                OverallPercent: 30,
                DownloadPercent: 0,
                DisplayName: profile.DisplayName,
                DownloadedBytes: 0,
                TotalBytes: profile.FileSize));

            var alreadyValid = await Task.Run(
                () => IsMiLMMTModelExists(profile),
                cancellationToken).ConfigureAwait(false);
            if (alreadyValid)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new ModelDownloadProgress(
                    ModelDownloadStage.Completed,
                    OverallPercent: 100,
                    DownloadPercent: 100,
                    DisplayName: profile.DisplayName,
                    DownloadedBytes: profile.FileSize,
                    TotalBytes: profile.FileSize));
                return;
            }

            await DownloadModelAsync(
                profile.DownloadUrl,
                profile.DirectoryPath,
                profile.FileName,
                profile.FileSize,
                profile.DisplayName,
                downloadedPath => CheckMiLMMTModelFile(profile, downloadedPath),
                progress,
                cancellationToken).ConfigureAwait(false);

            progress?.Report(new ModelDownloadProgress(
                ModelDownloadStage.Completed,
                OverallPercent: 100,
                DownloadPercent: 100,
                DisplayName: profile.DisplayName,
                DownloadedBytes: profile.FileSize,
                TotalBytes: profile.FileSize));
        }

        internal async Task DownloadModelAsync(
            string url,
            string modelDirectory,
            string fileName,
            long? expectedBytes,
            string? displayName,
            Func<string, bool> verifyDownloadedFile,
            IProgress<ModelDownloadProgress>? progress,
            CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(modelDirectory);

            var modelPath = Path.Combine(modelDirectory, fileName);
            var tempPath = $"{modelPath}.download";
            var downloadDisplayName = displayName ?? fileName;

            TryDeleteFile(tempPath);

            progress?.Report(new ModelDownloadProgress(
                ModelDownloadStage.Downloading,
                OverallPercent: 30,
                DownloadPercent: 0,
                DisplayName: downloadDisplayName,
                DownloadedBytes: 0,
                TotalBytes: expectedBytes));

            try
            {
                HttpResponseMessage response;
                using (var headersTimeout = CreateStallTimeout(cancellationToken))
                {
                    response = await _httpClient
                        .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, headersTimeout.Token)
                        .ConfigureAwait(false);
                }

                using var responseScope = response;
                response.EnsureSuccessStatusCode();

                var totalBytes = response.Content.Headers.ContentLength ?? expectedBytes;
                long downloadedBytes = 0;

                await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
                await using (var destination = File.Create(tempPath))
                {
                    var buffer = new byte[1024 * 1024];
                    var progressUpdateTimer = Stopwatch.StartNew();
                    int bytesRead;

                    while ((bytesRead = await ReadWithStallTimeoutAsync(source, buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                        downloadedBytes += bytesRead;

                        if (progressUpdateTimer.ElapsedMilliseconds < 100)
                        {
                            continue;
                        }

                        progressUpdateTimer.Restart();
                        var percent = totalBytes is > 0
                            ? Math.Min(100, downloadedBytes * 100d / totalBytes.Value)
                            : 0;
                        progress?.Report(new ModelDownloadProgress(
                            ModelDownloadStage.Downloading,
                            OverallPercent: 30 + (int)(percent * 0.6),
                            DownloadPercent: percent,
                            DisplayName: downloadDisplayName,
                            DownloadedBytes: downloadedBytes,
                            TotalBytes: totalBytes));
                    }
                }

                progress?.Report(new ModelDownloadProgress(
                    ModelDownloadStage.Verifying,
                    OverallPercent: 90,
                    DownloadPercent: 100,
                    DisplayName: downloadDisplayName,
                    DownloadedBytes: downloadedBytes,
                    TotalBytes: totalBytes));

                // Verify while the file is still at the temporary path so only a verified file is ever installed.
                var verified = await Task.Run(() => verifyDownloadedFile(tempPath), cancellationToken).ConfigureAwait(false);
                if (!verified)
                {
                    throw new InvalidDataException($"Downloaded model failed the integrity check: {url}");
                }

                cancellationToken.ThrowIfCancellationRequested();

                File.Move(tempPath, modelPath, overwrite: true);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                TryDeleteFile(tempPath);
                throw new TimeoutException(
                    $"Model download delivered no data for {DownloadStallTimeout.TotalSeconds:0} seconds: {url}", ex);
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw;
            }
        }

        private static HttpClient CreateHttpClient()
        {
            var proxy = WebRequest.GetSystemWebProxy();
            proxy.Credentials = CredentialCache.DefaultCredentials;

            var handler = new SocketsHttpHandler
            {
                Proxy = proxy,
                UseProxy = true,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            };

            var client = new HttpClient(handler, disposeHandler: true)
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("IronworksTranslator/1.0");
            return client;
        }

        private static CancellationTokenSource CreateStallTimeout(CancellationToken cancellationToken)
        {
            var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(DownloadStallTimeout);
            return timeout;
        }

        private static async Task<int> ReadWithStallTimeoutAsync(
            Stream source,
            byte[] buffer,
            CancellationToken cancellationToken)
        {
            using var readTimeout = CreateStallTimeout(cancellationToken);
            return await source.ReadAsync(buffer.AsMemory(), readTimeout.Token).ConfigureAwait(false);
        }

        internal static bool IsMiLMMTModelExists(MiLMMTModelProfile profile)
        {
            return File.Exists(profile.FilePath) && CheckMiLMMTModelFile(profile, profile.FilePath);
        }

        internal static bool CheckMiLMMTModelFile(MiLMMTModelProfile profile, string filePath)
        {
            var fileInfo = new FileInfo(filePath);
            if (!fileInfo.Exists || fileInfo.Length != profile.FileSize)
            {
                Log.Warning(
                    "MiLMMT model size mismatch. Expected: {ExpectedSize}, Actual: {ActualSize}",
                    profile.FileSize,
                    fileInfo.Exists ? fileInfo.Length : -1);
                return false;
            }

            return CheckSha256(filePath, profile.Sha256);
        }

        internal static bool CheckSha256(string filePath, string expectedHash)
        {
            using var sha256 = SHA256.Create();
            using var stream = File.OpenRead(filePath);
            var hashBytes = sha256.ComputeHash(stream);
            var hashStr = Convert.ToHexString(hashBytes).ToLowerInvariant();
            return string.Equals(hashStr, expectedHash, StringComparison.OrdinalIgnoreCase);
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to delete file {Path}", path);
            }
        }
    }
}

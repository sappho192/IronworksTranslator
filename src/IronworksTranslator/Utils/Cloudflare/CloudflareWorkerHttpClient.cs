using System.Net.Http;
using System.Text.RegularExpressions;

namespace IronworksTranslator.Utils.Cloudflare
{
    public partial class CloudflareWorkerHttpClient
    {
        private readonly HttpClient _httpClient;

        public CloudflareWorkerHttpClient(HttpClient httpClient)
        {
            _httpClient = httpClient;
        }

        public async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken = default)
        {
            var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode && IsCloudflareWorkerError(response))
            {
                var htmlContent = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (TryParseWorkerError(htmlContent, out var errorCode, out var errorMessage))
                {
                    response.Dispose();
                    throw new CloudflareWorkerException(errorCode, errorMessage);
                }
            }

            return response;
        }

        private static bool IsCloudflareWorkerError(HttpResponseMessage response)
        {
            return response.Headers.Contains("CF-RAY")
                && string.Equals(
                    response.Content?.Headers?.ContentType?.MediaType,
                    "text/html",
                    StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryParseWorkerError(string htmlContent, out int errorCode, out string errorMessage)
        {
            errorCode = 0;
            errorMessage = string.Empty;

            if (string.IsNullOrEmpty(htmlContent))
            {
                return false;
            }

            try
            {
                var errorCodeMatch = WorkerErrorCodeRegex().Match(htmlContent);
                if (!errorCodeMatch.Success || !int.TryParse(errorCodeMatch.Groups[1].Value, out errorCode))
                {
                    return false;
                }

                var errorMessageMatch = WorkerErrorMessageRegex().Match(htmlContent);
                if (!errorMessageMatch.Success)
                {
                    return false;
                }

                errorMessage = errorMessageMatch.Groups[1].Value.Trim();
                return true;
            }
            catch (RegexMatchTimeoutException)
            {
                return false;
            }
        }

        [GeneratedRegex(@"<title>Error (\d+)</title>", RegexOptions.None, matchTimeoutMilliseconds: 500)]
        private static partial Regex WorkerErrorCodeRegex();

        [GeneratedRegex(@"<p class=""error-message"">(.*?)</p>", RegexOptions.Singleline, matchTimeoutMilliseconds: 500)]
        private static partial Regex WorkerErrorMessageRegex();
    }
}

using Microsoft.Extensions.Options;
using Mochi.Protocol.Backend;
using System.ClientModel;
using System.Net.Http.Headers;
using System.Net.Http.Json;

namespace Mochi.Backend.Services.Tools.Builtins.Web
{
    internal sealed class WebToolClient : IDisposable
    {
        private readonly HttpClient _http = new();
        private readonly string _apiKey;
        private readonly Uri _deepSeekBaseUrl;

        public WebToolClient(IOptions<BackendConfig> options,
            ApiKeyCredential credential)
        {
            credential.Deconstruct(out _apiKey);
            var baseUrl = options.Value.DeepSeekEndpointBaseURL.TrimEnd('/');
            if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                baseUrl = baseUrl[..^3];
            }
            _deepSeekBaseUrl = new(baseUrl + "/");
        }

        public Task<string> FetchWithDeepSeekAsync(string url,
            CancellationToken cancellationToken)
        {
            return PostToDeepSeekAsync(
                "fetch", "Fetch", new { url }, cancellationToken);
        }

        public Task<string> SearchWithDeepSeekAsync(string query,
            CancellationToken cancellationToken)
        {
            return PostToDeepSeekAsync(
                "search", "Search", new { query }, cancellationToken);
        }

        public async Task<string> FetchDirectAsync(string url,
            CancellationToken cancellationToken)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new ArgumentException(
                    $"'{url}' is not an absolute HTTP or HTTPS URL.", nameof(url));
            }
            using var response = await _http.GetAsync(uri,
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsStringAsync(cancellationToken);
        }

        private async Task<string> PostToDeepSeekAsync(string resource,
            string operation, object payload, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post,
                new Uri(_deepSeekBaseUrl, $"v1/tools/{resource}"))
            {
                Content = JsonContent.Create(payload)
            };
            request.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _apiKey);
            using var response = await _http.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var detail = string.IsNullOrWhiteSpace(body)
                    ? response.ReasonPhrase
                    : body;
                throw new HttpRequestException(
                    $"DeepSeek {operation} API returned HTTP " +
                    $"{(int)response.StatusCode}: {detail}",
                    null, response.StatusCode);
            }
            return body;
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }
}

using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using AIRoom.Core;
using AIRoom.Packaging;

namespace AIRoom.Unity
{
    /// <summary>
    /// Read-only client for the loopback Host. The player polls GET /state and reports visibility
    /// through POST /observer; it never writes world state.
    ///
    /// Uses HttpClient with proxy bypass explicitly disabled: a system-wide proxy that does not
    /// honour NO_PROXY would otherwise turn 127.0.0.1 requests into 502s.
    /// </summary>
    public sealed class HostClient
    {
        private static readonly HttpClient Http = CreateHttpClient();

        private readonly string _baseUrl;
        private readonly IJsonCodec _json;
        private readonly string _token;
        private readonly string _tokenError;

        public HostClient(string baseUrl, string tokenFile, IJsonCodec json)
        {
            _baseUrl = (baseUrl ?? string.Empty).TrimEnd('/');
            _json = json ?? throw new ArgumentNullException(nameof(json));
            try
            {
                if (string.IsNullOrEmpty(tokenFile) || !File.Exists(tokenFile))
                {
                    _tokenError = PlayerText.F("player.host.tokenMissing", ("path", tokenFile));
                    LastError = _tokenError;
                    return;
                }
                _token = File.ReadAllText(tokenFile, Encoding.UTF8).Trim();
                if (_token.Length == 0) _tokenError = PlayerText.T("player.host.tokenEmpty");
                LastError = _tokenError;
            }
            catch (Exception ex)
            {
                _tokenError = PlayerText.F("player.host.tokenUnreadable", ("message", ex.Message));
                LastError = _tokenError;
            }
        }

        public string LastError { get; private set; }

        public bool IsConfigured
        {
            get { return _tokenError == null; }
        }

        public async Task<WorldSnapshot> FetchStateAsync()
        {
            if (_tokenError != null) throw new HostClientException(_tokenError);
            using (var request = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "/state"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                using (HttpResponseMessage response = await Http.SendAsync(request))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new HostClientException(Describe(response));
                    string text = await response.Content.ReadAsStringAsync();
                    try
                    {
                        return _json.Deserialize<WorldSnapshot>(text);
                    }
                    catch (Exception ex)
                    {
                        throw new HostClientException(PlayerText.F("player.host.badState", ("message", ex.Message)));
                    }
                }
            }
        }

        public async Task SetObserverAsync(bool present)
        {
            if (_tokenError != null) throw new HostClientException(_tokenError);
            using (var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/observer"))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                request.Content = new StringContent(
                    "{\"present\":" + (present ? "true" : "false") + "}",
                    Encoding.UTF8, "application/json");
                using (HttpResponseMessage response = await Http.SendAsync(request))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new HostClientException(Describe(response));
                }
            }
        }

        /// <summary>
        /// Best-effort presence update for shutdown paths where a coroutine cannot run. Never throws,
        /// never blocks for more than the short timeout.
        /// </summary>
        public void SetObserverBestEffort(bool present)
        {
            if (_tokenError != null) return;
            try
            {
                using (var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/observer"))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
                    request.Content = new StringContent(
                        "{\"present\":" + (present ? "true" : "false") + "}",
                        Encoding.UTF8, "application/json");
                    Http.SendAsync(request).Wait(600);
                }
            }
            catch (Exception)
            {
            }
        }

        private static HttpClient CreateHttpClient()
        {
            var handler = new HttpClientHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false
            };
            return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
        }

        private static string Describe(HttpResponseMessage response)
        {
            int code = (int)response.StatusCode;
            if (code == 401) return PlayerText.T("player.host.unauthorized");
            return PlayerText.F("player.host.httpFailed", ("code", code));
        }
    }

    public sealed class HostClientException : Exception
    {
        public HostClientException(string message) : base(message)
        {
        }
    }
}

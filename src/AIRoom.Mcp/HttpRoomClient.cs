using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AIRoom.Mcp
{
    /// <summary>Small HTTP client for the local Host API (host-api sections 2-4).</summary>
    public sealed class HttpRoomClient : IRoomApiClient, IDisposable
    {
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

        private readonly Uri _baseUri;
        private readonly Func<string> _tokenProvider;
        private readonly HttpClient _http;

        /// <param name="baseUri">Host base address, for example http://127.0.0.1:8765.</param>
        /// <param name="tokenProvider">Returns the bearer token, or null/empty when none is available yet.</param>
        public HttpRoomClient(Uri baseUri, Func<string> tokenProvider)
        {
            _baseUri = baseUri ?? throw new ArgumentNullException(nameof(baseUri));
            _tokenProvider = tokenProvider ?? (() => null);
            _http = new HttpClient { Timeout = RequestTimeout };
        }

        public async Task<RoomApiResponse> SendAsync(string path, string jsonBody, CancellationToken cancellationToken)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));

            string token;
            try
            {
                token = _tokenProvider();
            }
            catch (Exception)
            {
                token = null;
            }

            if (string.IsNullOrWhiteSpace(token))
            {
                throw new RoomApiUnavailableException("The Host token is not available.");
            }

            var uri = new Uri(_baseUri, path.StartsWith("/", StringComparison.Ordinal) ? path : "/" + path);
            using (var request = new HttpRequestMessage(HttpMethod.Post, uri))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
                request.Content = new StringContent(jsonBody ?? "{}", Encoding.UTF8, "application/json");

                try
                {
                    using (var response = await _http
                        .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                        .ConfigureAwait(false))
                    {
                        string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                        return new RoomApiResponse
                        {
                            Status = (int)response.StatusCode,
                            Body = body,
                        };
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new RoomApiUnavailableException("The Host did not answer in time.");
                }
                catch (HttpRequestException)
                {
                    throw new RoomApiUnavailableException("The Host is not reachable.");
                }
                catch (IOException)
                {
                    throw new RoomApiUnavailableException("The Host is not reachable.");
                }
            }
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }
}

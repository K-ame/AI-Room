using System;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AIRoom.Agent
{
    /// <summary>The three room tools, as seen by the wake loop. Tests provide a fake.</summary>
    public interface IRoomApi
    {
        Task<JsonObject> ObserveAsync(CancellationToken cancellationToken);
        Task<JsonObject> PlanAsync(JsonObject request, CancellationToken cancellationToken);
        Task<JsonObject> LogAsync(string text, CancellationToken cancellationToken);
    }

    public sealed class RoomUnavailableException : Exception
    {
        public RoomUnavailableException(string message) : base(message)
        {
        }
    }

    public sealed class RoomHttpException : Exception
    {
        public int Status { get; }
        public string Body { get; }

        public RoomHttpException(int status, string body)
            : base("the room returned HTTP " + status + ": " + AgentJson.Short(body))
        {
            Status = status;
            Body = body;
        }
    }

    /// <summary>Small HTTP client for the local Host API (docs/spec/host-api.md).</summary>
    public sealed class RoomClient : IRoomApi, IDisposable
    {
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

        private readonly Uri _baseUri;
        private readonly Func<string> _tokenProvider;
        private readonly HttpClient _http;

        public RoomClient(Uri baseUri, Func<string> tokenProvider)
        {
            _baseUri = baseUri ?? throw new ArgumentNullException(nameof(baseUri));
            _tokenProvider = tokenProvider ?? (() => null);
            // The Host is loopback-only; a system proxy must never get between us.
            _http = new HttpClient(new HttpClientHandler { UseProxy = false })
            {
                Timeout = RequestTimeout
            };
        }

        public Task<JsonObject> ObserveAsync(CancellationToken cancellationToken)
        {
            return PostAsync("/observe", new JsonObject(), cancellationToken);
        }

        public Task<JsonObject> PlanAsync(JsonObject request, CancellationToken cancellationToken)
        {
            return PostAsync("/plan", request ?? new JsonObject(), cancellationToken);
        }

        public Task<JsonObject> LogAsync(string text, CancellationToken cancellationToken)
        {
            return PostAsync("/log", new JsonObject { ["text"] = text ?? "" }, cancellationToken);
        }

        private async Task<JsonObject> PostAsync(string path, JsonObject body, CancellationToken cancellationToken)
        {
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
                throw new RoomUnavailableException("the Host token is not available; start airoom-host first");
            }

            var uri = new Uri(_baseUri, path);
            using (var request = new HttpRequestMessage(HttpMethod.Post, uri))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
                request.Content = new StringContent(
                    body.ToJsonString(AgentJson.Compact), Encoding.UTF8, "application/json");

                HttpResponseMessage response;
                try
                {
                    response = await _http
                        .SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new RoomUnavailableException("the room did not answer in time");
                }
                catch (HttpRequestException)
                {
                    throw new RoomUnavailableException("the room is not reachable");
                }
                catch (IOException)
                {
                    throw new RoomUnavailableException("the room is not reachable");
                }

                using (response)
                {
                    string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    int status = (int)response.StatusCode;
                    if (status < 200 || status > 299)
                    {
                        throw new RoomHttpException(status, text);
                    }
                    return AgentJson.ParseObject(text, path + " response");
                }
            }
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }
}

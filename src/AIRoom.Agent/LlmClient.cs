using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AIRoom.Agent
{
    /// <summary>One OpenAI-compatible chat completion. Tests provide a fake.</summary>
    public interface ILlmApi
    {
        Task<LlmResponse> ChatAsync(JsonArray messages, JsonArray tools, CancellationToken cancellationToken);
    }

    public sealed class LlmResponse
    {
        public JsonObject Message { get; set; }
        public JsonArray ToolCalls { get; set; }
        public string Content { get; set; }
        public string FinishReason { get; set; }
        public long PromptTokens { get; set; }
        public long CompletionTokens { get; set; }
        public long TotalTokens { get; set; }
        public string RawBody { get; set; }
    }

    /// <summary>The model endpoint rejected the API key. Retrying will not help.</summary>
    public sealed class LlmAuthException : Exception
    {
        public LlmAuthException(string message) : base(message)
        {
        }
    }

    /// <summary>A non-auth HTTP error from the model endpoint.</summary>
    public sealed class LlmRequestException : Exception
    {
        public int Status { get; }
        public string Body { get; }

        public LlmRequestException(int status, string body)
            : base("the model endpoint returned HTTP " + status + ": " + AgentJson.Short(body))
        {
            Status = status;
            Body = body;
        }
    }

    /// <summary>The model endpoint could not be reached or timed out.</summary>
    public sealed class LlmUnavailableException : Exception
    {
        public LlmUnavailableException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// Minimal client for the OpenAI Chat Completions shape, which DeepSeek and many
    /// local servers also speak. No SDK, no provider-specific fields.
    /// </summary>
    public sealed class LlmClient : ILlmApi, IDisposable
    {
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(3);

        private readonly HttpClient _http;
        private readonly string _endpoint;
        private readonly string _apiKey;
        private readonly string _model;
        private readonly double _temperature;

        public LlmClient(string baseUrl, string apiKey, string model, double temperature)
        {
            _endpoint = NormalizeEndpoint(baseUrl);
            _apiKey = apiKey == null ? null : apiKey.Trim();
            _model = string.IsNullOrWhiteSpace(model) ? "deepseek-chat" : model.Trim();
            _temperature = temperature;
            _http = new HttpClient { Timeout = RequestTimeout };
        }

        public async Task<LlmResponse> ChatAsync(JsonArray messages, JsonArray tools, CancellationToken cancellationToken)
        {
            var body = new JsonObject
            {
                ["model"] = _model,
                ["messages"] = messages == null ? new JsonArray() : messages.DeepClone(),
                ["tools"] = tools == null ? new JsonArray() : tools.DeepClone(),
                ["tool_choice"] = "auto",
                ["temperature"] = _temperature
            };

            using (var request = new HttpRequestMessage(HttpMethod.Post, _endpoint))
            {
                if (!string.IsNullOrEmpty(_apiKey))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
                }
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
                    throw new LlmUnavailableException("the model endpoint did not answer in time");
                }
                catch (HttpRequestException)
                {
                    throw new LlmUnavailableException("the model endpoint is not reachable");
                }

                using (response)
                {
                    string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    int status = (int)response.StatusCode;
                    if (status == 401 || status == 403)
                    {
                        throw new LlmAuthException(
                            "the model endpoint rejected the API key (HTTP " + status + "): " + AgentJson.Short(text));
                    }
                    if (status < 200 || status > 299)
                    {
                        throw new LlmRequestException(status, text);
                    }
                    return Parse(text);
                }
            }
        }

        private static LlmResponse Parse(string text)
        {
            var root = AgentJson.ParseObject(text, "model response");
            var choices = root["choices"] as JsonArray;
            if (choices == null || choices.Count == 0)
            {
                throw new LlmRequestException(200, "the model response has no choices: " + AgentJson.Short(text));
            }

            var choice = choices[0] as JsonObject;
            var message = choice == null ? null : choice["message"] as JsonObject;
            if (message == null)
            {
                throw new LlmRequestException(200, "the model response has no message: " + AgentJson.Short(text));
            }

            var result = new LlmResponse
            {
                Message = message,
                ToolCalls = message["tool_calls"] as JsonArray,
                Content = AgentJson.String(message["content"]),
                FinishReason = AgentJson.String(choice["finish_reason"]),
                RawBody = text
            };

            var usage = root["usage"] as JsonObject;
            if (usage != null)
            {
                result.PromptTokens = AgentJson.Long(usage["prompt_tokens"]) ?? 0;
                result.CompletionTokens = AgentJson.Long(usage["completion_tokens"]) ?? 0;
                result.TotalTokens = AgentJson.Long(usage["total_tokens"])
                    ?? (result.PromptTokens + result.CompletionTokens);
            }
            return result;
        }

        private static string NormalizeEndpoint(string baseUrl)
        {
            string text = baseUrl == null ? "" : baseUrl.Trim().TrimEnd('/');
            if (text.Length == 0) throw new AgentException("the model base URL is empty");

            Uri uri;
            if (!Uri.TryCreate(text, UriKind.Absolute, out uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                throw new AgentException("the model base URL must be an absolute http(s) URL: " + baseUrl);
            }

            if (text.EndsWith("/chat/completions", StringComparison.Ordinal)) return text;
            return text + "/chat/completions";
        }

        public void Dispose()
        {
            _http.Dispose();
        }
    }
}

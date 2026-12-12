using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using AIRoom.Core;

namespace AIRoom.Host
{
    /// <summary>Local HTTP API (host-api sections 2-4). Binds loopback only.</summary>
    internal sealed class HostHttpServer : IDisposable
    {
        private const int MaxBodyBytes = 64 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly AirRoomHost _host;
        private int _port;
        private readonly string _token;
        private readonly TextWriter _output;
        private readonly HostLogger _log;
        private HttpListener _listener = new HttpListener();
        private Task _acceptTask;
        private volatile bool _stopping;

        public HostHttpServer(AirRoomHost host, int port, string token, TextWriter output, HostLogger log = null)
        {
            _host = host;
            _port = port;
            _token = token;
            _output = output;
            _log = log;
        }

        public int Port
        {
            get { return _port; }
        }

        public void Start()
        {
            if (_port == 0) BindEphemeral();
            else Bind(_port);
            _acceptTask = Task.Run((Func<Task>)AcceptLoop);
        }

        private void Bind(int port)
        {
            _listener.Prefixes.Clear();
            _listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
            // The managed HttpListener on Unix routes by Host prefix, so a client using
            // "localhost" would otherwise get a 404 before the request reaches Handle().
            _listener.Prefixes.Add("http://localhost:" + port + "/");
            _listener.Start();
        }

        // HttpListener cannot bind port 0 (http.sys needs a concrete port), so ask the OS for a free
        // one first. The port can be taken between probe and bind, so retry a few times.
        private void BindEphemeral()
        {
            HttpListenerException last = null;
            for (int attempt = 0; attempt < 5; attempt++)
            {
                _port = FindFreePort();
                try
                {
                    Bind(_port);
                    return;
                }
                catch (HttpListenerException ex)
                {
                    last = ex;
                    _port = 0;
                    try { _listener.Close(); } catch (Exception) { }
                    _listener = new HttpListener();
                }
            }
            throw last ?? new HttpListenerException();
        }

        private static int FindFreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            try { return ((IPEndPoint)probe.LocalEndpoint).Port; }
            finally { probe.Stop(); }
        }

        private async Task AcceptLoop()
        {
            while (!_stopping)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch (HttpListenerException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (InvalidOperationException) { break; }
                _ = Task.Run(() => Process(context));
            }
        }

        private void Process(HttpListenerContext context)
        {
            try
            {
                Handle(context);
            }
            catch (JsonException)
            {
                TryRespond(context, 400, Error("bad_request", "request body is not valid JSON"));
            }
            catch (StudioUnavailableException)
            {
                TryRespond(context, 503, Error("studio_unavailable", "studio suspended, check storage and restart"));
            }
            catch (Exception ex)
            {
                _output.WriteLine("airoom-host: request failed: " + ex.GetType().Name);
                TryRespond(context, 500, Error("internal", "internal error"));
            }
            finally
            {
                // Method, path and status only: headers and bodies never reach the log (R-OPS-3).
                try
                {
                    var path = context.Request.Url == null ? "/" : context.Request.Url.AbsolutePath;
                    _log?.Debug(context.Request.HttpMethod + " " + path + " -> " + context.Response.StatusCode);
                }
                catch (Exception) { }
                try { context.Response.Close(); } catch (Exception) { }
            }
        }

        private void Handle(HttpListenerContext context)
        {
            var request = context.Request;

            if (!HostAllowed(request))
            {
                Respond(context, 403, Error("forbidden_host", "Host header is not allowed"));
                return;
            }

            var path = request.Url == null ? "/" : request.Url.AbsolutePath;
            var allowed = AllowedMethods(path);
            if (allowed == null)
            {
                Respond(context, 404, Error("not_found", "unknown endpoint"));
                return;
            }
            if (!MethodAllowed(request.HttpMethod, allowed))
            {
                Respond(context, 405, Error("method_not_allowed", "method is not allowed for this endpoint"), allowed);
                return;
            }
            if (!string.Equals(path, "/health", StringComparison.Ordinal) && !Authorized(request))
            {
                Respond(context, 401, Error("unauthorized", "missing or invalid token"));
                return;
            }

            byte[] body = new byte[0];
            if (string.Equals(request.HttpMethod, "POST", StringComparison.OrdinalIgnoreCase))
            {
                int status;
                string code;
                if (!TryReadBody(request, out body, out status, out code))
                {
                    Respond(context, status, Error(code, code));
                    return;
                }
            }

            switch (path)
            {
                case "/studio/v1/observe":
                    ValidateJson(body);
                    Respond(context, 200, JsonSerializer.Serialize(_host.Studio.Observe(), AirJson.Compact));
                    return;

                case "/studio/v1/decide":
                    var studioRequest = JsonSerializer.Deserialize<StudioRequest>(body, StudioSession.Strict);
                    if (studioRequest == null)
                    {
                        Respond(context, 400, Error("bad_request", "studio request is required"));
                        return;
                    }
                    Respond(context, 200, JsonSerializer.Serialize(_host.Studio.Decide(studioRequest), AirJson.Compact));
                    return;

                case "/health":
                    Respond(context, 200, JsonSerializer.Serialize(
                        new { ok = true, version = AirRoomHost.Version }, AirJson.Compact));
                    return;

                case "/observe":
                    ValidateJson(body);
                    Respond(context, 200, JsonSerializer.Serialize(_host.World.Observe(), AirJson.Compact));
                    return;

                case "/plan":
                    var planRequest = body.Length == 0
                        ? new PlanRequest()
                        : JsonSerializer.Deserialize<PlanRequest>(body, AirJson.Compact);
                    if (planRequest == null)
                    {
                        Respond(context, 400, Error("bad_request", "request body is not valid JSON"));
                        return;
                    }
                    var planResult = _host.World.Plan(planRequest);
                    if (planResult.Accepted)
                    {
                        _host.SaveState();
                        _host.NotifyPlanAccepted();
                    }
                    Respond(context, 200, JsonSerializer.Serialize(planResult, AirJson.Compact));
                    return;

                case "/log":
                    var logRequest = body.Length == 0
                        ? null
                        : JsonSerializer.Deserialize<LogRequest>(body, AirJson.Compact);
                    if (logRequest == null || logRequest.Text == null)
                    {
                        Respond(context, 400, Error("bad_request", "text is required"));
                        return;
                    }
                    _host.World.Log(logRequest.Text);
                    Respond(context, 200, JsonSerializer.Serialize(new { ok = true }, AirJson.Compact));
                    return;

                case "/observer":
                    var observerRequest = body.Length == 0
                        ? null
                        : JsonSerializer.Deserialize<ObserverRequest>(body, AirJson.Compact);
                    if (observerRequest == null || !observerRequest.Present.HasValue)
                    {
                        Respond(context, 400, Error("bad_request", "present is required"));
                        return;
                    }
                    _host.World.SetObserverPresent(observerRequest.Present.Value);
                    Respond(context, 200, JsonSerializer.Serialize(new { ok = true }, AirJson.Compact));
                    return;

                case "/events":
                    var events = _host.ConsumesEvents
                        ? new System.Collections.Generic.List<WorldEvent>()
                        : _host.World.DrainEvents();
                    Respond(context, 200, JsonSerializer.Serialize(new { events = events }, AirJson.Compact));
                    return;

                case "/state":
                    Respond(context, 200, JsonSerializer.Serialize(_host.World.ExportSnapshot(), AirJson.Indented));
                    return;

                case "/shutdown":
                    // The desktop shell uses this to stop a playback Host without a hard kill, so the
                    // world snapshot is saved and the lock is released before the process exits.
                    // Close the response first: the main thread may tear the listener down before
                    // this worker reaches the finally block, and a truncated reply would make the
                    // caller fall back to a hard kill.
                    Respond(context, 200, JsonSerializer.Serialize(new { ok = true }, AirJson.Compact));
                    try { context.Response.Close(); } catch (Exception) { }
                    _host.RequestShutdown();
                    return;
            }
        }

        private static void ValidateJson(byte[] body)
        {
            if (body.Length == 0) return;
            using (JsonDocument.Parse(body)) { }
        }

        private bool HostAllowed(HttpListenerRequest request)
        {
            var host = request.Headers["Host"];
            if (host == null) return false;
            var address = "127.0.0.1:" + _port;
            var localhost = "localhost:" + _port;
            return host.Equals(address, StringComparison.OrdinalIgnoreCase)
                || host.Equals(localhost, StringComparison.OrdinalIgnoreCase);
        }

        private bool Authorized(HttpListenerRequest request)
        {
            var header = request.Headers["Authorization"];
            const string prefix = "Bearer ";
            if (header == null || !header.StartsWith(prefix, StringComparison.Ordinal)) return false;
            var provided = header.Substring(prefix.Length);
            if (provided.Length != _token.Length) return false;
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(provided), Encoding.UTF8.GetBytes(_token));
        }

        private string AllowedMethods(string path)
        {
            if (_host.Studio != null && path != "/health" && path != "/shutdown")
                return path == "/studio/v1/observe" || path == "/studio/v1/decide" ? "POST" : null;
            switch (path)
            {
                case "/health": return "GET";
                case "/observe": return "POST";
                case "/plan": return "POST";
                case "/log": return "POST";
                case "/observer": return "POST";
                case "/events": return "GET";
                case "/state": return "GET";
                case "/shutdown": return "POST";
                default: return null;
            }
        }

        private static bool MethodAllowed(string method, string allowed)
        {
            return string.Equals(method, allowed, StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryReadBody(HttpListenerRequest request, out byte[] body, out int status, out string code)
        {
            body = new byte[0];
            status = 0;
            code = null;

            if (!request.HasEntityBody) return true;

            long length = request.ContentLength64;
            if (length > MaxBodyBytes)
            {
                Drain(request.InputStream, 1024 * 1024);
                status = 413;
                code = "payload_too_large";
                return false;
            }

            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[8192];
                int read;
                while ((read = request.InputStream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (buffer.Length + read > MaxBodyBytes)
                    {
                        Drain(request.InputStream, 1024 * 1024);
                        status = 413;
                        code = "payload_too_large";
                        return false;
                    }
                    buffer.Write(chunk, 0, read);
                }
                body = buffer.ToArray();
            }

            if (body.Length > 0)
            {
                var type = request.ContentType;
                var mediaType = type == null ? null : type.Split(';')[0].Trim();
                if (!string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase))
                {
                    status = 415;
                    code = "unsupported_media_type";
                    return false;
                }
            }
            return true;
        }

        private static void Drain(Stream stream, int cap)
        {
            try
            {
                var buffer = new byte[8192];
                int total = 0;
                int read;
                while (total < cap && (read = stream.Read(buffer, 0, buffer.Length)) > 0) total += read;
            }
            catch (Exception) { }
        }

        private static string Error(string code, string message)
        {
            return JsonSerializer.Serialize(new { error = new { code = code, message = message } }, AirJson.Compact);
        }

        private static void Respond(HttpListenerContext context, int status, string json, string allow = null)
        {
            var bytes = Utf8.GetBytes(json);
            var response = context.Response;
            response.StatusCode = status;
            response.ContentType = "application/json; charset=utf-8";
            if (allow != null) response.AddHeader("Allow", allow);
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
        }

        private static void TryRespond(HttpListenerContext context, int status, string json)
        {
            try { Respond(context, status, json); }
            catch (Exception) { }
        }

        public void Dispose()
        {
            _stopping = true;
            try { _listener.Stop(); } catch (Exception) { }
            try { _listener.Close(); } catch (Exception) { }
            try { if (_acceptTask != null) _acceptTask.Wait(2000); } catch (Exception) { }
        }

        private sealed class ObserverRequest
        {
            public bool? Present { get; set; }
        }
    }
}

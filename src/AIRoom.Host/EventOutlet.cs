using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AIRoom.Core;

namespace AIRoom.Host
{
    /// <summary>
    /// Optional event outlet (host-api section 6). Delivery runs on a background worker so the
    /// tick thread is never blocked. Event content only ever travels as JSON, never as part of a
    /// command line (R-SEC-7).
    /// </summary>
    internal sealed class EventOutlet : IDisposable
    {
        private readonly string _url;
        private readonly string _command;
        private readonly BlockingCollection<WorldEvent> _queue = new BlockingCollection<WorldEvent>();
        private readonly HttpClient _http;
        private readonly Task _worker;
        private readonly CancellationTokenSource _cts = new CancellationTokenSource();
        private volatile bool _disposed;

        public EventOutlet(string url, string command, TextWriter output)
        {
            _url = string.IsNullOrEmpty(url) ? null : url;
            _command = string.IsNullOrEmpty(command) ? null : command;

            if (_url != null)
            {
                var handler = new HttpClientHandler { UseProxy = false };
                _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            }

            _worker = Task.Run((Action)Worker);
        }

        public void Enqueue(WorldEvent ev)
        {
            if (ev == null || _disposed) return;
            try { _queue.Add(ev); }
            catch (InvalidOperationException) { /* shutting down */ }
        }

        /// <summary>Delivers one event synchronously. Exposed for the security contract test (H-SEC-02).</summary>
        internal void DeliverNow(WorldEvent ev)
        {
            DeliverOne(ev);
        }

        private void Worker()
        {
            foreach (var ev in _queue.GetConsumingEnumerable()) DeliverOne(ev);
        }

        private void DeliverOne(WorldEvent ev)
        {
            var json = JsonSerializer.Serialize(ev, AirJson.Compact);
            if (_url != null) DeliverHttp(json);
            else if (_command != null) DeliverCommand(json);
        }

        private void DeliverHttp(string json)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    using (var content = new StringContent(json, Encoding.UTF8, "application/json"))
                    using (var response = _http.PostAsync(_url, content, _cts.Token).GetAwaiter().GetResult())
                    {
                        var status = (int)response.StatusCode;
                        if (status >= 200 && status < 300) return;
                    }
                }
                catch (Exception)
                {
                    // try again; the last failure is dropped
                }
            }
        }

        private void DeliverCommand(string json)
        {
            CommandProcess.Run(_command, json, TimeSpan.FromSeconds(15));
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts.Cancel(); } catch (Exception) { }
            try { _queue.CompleteAdding(); } catch (Exception) { }
            try { _worker.Wait(6000); } catch (Exception) { }
            if (_http != null) _http.Dispose();
            _cts.Dispose();
            _queue.Dispose();
        }
    }
}

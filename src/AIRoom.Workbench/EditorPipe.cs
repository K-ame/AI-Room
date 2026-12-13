using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIRoom.Workbench;

/// <summary>One current-user endpoint per open project, with one serialized document owner.</summary>
public sealed class EditorPipe : IAsyncDisposable
{
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;
    private const int RequestLimit = 2 * 1024 * 1024;
    private const int ResponseLimit = 16 * 1024 * 1024;
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    private static string Name(string project)
    {
        string path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project));
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        return "airoom-editor-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32];
    }

    public EditorPipe(string project, Func<JsonObject, CancellationToken, Task<JsonObject>> handler,
        Action onClose = null)
    {
        var pipe = new NamedPipeServerStream(Name(project), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, Options);
        _loop = Serve(pipe, handler, onClose, _stop.Token);
    }

    private static async Task Serve(NamedPipeServerStream pipe,
        Func<JsonObject, CancellationToken, Task<JsonObject>> handler, Action onClose, CancellationToken stop)
    {
        using (pipe)
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    timeout.CancelAfter(TimeSpan.FromSeconds(5));
                    JsonObject request = null;
                    JsonObject response;
                    try
                    {
                        request = await Read(pipe, RequestLimit, timeout.Token).ConfigureAwait(false);
                        timeout.CancelAfter(TimeSpan.FromSeconds(60));
                        response = await handler(request, timeout.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && ex is not EndOfStreamException)
                    {
                        response = new JsonObject { ["ok"] = false, ["error"] = "editor_error", ["message"] = ex.Message };
                    }

                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    var bytes = Encode(response);
                    if (bytes.Length > ResponseLimit)
                        bytes = Encode(new JsonObject { ["ok"] = false, ["error"] = "response_too_large" });
                    await Write(pipe, bytes, timeout.Token).ConfigureAwait(false);
                    // A Windows disconnect discards unread bytes. Wait for the client's read before releasing.
                    await pipe.ReadExactlyAsync(new byte[1], timeout.Token).ConfigureAwait(false);
                    if (request?["action"]?.ToString() == "close" && response["ok"]?.GetValue<bool>() == true)
                        onClose?.Invoke();
                }
                catch (IOException) { /* client exited mid-request */ }
                catch (OperationCanceledException) { /* shutdown or peer timeout */ }
                finally
                {
                    if (pipe.IsConnected) pipe.Disconnect();
                }
            }
        }
    }

    public static async Task<JsonObject> SendAsync(string project, JsonObject request, CancellationToken ct,
        int connectTimeoutMs = 3000)
    {
        var data = Encode(request);
        if (data.Length > RequestLimit) throw new InvalidDataException("Editor requests must fit in 2 MiB.");
        using var client = new NamedPipeClientStream(".", Name(project), PipeDirection.InOut, Options,
            TokenImpersonationLevel.Identification);
        await client.ConnectAsync(connectTimeoutMs, ct).ConfigureAwait(false);
        await Write(client, data, ct).ConfigureAwait(false);
        var result = await Read(client, ResponseLimit, ct).ConfigureAwait(false);
        await client.WriteAsync(new byte[] { 1 }, ct).ConfigureAwait(false);
        return result;
    }

    private static byte[] Encode(JsonObject data) => JsonSerializer.SerializeToUtf8Bytes(data, LiveEditor.Json);

    private static async Task Write(Stream stream, byte[] data, CancellationToken ct)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, data.Length);
        await stream.WriteAsync(header, ct).ConfigureAwait(false);
        await stream.WriteAsync(data, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<JsonObject> Read(Stream stream, int limit, CancellationToken ct)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length < 2 || length > limit) throw new InvalidDataException("Invalid editor message size.");
        byte[] data = new byte[length];
        await stream.ReadExactlyAsync(data, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize<JsonObject>(data, LiveEditor.Json) ?? throw new JsonException("Empty request.");
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { await _loop.ConfigureAwait(false); }
        finally { _stop.Dispose(); }
    }
}

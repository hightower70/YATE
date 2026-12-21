using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace YATE.Automation.Mcp;

/// <summary>
/// Offers a <see cref="TvcTools"/> to programs on this computer over HTTP ("streamable HTTP" of the Model Context
/// Protocol). It listens on the loopback address only, and every request needs the token.
/// </summary>
public sealed class McpHttpServer : IAsyncDisposable
{
    public const string Path = "/mcp";

    private const int TokenBytes = 24;
    private const long MaxRequestLength = 4 * 1024 * 1024;
    private const int MaxSessions = 16;
    private const string SessionHeader = "Mcp-Session-Id";
    private static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(2);

    private sealed class Session(string id, StreamableHttpServerTransport transport)
    {
        public string Id => id;
        public StreamableHttpServerTransport Transport => transport;
        public CancellationTokenSource Cancellation { get; } = new();
        public long LastUsed { get; set; } = Environment.TickCount64;
    }

    private readonly HttpListener _listener = new();
    private readonly byte[] _token;
    private readonly TvcTools _tools;
    private readonly ToolCallLog _log;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, Session> _sessions = new();
    private readonly Task _accepting;

    /// <exception cref="InvalidOperationException">The port cannot be used.</exception>
    public McpHttpServer(int port, string token, TvcTools tools, ToolCallLog log)
    {
        if (token.Length == 0)
        {
            throw new ArgumentException("The server needs a token.");
        }

        _token = Encoding.UTF8.GetBytes(token);
        _tools = tools;
        _log = log;
        Url = $"http://127.0.0.1:{port}{Path}";
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Prefixes.Add($"http://localhost:{port}/");
        try
        {
            _listener.Start();
        }
        catch (HttpListenerException ex)
        {
            throw new InvalidOperationException($"Port {port} cannot be used: {ex.Message.TrimEnd('.')}. Choose another one.", ex);
        }

        _accepting = Task.Run(AcceptAsync);
    }

    public string Url { get; }

    /// <summary>A new random token, which can be used in a header as it is.</summary>
    public static string CreateToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(TokenBytes)).ToLowerInvariant();

    /// <summary>Ends all sessions and the calls that are running.</summary>
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        foreach (string id in _sessions.Keys)
        {
            Close(id);
        }

        _listener.Close();
        await _accepting;
    }

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                HttpListenerContext context = await _listener.GetContextAsync();
                _ = Task.Run(() => AnswerAsync(context));
            }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                if (!_listener.IsListening)
                {
                    return;
                }
            }
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        HttpListenerResponse response = context.Response;
        try
        {
            HttpStatusCode status = await HandleAsync(context.Request, response);
            if (status != HttpStatusCode.OK)
            {
                response.StatusCode = (int)status;
            }

            response.Close();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The client is gone or the server is stopping. No request may end the program.
            response.Abort();
        }
    }

    /// <returns>OK if the answer has been written.</returns>
    private async Task<HttpStatusCode> HandleAsync(HttpListenerRequest request, HttpListenerResponse response)
    {
        if (request.Url?.AbsolutePath != Path)
        {
            return HttpStatusCode.NotFound;
        }

        // A web page in the user's browser can reach this address too. Browsers always tell where a page comes from.
        if (request.Headers["Origin"] is { } origin && !(Uri.TryCreate(origin, UriKind.Absolute, out Uri? page) && page.IsLoopback))
        {
            return HttpStatusCode.Forbidden;
        }

        if (!HasToken(request))
        {
            response.AddHeader("WWW-Authenticate", "Bearer");
            return HttpStatusCode.Unauthorized;
        }

        Session? session = null;
        if (request.Headers[SessionHeader] is { } id)
        {
            if (!_sessions.TryGetValue(id, out session))
            {
                return HttpStatusCode.NotFound; // the client then begins a new session
            }

            session.LastUsed = Environment.TickCount64;
        }

        switch (request.HttpMethod)
        {
            case "POST":
                return await PostAsync(request, response, session);
            case "GET" when session is not null:
                await StreamAsync(response, session.Transport.HandleGetRequestAsync, session.Cancellation.Token);
                return HttpStatusCode.OK;
            case "DELETE" when session is not null:
                Close(session.Id);
                return HttpStatusCode.NoContent;
            default:
                return HttpStatusCode.MethodNotAllowed;
        }
    }

    private async Task<HttpStatusCode> PostAsync(HttpListenerRequest request, HttpListenerResponse response, Session? session)
    {
        JsonRpcMessage? message;
        try
        {
            message = await ReadMessageAsync(request);
        }
        catch (JsonException)
        {
            message = null;
        }

        if (message is null)
        {
            return HttpStatusCode.BadRequest;
        }

        if (session is not null)
        {
            return await PostAsync(message, response, session.Transport, session.Cancellation.Token);
        }

        if (message is JsonRpcRequest { Method: RequestMethods.Initialize })
        {
            session = Open();
            response.AddHeader(SessionHeader, session.Id);

            return await PostAsync(message, response, session.Transport, session.Cancellation.Token);
        }

        // Newer clients have no sessions: each request brings all that is needed.
        await using var transport = new StreamableHttpServerTransport { Stateless = true };
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        Task server = TvcMcpServer.RunAsync(transport, _tools, _log, ended.Token);
        try
        {
            return await PostAsync(message, response, transport, ended.Token);
        }
        finally
        {
            await ended.CancelAsync();
            await IgnoreCancellation(server);
        }
    }

    private async Task<HttpStatusCode> PostAsync(
        JsonRpcMessage message, HttpListenerResponse response, StreamableHttpServerTransport transport, CancellationToken cancellationToken)
    {
        if (message is not JsonRpcRequest call)
        {
            await transport.HandlePostRequestAsync(message, Stream.Null, cancellationToken);
            return HttpStatusCode.Accepted;
        }

        try
        {
            await StreamAsync(response, (stream, token) => transport.HandlePostRequestAsync(message, stream, token), cancellationToken);
        }
        catch when (!cancellationToken.IsCancellationRequested && !transport.Stateless)
        {
            // Not every client says that it gives up a call; some only close the connection. The machine must not run on.
            var cancel = new JsonRpcNotification
            {
                Method = NotificationMethods.CancelledNotification,
                Params = JsonSerializer.SerializeToNode(new CancelledNotificationParams { RequestId = call.Id }, McpJsonUtilities.DefaultOptions),
            };
            await transport.HandlePostRequestAsync(cancel, Stream.Null, cancellationToken);
            throw;
        }

        return HttpStatusCode.OK;
    }

    /// <summary>
    /// Sends events. A comment now and then keeps the client waiting during a long call, and shows when it has gone away.
    /// </summary>
    private async Task StreamAsync(HttpListenerResponse response, Func<Stream, CancellationToken, Task> write, CancellationToken cancellationToken)
    {
        response.ContentType = "text/event-stream";
        response.AddHeader("Cache-Control", "no-cache, no-store");
        response.SendChunked = true;
        await using var stream = new EventStream(response.OutputStream);
        await stream.WriteCommentAsync();
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stop.Token);
        Task writing = write(stream, ended.Token);
        while (await Task.WhenAny(writing, Task.Delay(KeepAliveInterval, ended.Token)) != writing && !ended.IsCancellationRequested)
        {
            try
            {
                await stream.WriteCommentAsync();
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                await ended.CancelAsync();
            }
        }

        await writing;
    }

    private Session Open()
    {
        while (_sessions.Count >= MaxSessions && _sessions.Values.MinBy(s => s.LastUsed) is { } oldest)
        {
            Close(oldest.Id);
        }

        string id = Guid.NewGuid().ToString("N");
        var session = new Session(id, new StreamableHttpServerTransport { SessionId = id });
        _sessions[id] = session;
        _ = IgnoreCancellation(TvcMcpServer.RunAsync(session.Transport, _tools, _log, session.Cancellation.Token));

        return session;
    }

    private void Close(string id)
    {
        if (_sessions.TryRemove(id, out Session? session))
        {
            session.Cancellation.Cancel();
            _ = session.Transport.DisposeAsync().AsTask();
        }
    }

    private static async Task IgnoreCancellation(Task server)
    {
        try
        {
            await server;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private bool HasToken(HttpListenerRequest request)
    {
        const string Scheme = "Bearer ";

        return request.Headers["Authorization"] is { } header && header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase) &&
               CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(header[Scheme.Length..].Trim()), _token);
    }

    private static async Task<JsonRpcMessage?> ReadMessageAsync(HttpListenerRequest request)
    {
        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int count;
        while ((count = await request.InputStream.ReadAsync(buffer)) > 0)
        {
            if (body.Length + count > MaxRequestLength)
            {
                return null;
            }

            body.Write(buffer, 0, count);
        }

        return JsonSerializer.Deserialize<JsonRpcMessage>(body.ToArray(), McpJsonUtilities.DefaultOptions);
    }

    /// <summary>Puts comments between two events, never into one.</summary>
    private sealed class EventStream(Stream inner) : Stream
    {
        private readonly SemaphoreSlim _lock = new(1);
        private bool _isBetweenEvents = true;
        private byte _lastByte;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public async Task WriteCommentAsync()
        {
            await _lock.WaitAsync();
            try
            {
                if (_isBetweenEvents)
                {
                    await inner.WriteAsync(":\n\n"u8.ToArray());
                    await inner.FlushAsync();
                }
            }
            finally
            {
                _lock.Release();
            }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.IsEmpty)
            {
                return;
            }

            await _lock.WaitAsync(cancellationToken);
            try
            {
                await inner.WriteAsync(buffer, cancellationToken);
                byte beforeLast = buffer.Length > 1 ? buffer.Span[^2] : _lastByte;
                _lastByte = buffer.Span[^1];
                _isBetweenEvents = _lastByte == '\n' && beforeLast == '\n';
            }
            finally
            {
                _lock.Release();
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

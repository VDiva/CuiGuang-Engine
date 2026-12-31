using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Channels;

namespace CuiGuang.Networking;

/// <summary>Each binary WebSocket message carries exactly one game packet, without a TCP length prefix.</summary>
public sealed class WebSocketTransport : INetworkTransport
{
    const string WebSocketGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
    const int MaxHeaderBytes = 16 * 1024;
    const int MaxHeaderLines = 64;

    readonly object gate = new();
    readonly Dictionary<ulong, Peer> peers = [];
    readonly List<Peer> frame = [];
    readonly TcpListener? listener;
    readonly CancellationTokenSource? serverCts;
    readonly CancellationToken serverToken;
    readonly Task? acceptTask;
    readonly X509Certificate2? certificate;
    readonly Func<string, bool>? validator;
    readonly int capacity, maxConnections;
    readonly string? path, origin;
    readonly bool localOnly;
    volatile string? lobbyPage;
    int activeConnections;
    int serverCtsRefs;
    ulong nextId;
    bool polling;
    volatile bool disposed;

    public bool IsServer => listener != null;
    public int Port { get; }
    public string? ListeningPath => path;

    /// <summary>Bind one HTTP/1.1 endpoint (plain ws:// or TLS wss:// with certificate). A blank allowedOrigin accepts only clients without an Origin header unless validator approves.</summary>
    public static WebSocketTransport Listen(int port = 31242, int capacity = 16, string bindAddress = "127.0.0.1",
        string path = "/game", string? allowedOrigin = null,
        X509Certificate2? certificate = null, Func<string, bool>? validator = null)
    {
        if (capacity is < 1 or > NetworkLimits.MaxPlayers) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (string.Equals(bindAddress, "localhost", StringComparison.OrdinalIgnoreCase)) bindAddress = "127.0.0.1";
        if (!IPAddress.TryParse(bindAddress, out var ip)) throw new ArgumentException("WebSocket 监听地址须填写本机 IP。");
        string? origin = null;
        if (!string.IsNullOrWhiteSpace(allowedOrigin))
        {
            if (!Uri.TryCreate(allowedOrigin, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
                url.UserInfo.Length != 0 || url.AbsolutePath != "/" || url.Query.Length != 0 || url.Fragment.Length != 0)
                throw new ArgumentException("网页来源须为单个 HTTP 或 HTTPS 来源，不含路径、账号或参数。");
            origin = url.GetLeftPart(UriPartial.Authority);
        }
        return new WebSocketTransport(new IPEndPoint(ip, port), capacity, CheckPath(path), origin, certificate, validator);
    }

    /// <summary>Supply a bare host plus port/path, or a complete ws:// or wss:// URL. TLS uses platform validation.</summary>
    public static WebSocketTransport Connect(string host, int port = 31242, string path = "/game", string? authToken = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (host.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(host, UriKind.Absolute, out var url) || url.Scheme is not ("ws" or "wss") ||
                url.UserInfo.Length != 0 || url.Fragment.Length != 0 || url.Port < 1 || host.Contains('\\'))
                throw new ArgumentException("WebSocket 地址须为 ws:// 或 wss://，不含用户名、密码或片段。");
            return new WebSocketTransport(url, authToken);
        }
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown) throw new ArgumentException("请填写主机名、IP 或完整 WebSocket 地址。");
        return new WebSocketTransport(new UriBuilder("ws", host, port, CheckPath(path)).Uri, authToken);
    }

    static string CheckPath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 256 || path[0] != '/' || path.Contains("//", StringComparison.Ordinal) ||
            path.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('/' or '-' or '_' or '.' or '~')) ||
            path.Split('/').Any(p => p is "." or ".."))
            throw new ArgumentException("WebSocket 路径须以 / 开头，只含英文、数字和 / - _ . ~。");
        return path;
    }

    WebSocketTransport(IPEndPoint endpoint, int capacity, string path, string? origin,
        X509Certificate2? certificate, Func<string, bool>? validator)
    {
        this.capacity = capacity;
        maxConnections = capacity + 8;
        this.path = path;
        this.origin = origin;
        this.certificate = certificate;
        this.validator = validator;
        localOnly = endpoint.Address.Equals(IPAddress.Loopback);
        listener = new TcpListener(endpoint);
        serverCts = new CancellationTokenSource();
        serverToken = serverCts.Token;
        serverCtsRefs = 1; // owned by Dispose()
        try
        {
            listener.Start(Math.Max(maxConnections, 16));
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Interlocked.Increment(ref serverCtsRefs);
            acceptTask = Task.Run(AcceptLoopAsync);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    WebSocketTransport(Uri endpoint, string? authToken)
    {
        Port = endpoint.Port;
        var peer = new Peer(0);
        peers.Add(0, peer);
        _ = peer.ConnectAsync(endpoint, authToken);
    }

    /// <summary>Opt in to a single in-memory demo page. Never serve a directory or listen publicly for this feature.</summary>
    public void ServeLocalLobby(string html)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(html);
        string scheme = certificate != null ? "https" : "http";
        if (!localOnly || path == "/" || origin != new Uri($"{scheme}://127.0.0.1:{Port}").GetLeftPart(UriPartial.Authority))
            throw new InvalidOperationException("网页示例要求监听 127.0.0.1 并允许本机同端口来源，联机路径不能为 /。");
        lobbyPage = html;
    }

    void ReleaseServerCts()
    {
        if (Interlocked.Decrement(ref serverCtsRefs) == 0) serverCts?.Dispose();
    }

    async Task AcceptLoopAsync()
    {
        try
        {
            while (!serverToken.IsCancellationRequested && !disposed)
            {
                TcpClient client;
                try { client = await listener!.AcceptTcpClientAsync(serverToken).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) when (serverToken.IsCancellationRequested || disposed) { break; }
                catch (SocketException) { continue; }

                if (Interlocked.Increment(ref activeConnections) > maxConnections)
                {
                    Interlocked.Decrement(ref activeConnections);
                    client.Dispose();
                    continue;
                }
                Interlocked.Increment(ref serverCtsRefs);
                _ = HandleClientAsync(client);
            }
        }
        finally { ReleaseServerCts(); }
    }

    async Task HandleClientAsync(TcpClient client)
    {
        Peer? peer = null;
        Stream? stream = null;
        try
        {
            client.NoDelay = true;
            stream = client.GetStream();
            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            handshakeCts.CancelAfter(TimeSpan.FromSeconds(8));
            var ht = handshakeCts.Token;

            if (certificate != null)
            {
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                stream = ssl;
                await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
                }, ht).ConfigureAwait(false);
            }

            var req = await ReadHttpRequestAsync(stream, ht).ConfigureAwait(false);
            if (req == null)
            {
                await SendStatusAsync(stream, 400, "Bad Request", ht).ConfigureAwait(false);
                return;
            }

            if (lobbyPage is { } page && req.Path == "/" && req.Method == "GET" && IsLoopbackHost(req.Headers, Port, certificate != null))
            {
                byte[] body = Encoding.UTF8.GetBytes(page);
                string head =
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: text/html; charset=utf-8\r\n" +
                    "Cache-Control: no-store\r\n" +
                    "X-Frame-Options: DENY\r\n" +
                    $"Content-Length: {body.Length}\r\n" +
                    "Connection: close\r\n\r\n";
                await WriteHttpAsync(stream, head, body, ht).ConfigureAwait(false);
                return;
            }

            if (req.Path != path)
            {
                await SendStatusAsync(stream, 404, "Not Found", ht).ConfigureAwait(false);
                return;
            }

            if (req.Method != "GET" || req.Version != "HTTP/1.1" ||
                !HasToken(req.Headers, "Upgrade", "websocket") ||
                !HasToken(req.Headers, "Connection", "upgrade") ||
                SingleHeader(req.Headers, "Sec-WebSocket-Version") != "13" ||
                SingleHeader(req.Headers, "Sec-WebSocket-Key") is not { } wsKey ||
                !IsValidWebSocketKey(wsKey))
            {
                await SendStatusAsync(stream, 400, "Bad Request", ht).ConfigureAwait(false);
                return;
            }

            bool hasOrigin = req.Headers.TryGetValue("Origin", out var originValues);
            if (hasOrigin)
            {
                if (originValues!.Count != 1 ||
                    (origin != null && !string.Equals(originValues[0], origin, StringComparison.OrdinalIgnoreCase)) ||
                    (origin == null && validator == null))
                {
                    await SendStatusAsync(stream, 403, "Forbidden", ht).ConfigureAwait(false);
                    return;
                }
            }

            if (validator != null)
            {
                string candidate = SingleHeader(req.Headers, "Authorization")
                    ?? (!string.IsNullOrEmpty(req.Query) ? req.Target
                    : hasOrigin ? originValues![0] : req.Target);
                bool approved;
                try { approved = validator(candidate); }
                catch { approved = false; }
                if (!approved)
                {
                    await SendStatusAsync(stream, 403, "Forbidden", ht).ConfigureAwait(false);
                    return;
                }
            }

            lock (gate)
            {
                if (!disposed && peers.Count < capacity)
                {
                    peer = new Peer(++nextId);
                    peers.Add(peer.Id, peer);
                }
            }
            if (peer == null)
            {
                await SendStatusAsync(stream, 503, "Service Unavailable", ht).ConfigureAwait(false);
                return;
            }

            string acceptKey = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(wsKey + WebSocketGuid)));
            string upgrade =
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                $"Sec-WebSocket-Accept: {acceptKey}\r\n\r\n";
            await WriteHttpAsync(stream, upgrade, null, ht).ConfigureAwait(false);

            Stream wsStream = req.Leftover.Length > 0 ? new PrefixedStream(req.Leftover, stream) : stream;
            using var socket = WebSocket.CreateFromStream(wsStream, new WebSocketCreationOptions
            {
                IsServer = true,
                KeepAliveInterval = TimeSpan.FromSeconds(15)
            });
            await peer.RunAsync(socket).ConfigureAwait(false);
        }
        catch (Exception) when (peer != null && !peer.Opened)
        {
            lock (gate) peers.Remove(peer.Id);
            peer.Cancel();
        }
        catch (Exception) { /* Handshake/TLS error before upgrade; drop silently. */ }
        finally
        {
            peer?.ReleaseLifetimeRef();
            if (stream != null)
            {
                try { await stream.DisposeAsync().ConfigureAwait(false); }
                catch { }
            }
            client.Dispose();
            Interlocked.Decrement(ref activeConnections);
            ReleaseServerCts();
        }
    }

    sealed record HttpRequest(string Method, string Target, string Path, string Query, string Version,
        Dictionary<string, List<string>> Headers, byte[] Leftover);

    static async Task<HttpRequest?> ReadHttpRequestAsync(Stream stream, CancellationToken token)
    {
        var buf = new byte[MaxHeaderBytes];
        int total = 0, headerEnd = -1;
        while (total < buf.Length)
        {
            int n = await stream.ReadAsync(buf.AsMemory(total, buf.Length - total), token).ConfigureAwait(false);
            if (n == 0) return null;
            int prev = total;
            total += n;
            int scanFrom = Math.Max(0, prev - 3);
            int idx = buf.AsSpan(scanFrom, total - scanFrom).IndexOf("\r\n\r\n"u8);
            int checkEnd = idx >= 0 ? scanFrom + idx : total;
            // Reject binary/TLS bytes in HTTP headers immediately, without touching pipelined WS bytes after \r\n\r\n.
            for (int i = prev; i < checkEnd; i++)
            {
                byte b = buf[i];
                if (b == 0 || (b < 0x20 && b is not (byte)'\r' and not (byte)'\n' and not (byte)'\t') || b >= 0x7F)
                    return null;
            }
            if (idx >= 0) { headerEnd = scanFrom + idx; break; }
        }
        if (headerEnd <= 0) return null;

        string text = Encoding.ASCII.GetString(buf, 0, headerEnd);
        string[] lines = text.Split("\r\n");
        if (lines.Length == 0 || lines.Length > MaxHeaderLines + 1) return null;
        string[] reqLine = lines[0].Split(' ');
        if (reqLine.Length != 3 || reqLine[0].Length == 0 || !reqLine[1].StartsWith('/') ||
            reqLine[2] is not ("HTTP/1.1" or "HTTP/1.0")) return null;

        string target = reqLine[1];
        int q = target.IndexOf('?');
        string reqPath = q >= 0 ? target[..q] : target;
        string query = q >= 0 ? target[q..] : "";

        var headers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) return null;
            string name = lines[i][..colon];
            if (name.Any(c => c <= ' ')) return null;
            string val = lines[i][(colon + 1)..].Trim(' ', '\t');
            if (!headers.TryGetValue(name, out var list)) headers[name] = list = [];
            list.Add(val);
        }
        if (reqLine[2] == "HTTP/1.1" && !headers.ContainsKey("Host")) return null;
        int bodyStart = headerEnd + 4;
        byte[] leftover = total > bodyStart ? buf[bodyStart..total] : [];
        return new(reqLine[0], target, reqPath, query, reqLine[2], headers, leftover);
    }

    static string? SingleHeader(Dictionary<string, List<string>> headers, string name) =>
        headers.TryGetValue(name, out var list) && list.Count == 1 ? list[0] : null;

    static bool HasToken(Dictionary<string, List<string>> headers, string name, string expected)
    {
        if (!headers.TryGetValue(name, out var list)) return false;
        foreach (var value in list)
            foreach (var part in value.Split(','))
                if (part.Trim().Equals(expected, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static bool IsValidWebSocketKey(string key)
    {
        Span<byte> decoded = stackalloc byte[24];
        return key.Length is >= 20 and <= 32 && Convert.TryFromBase64String(key, decoded, out int len) && len == 16;
    }

    static bool IsLoopbackHost(Dictionary<string, List<string>> headers, int port, bool tls)
    {
        if (SingleHeader(headers, "Host") is not { } host) return false;
        int colon = host.IndexOf(':');
        if (colon < 0) return host == "127.0.0.1" && port == (tls ? 443 : 80);
        return host[..colon] == "127.0.0.1" && int.TryParse(host[(colon + 1)..], out int parsed) && parsed == port;
    }

    static async Task SendStatusAsync(Stream stream, int code, string reason, CancellationToken token)
    {
        string response = $"HTTP/1.1 {code} {reason}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
        await WriteHttpAsync(stream, response, null, token).ConfigureAwait(false);
    }

    static async Task WriteHttpAsync(Stream stream, string header, byte[]? body, CancellationToken token)
    {
        byte[] headBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headBytes, token).ConfigureAwait(false);
        if (body is { Length: > 0 }) await stream.WriteAsync(body, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public void Poll(Action<NetworkEvent> dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        if (disposed) return;
        if (polling) throw new InvalidOperationException("WebSocket Poll 不可重入。");
        polling = true;
        try
        {
            lock (gate) frame.AddRange(peers.Values);
            foreach (var peer in frame)
            {
                int bytes = 4 * NetworkLimits.MaxPacketSize;
                for (int n = 0; n < 128 && !disposed && bytes > 0 && peer.Next(out var e); n++)
                {
                    if (e.Kind is NetworkEventKind.Disconnected or NetworkEventKind.Error)
                        lock (gate) peers.Remove(peer.Id);
                    bytes -= e.Payload?.Length ?? 0;
                    dispatch(e);
                }
            }
        }
        finally { frame.Clear(); polling = false; }
    }

    public void Send(ulong peer, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        Send(peer, payload.AsSpan(), DeliveryMode.Reliable);
    }

    public void Send(ulong peer, ReadOnlySpan<byte> payload, DeliveryMode mode = DeliveryMode.Reliable)
    {
        if (payload.Length is < 1 or > NetworkLimits.MaxPacketSize) throw new ArgumentOutOfRangeException(nameof(payload));
        Peer? link;
        lock (gate) link = peers.GetValueOrDefault(peer);
        link?.Send(payload);
    }

    public void Disconnect(ulong peer)
    {
        Peer? link;
        lock (gate) link = peers.GetValueOrDefault(peer);
        link?.Cancel();
    }

    public void Dispose()
    {
        Peer[] all;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            all = peers.Values.ToArray();
            peers.Clear();
        }
        foreach (var peer in all) peer.Cancel();
        if (listener != null)
        {
            try { serverCts?.Cancel(); }
            catch (ObjectDisposedException) { }
            try { listener.Stop(); }
            catch { }
            if (acceptTask != null)
            {
                try { acceptTask.Wait(TimeSpan.FromSeconds(2)); }
                catch { }
            }
            ReleaseServerCts();
        }
    }

    sealed class PrefixedStream(byte[] prefix, Stream inner) : Stream
    {
        int offset;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken token) => inner.FlushAsync(token);
        public override long Seek(long o, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override int Read(byte[] buffer, int index, int count) => Read(buffer.AsSpan(index, count));
        public override int Read(Span<byte> buffer)
        {
            if (offset < prefix.Length)
            {
                int n = Math.Min(buffer.Length, prefix.Length - offset);
                prefix.AsSpan(offset, n).CopyTo(buffer);
                offset += n;
                return n;
            }
            return inner.Read(buffer);
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (offset < prefix.Length)
            {
                int n = Math.Min(buffer.Length, prefix.Length - offset);
                prefix.AsSpan(offset, n).CopyTo(buffer.Span);
                offset += n;
                return ValueTask.FromResult(n);
            }
            return inner.ReadAsync(buffer, token);
        }
        public override Task<int> ReadAsync(byte[] buffer, int index, int count, CancellationToken token) =>
            ReadAsync(buffer.AsMemory(index, count), token).AsTask();
        public override void Write(byte[] buffer, int index, int count) => inner.Write(buffer, index, count);
        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) =>
            inner.WriteAsync(buffer, token);
        public override Task WriteAsync(byte[] buffer, int index, int count, CancellationToken token) =>
            inner.WriteAsync(buffer, index, count, token);
    }

    // Socket tasks own I/O. Only Poll delivers events. lifetime CTS is reference-counted so Finish() never disposes it under active I/O.
    sealed class Peer
    {
        const int ByteLimit = 1024 * 1024;
        const int PacketLimit = 512;
        readonly object sync = new();
        readonly Queue<byte[]> incoming = [];
        readonly Channel<byte[]> outgoing = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(PacketLimit)
            { SingleReader = true, AllowSynchronousContinuations = false });
        readonly CancellationTokenSource lifetime = new();
        readonly CancellationToken token;
        int lifetimeRefs = 1; // held by ConnectAsync (client) or HandleClientAsync (server)
        bool lifetimeDisposed;
        int receiving, sending;
        bool announced, ended;
        string? closed;
        public ulong Id { get; }
        public bool Opened { get; private set; }

        public Peer(ulong id)
        {
            Id = id;
            token = lifetime.Token;
        }

        public async Task ConnectAsync(Uri endpoint, string? authToken)
        {
            try
            {
                using var socket = new ClientWebSocket();
                if (!string.IsNullOrEmpty(authToken))
                    socket.Options.SetRequestHeader("Authorization", authToken);
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    await socket.ConnectAsync(endpoint, deadline.Token).ConfigureAwait(false);
                }
                await RunAsync(socket).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { Finish("WebSocket 连接超时。"); }
            catch (Exception) { Finish("WebSocket 连接失败，请检查地址、路径、证书和房间容量。"); }
            finally { ReleaseLifetimeRef(); }
        }

        public async Task RunAsync(WebSocket socket)
        {
            lock (sync)
            {
                if (closed != null) return;
                Opened = true;
            }
            var output = WriteAsync(socket);
            string reason = "对方已断开 WebSocket。";
            try
            {
                var status = await ReadAsync(socket).ConfigureAwait(false);
                if (status != WebSocketCloseStatus.NormalClosure) reason = "WebSocket 消息类型或大小无效。";
                outgoing.Writer.TryComplete();
                await output.ConfigureAwait(false);
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await socket.CloseOutputAsync(status, "", deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { reason = "WebSocket 接收超时。"; }
            catch (Exception) { reason = "WebSocket 连接中断。"; }
            finally
            {
                Finish(reason);
                await output.ConfigureAwait(false);
            }
        }

        async Task<WebSocketCloseStatus> ReadAsync(WebSocket socket)
        {
            // The extra byte distinguishes an oversized message from a full-size fragment followed by empty FIN.
            var buffer = new byte[NetworkLimits.MaxPacketSize + 1];
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            while (true)
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(30));
                int size = 0;
                while (true)
                {
                    var part = await socket.ReceiveAsync(buffer.AsMemory(size), deadline.Token).ConfigureAwait(false);
                    if (part.MessageType == WebSocketMessageType.Close) return WebSocketCloseStatus.NormalClosure;
                    if (part.MessageType != WebSocketMessageType.Binary) return WebSocketCloseStatus.InvalidMessageType;
                    size += part.Count;
                    if (size > NetworkLimits.MaxPacketSize) return WebSocketCloseStatus.MessageTooBig;
                    if (part.EndOfMessage) break;
                }
                if (size == 0) return WebSocketCloseStatus.InvalidPayloadData;
                lock (sync)
                {
                    if (closed != null) return WebSocketCloseStatus.NormalClosure;
                    if (incoming.Count >= PacketLimit || receiving + size > ByteLimit) return WebSocketCloseStatus.PolicyViolation;
                    incoming.Enqueue(buffer[..size]);
                    receiving += size;
                }
            }
        }

        async Task WriteAsync(WebSocket socket)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            try
            {
                await foreach (var data in outgoing.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    if (socket.State != WebSocketState.Open) break;
                    deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    await socket.SendAsync(data.AsMemory(), WebSocketMessageType.Binary, true, deadline.Token).ConfigureAwait(false);
                    deadline.CancelAfter(Timeout.Infinite);
                    lock (sync) sending -= data.Length;
                }
            }
            catch (Exception) { Finish("WebSocket 发送失败或超时。"); }
        }

        public void Send(ReadOnlySpan<byte> data)
        {
            lock (sync)
            {
                if (!Opened || closed != null) return;
                if (sending + data.Length <= ByteLimit && outgoing.Writer.TryWrite(data.ToArray()))
                {
                    sending += data.Length;
                    return;
                }
            }
            Finish("WebSocket 发送队列已满。");
        }

        public bool Next(out NetworkEvent e)
        {
            lock (sync)
            {
                e = default;
                if (ended) return false;
                if (Opened && !announced)
                {
                    announced = true;
                    e = new(NetworkEventKind.Connected, Id);
                }
                else if (incoming.TryDequeue(out var data))
                {
                    receiving -= data.Length;
                    e = new(NetworkEventKind.Data, Id, data);
                }
                else if (closed != null)
                {
                    ended = true;
                    e = new(Opened ? NetworkEventKind.Disconnected : NetworkEventKind.Error, Id, Reason: closed);
                }
                else return false;
                return true;
            }
        }

        public void Cancel() => Finish("本机已关闭 WebSocket。", discard: true);

        public void ReleaseLifetimeRef()
        {
            CancellationTokenSource? toDispose = null;
            lock (sync)
            {
                if (--lifetimeRefs == 0 && !lifetimeDisposed)
                {
                    lifetimeDisposed = true;
                    toDispose = lifetime;
                }
            }
            toDispose?.Dispose();
        }

        void Finish(string reason, bool discard = false)
        {
            bool acquired = false;
            lock (sync)
            {
                if (discard) { incoming.Clear(); receiving = 0; }
                if (closed != null) return;
                closed = reason;
                if (!lifetimeDisposed)
                {
                    lifetimeRefs++;
                    acquired = true;
                }
            }
            outgoing.Writer.TryComplete();
            if (acquired)
            {
                try { lifetime.Cancel(); }
                finally { ReleaseLifetimeRef(); }
            }
        }
    }
}

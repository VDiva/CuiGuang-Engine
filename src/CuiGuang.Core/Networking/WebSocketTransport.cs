using System.Net;
using System.Net.WebSockets;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace CuiGuang.Networking;

/// <summary>Each binary WebSocket message carries exactly one game packet, without a TCP length prefix.</summary>
public sealed class WebSocketTransport : INetworkTransport
{
    readonly object gate = new();
    readonly Dictionary<ulong, Peer> peers = [];
    readonly List<Peer> frame = [];
    readonly WebApplication? server;
    readonly int capacity;
    readonly string? path, origin;
    readonly bool localOnly;
    volatile string? lobbyPage;
    ulong nextId;
    bool polling;
    volatile bool disposed;

    public bool IsServer => server != null;
    public int Port { get; }
    public string? ListeningPath => path;

    /// <summary>Bind one HTTP/1.1 endpoint. A blank allowedOrigin accepts only clients without an Origin header.</summary>
    public static WebSocketTransport Listen(int port = 31242, int capacity = 16, string bindAddress = "127.0.0.1",
        string path = "/game", string? allowedOrigin = null)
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
        return new WebSocketTransport(new IPEndPoint(ip, port), capacity, CheckPath(path), origin);
    }

    /// <summary>Supply a bare host plus port/path, or a complete ws:// or wss:// URL. TLS uses platform validation.</summary>
    public static WebSocketTransport Connect(string host, int port = 31242, string path = "/game")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (host.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(host, UriKind.Absolute, out var url) || url.Scheme is not ("ws" or "wss") ||
                url.UserInfo.Length != 0 || url.Fragment.Length != 0 || url.Port < 1 || host.Contains('\\'))
                throw new ArgumentException("WebSocket 地址须为 ws:// 或 wss://，不含用户名、密码或片段。");
            return new WebSocketTransport(url);
        }
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown) throw new ArgumentException("请填写主机名、IP 或完整 WebSocket 地址。");
        return new WebSocketTransport(new UriBuilder("ws", host, port, CheckPath(path)).Uri);
    }

    static string CheckPath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 256 || path[0] != '/' || path.Contains("//", StringComparison.Ordinal) ||
            path.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('/' or '-' or '_' or '.' or '~')) ||
            path.Split('/').Any(p => p is "." or ".."))
            throw new ArgumentException("WebSocket 路径须以 / 开头，只含英文、数字和 / - _ . ~。");
        return path;
    }

    WebSocketTransport(IPEndPoint endpoint, int capacity, string path, string? origin)
    {
        this.capacity = capacity;
        this.path = path;
        this.origin = origin;
        localOnly = endpoint.Address.Equals(IPAddress.Loopback);
        // Do not read appsettings.json, environment endpoints or command-line switches from the containing editor.
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions { Args = [] });
        builder.WebHost.UseKestrelCore().UseSockets().ConfigureKestrel(options =>
        {
            options.AddServerHeader = false;
            options.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(8);
            options.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(10);
            options.Limits.MaxConcurrentConnections = capacity + 8;
            options.Limits.MaxConcurrentUpgradedConnections = capacity;
            options.Listen(endpoint, listener => listener.Protocols = HttpProtocols.Http1);
        });
        server = builder.Build();
        server.UseWebSockets();
        server.Run(AcceptAsync);
        try
        {
            // Bind before returning the port, outside any WPF synchronization context.
            Task.Run(() => server.StartAsync()).GetAwaiter().GetResult();
            Port = new Uri(server.Urls.Single()).Port;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    WebSocketTransport(Uri endpoint)
    {
        Port = endpoint.Port;
        var peer = new Peer(0);
        peers.Add(0, peer);
        _ = peer.ConnectAsync(endpoint);
    }

    /// <summary>Opt in to a single in-memory demo page. Never serve a directory or listen publicly for this feature.</summary>
    public void ServeLocalLobby(string html)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(html);
        if (!localOnly || path == "/" || origin != new Uri($"http://127.0.0.1:{Port}").GetLeftPart(UriPartial.Authority))
            throw new InvalidOperationException("网页示例要求监听 127.0.0.1 并允许本机同端口来源，联机路径不能为 /。");
        lobbyPage = html;
    }

    async Task AcceptAsync(HttpContext context)
    {
        if (lobbyPage is { } page && context.Request.Path == "/" && HttpMethods.IsGet(context.Request.Method)
            && context.Request.Host.Host == "127.0.0.1" && (context.Request.Host.Port ?? 80) == Port)
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.XFrameOptions = "DENY";
            await context.Response.WriteAsync(page, context.RequestAborted).ConfigureAwait(false);
            return;
        }
        if (context.Request.Path.Value != path) { context.Response.StatusCode = StatusCodes.Status404NotFound; return; }
        if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = StatusCodes.Status400BadRequest; return; }
        if (context.Request.Headers.TryGetValue("Origin", out var values) &&
            (origin == null || values.Count != 1 || !string.Equals(values[0], origin, StringComparison.OrdinalIgnoreCase)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        Peer peer;
        lock (gate)
        {
            if (disposed || peers.Count >= capacity)
            {
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                return;
            }
            peer = new Peer(++nextId);
            peers.Add(peer.Id, peer);
        }
        try
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
            await peer.RunAsync(socket).ConfigureAwait(false);
        }
        catch (Exception) when (!peer.Opened)
        {
            // An HTTP upgrade may be abandoned before any Connected event was published.
            lock (gate) peers.Remove(peer.Id);
            peer.Cancel();
        }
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
        if (server != null) Task.Run(async () =>
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try { await server.StopAsync(timeout.Token); }
            catch (OperationCanceledException) { }
            finally { await server.DisposeAsync(); }
        }).GetAwaiter().GetResult();
    }

    // Socket tasks own I/O. Only Poll delivers events, independent of Kestrel's worker scheduling.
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

        public async Task ConnectAsync(Uri endpoint)
        {
            try
            {
                using var socket = new ClientWebSocket();
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    await socket.ConnectAsync(endpoint, deadline.Token).ConfigureAwait(false);
                }
                await RunAsync(socket).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { Finish("WebSocket 连接超时。"); }
            catch (Exception) { Finish("WebSocket 连接失败，请检查地址、路径、证书和房间容量。"); }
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

        public void Send(byte[] data)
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

        void Finish(string reason, bool discard = false)
        {
            lock (sync)
            {
                if (discard) { incoming.Clear(); receiving = 0; }
                if (closed != null) return;
                closed = reason;
            }
            outgoing.Writer.TryComplete();
            lifetime.Cancel();
            lifetime.Dispose();
        }
    }
}

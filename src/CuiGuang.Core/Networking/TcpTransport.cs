using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace CuiGuang.Networking;

/// <summary>
/// Plain TCP for trusted networks. All operations run on the game thread, except DNS and dialing.
/// Poll reads complete length-prefixed packets directly from nonblocking sockets, with no receive queue.
/// </summary>
public sealed class TcpTransport : INetworkTransport
{
    const int IdleTimeoutMs = 30_000;
    const int QueueLimit = 1024 * 1024;
    const int DefaultMaxPerIp = 4;
    readonly Dictionary<ulong, Peer> peers = [];
    readonly Dictionary<IPAddress, int> connectionsByIp = [];
    readonly List<Peer> frame = [];
    readonly Socket? listener;
    readonly int capacity;
    readonly int maxConnectionsPerIp;
    ulong nextId;
    bool disposed;
    bool polling;

    public bool IsServer => listener != null;
    public int Port { get; }

    public static TcpTransport Listen(int port = 31242, int capacity = 16, string bindAddress = "127.0.0.1", int maxConnectionsPerIp = 0)
    {
        if (capacity is < 1 or > NetworkLimits.MaxPlayers) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (maxConnectionsPerIp < 0) throw new ArgumentOutOfRangeException(nameof(maxConnectionsPerIp));
        return new TcpTransport(new IPEndPoint(IPAddress.Parse(bindAddress), port), capacity, maxConnectionsPerIp);
    }

    public static TcpTransport Connect(string host, int port = 31242)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        return new TcpTransport(host, port);
    }

    TcpTransport(IPEndPoint address, int capacity, int maxConnectionsPerIp)
    {
        this.capacity = capacity;
        this.maxConnectionsPerIp = maxConnectionsPerIp;
        listener = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            listener.Blocking = false;
            listener.Bind(address);
            listener.Listen(capacity);
            Port = ((IPEndPoint)listener.LocalEndPoint!).Port;
        }
        catch { listener.Dispose(); throw; }
    }

    TcpTransport(string host, int port)
    {
        Port = port;
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        peers.Add(0, new Peer(0, socket) { Dialing = DialAsync(socket, host, port) });
    }

    static async Task<string?> DialAsync(Socket socket, string host, int port)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await socket.ConnectAsync(host, port, timeout.Token).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) { return "TCP 连接超时"; }
        catch (Exception error) when (error is SocketException or ObjectDisposedException or ArgumentException)
        { return error.Message; }
    }

    static IPAddress? RemoteAddress(Socket socket)
    {
        try
        {
            if (socket.RemoteEndPoint is IPEndPoint ep)
                return ep.Address.IsIPv4MappedToIPv6 ? ep.Address.MapToIPv4() : ep.Address;
        }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        return null;
    }

    void ReleaseIp(IPAddress? ip)
    {
        if (ip == null || !connectionsByIp.TryGetValue(ip, out int count)) return;
        if (count <= 1) connectionsByIp.Remove(ip);
        else connectionsByIp[ip] = count - 1;
    }

    void Accept()
    {
        // Limit work even if new connections keep arriving while the room is full.
        for (int i = 0; i < NetworkLimits.MaxPlayers && listener!.Poll(0, SelectMode.SelectRead); ++i)
        {
            Socket socket;
            try { socket = listener.Accept(); }
            catch (SocketException e) when (e.SocketErrorCode is SocketError.WouldBlock or SocketError.ConnectionReset
                or SocketError.ConnectionAborted) { break; }
            if (peers.Count >= capacity) { socket.Dispose(); continue; }
            var ip = RemoteAddress(socket);
            if (ip != null)
            {
                int limit = maxConnectionsPerIp > 0
                    ? maxConnectionsPerIp
                    : IPAddress.IsLoopback(ip) ? capacity : Math.Min(capacity, DefaultMaxPerIp);
                connectionsByIp.TryGetValue(ip, out int current);
                if (current >= limit) { socket.Dispose(); continue; }
                connectionsByIp[ip] = current + 1;
            }
            var peer = new Peer(++nextId, socket, ip);
            peers.Add(peer.Id, peer);
        }
    }

    public void Poll(Action<NetworkEvent> dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        if (disposed) return;
        if (polling) throw new InvalidOperationException("TCP Poll 不可重入");
        polling = true;
        try
        {
            if (IsServer)
            {
                try { Accept(); }
                catch (SocketException error)
                {
                    Dispose();
                    dispatch(new(NetworkEventKind.Error, 0, Reason: error.Message));
                    return;
                }
            }
            // Callbacks may disconnect any peer, or dispose the entire transport.
            frame.AddRange(peers.Values);
            foreach (var peer in frame)
            {
                if (disposed) break;
                if (!peer.Ready && peer.Reason == null)
                {
                    if (peer.Dialing is { IsCompleted: false }) continue;
                    if (peer.Dialing?.GetAwaiter().GetResult() is { } error)
                    {
                        Dispose();
                        dispatch(new(NetworkEventKind.Error, 0, Reason: error));
                        return;
                    }
                    peer.Open();
                    if (peer.Ready) dispatch(new(NetworkEventKind.Connected, peer.Id));
                }
                if (peer.Reason == null) peer.Flush();
                // Bound both fragmented reads and complete frames per peer per game tick.
                int calls = 256, bytes = 4 * NetworkLimits.MaxPacketSize;
                while (peer.Reason == null && bytes > 0 && peer.Read(ref calls) is { } packet)
                {
                    bytes -= packet.Length;
                    dispatch(new(NetworkEventKind.Data, peer.Id, packet));
                }
                if (disposed) break;
                if (Environment.TickCount64 - peer.LastReceived >= IdleTimeoutMs) peer.Close("TCP 接收超时");
                if (peer.Reason == null) continue;
                peers.Remove(peer.Id);
                ReleaseIp(peer.RemoteIp);
                dispatch(new(NetworkEventKind.Disconnected, peer.Id, Reason: peer.Reason));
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
        if (peers.TryGetValue(peer, out var link) && link.Ready && link.Reason == null) link.Queue(payload);
    }

    public void Disconnect(ulong peer)
    {
        if (peers.TryGetValue(peer, out var link)) link.Close("本机已关闭连接");
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        listener?.Dispose();
        foreach (var peer in peers.Values) peer.Close("TCP 已停止");
        peers.Clear();
        connectionsByIp.Clear();
    }

    sealed class Peer(ulong id, Socket socket, IPAddress? remoteIp = null)
    {
        readonly Queue<byte[]> pending = [];
        readonly byte[] header = new byte[4];
        byte[]? body;
        int received, sent, queued;
        long lastWrite;
        public ulong Id => id;
        public IPAddress? RemoteIp => remoteIp;
        public Task<string?>? Dialing { get; set; }
        public long LastReceived { get; private set; }
        public bool Ready { get; private set; }
        public string? Reason { get; private set; }

        public void Open()
        {
            Dialing = null;
            try
            {
                socket.Blocking = false;
                socket.NoDelay = true;
                LastReceived = Environment.TickCount64;
                Ready = true;
            }
            catch (SocketException error) { Close(error.Message); }
        }

        public void Close(string reason)
        {
            if (Reason != null) return;
            Reason = reason;
            pending.Clear();
            body = null;
            socket.Dispose();
        }

        bool Progress(SocketError error, int count)
        {
            if (error is SocketError.WouldBlock or SocketError.IOPending or SocketError.NoBufferSpaceAvailable) return false;
            if (error == SocketError.Success && count > 0) return true;
            Close(error == SocketError.Success ? "对方已断开连接" : error.ToString());
            return false;
        }

        public byte[]? Read(ref int calls)
        {
            while (calls-- > 0)
            {
                var buffer = body ?? header;
                int n = socket.Receive(buffer.AsSpan(received), SocketFlags.None, out var error);
                if (!Progress(error, n)) break;
                received += n;
                if (received < buffer.Length) continue;
                received = 0;
                if (body != null)
                {
                    LastReceived = Environment.TickCount64;
                    body = null;
                    return buffer;
                }
                int length = BinaryPrimitives.ReadInt32BigEndian(header);
                if (length is < 1 or > NetworkLimits.MaxPacketSize) { Close("无效的 TCP 包长度"); break; }
                body = new byte[length];
            }
            return null;
        }

        public void Queue(ReadOnlySpan<byte> packet)
        {
            if (pending.Count >= 512 || queued + packet.Length + 4 > QueueLimit)
            {
                Close("TCP 发送队列已满");
                return;
            }
            var data = new byte[packet.Length + 4];
            BinaryPrimitives.WriteInt32BigEndian(data, packet.Length);
            packet.CopyTo(data.AsSpan(4));
            pending.Enqueue(data);
            queued += data.Length;
            if (pending.Count > 1) return;
            lastWrite = Environment.TickCount64;
            Flush();
        }

        public void Flush()
        {
            for (int i = 0; i < 128 && pending.TryPeek(out var data); ++i)
            {
                if (Environment.TickCount64 - lastWrite >= IdleTimeoutMs) { Close("TCP 发送超时"); return; }
                int n = socket.Send(data.AsSpan(sent), SocketFlags.None, out var error);
                if (!Progress(error, n)) return;
                lastWrite = Environment.TickCount64;
                sent += n;
                if (sent < data.Length) return;
                sent = 0;
                queued -= pending.Dequeue().Length;
            }
        }
    }
}

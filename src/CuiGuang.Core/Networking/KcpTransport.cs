using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.Sockets.Kcp;
using System.Security.Cryptography;

namespace CuiGuang.Networking;

/// <summary>
/// Reliable ordered KCP messages over UDP. For trusted direct connections, without authentication or encryption.
/// The connection exchange runs outside KCP and verifies the return path before allocating a conversation.
/// </summary>
public sealed class KcpTransport : INetworkTransport
{
    const int Mtu = 1200;
    const int HeaderSize = 17; // control frames only, shorter than a KCP segment header
    const int HandshakeMs = 10_000;
    enum Control : byte { Hello = 1, Challenge, Confirm, Accept, Full, Close }
    readonly record struct Challenge(ulong Nonce, uint Conversation, long Expires);
    readonly Dictionary<IPEndPoint, Challenge> pending = [];
    readonly Dictionary<IPEndPoint, Peer> byAddress = [];
    readonly Dictionary<ulong, Peer> peers = [];
    readonly List<Peer> frame = [];
    readonly Socket socket;
    readonly byte[] buffer = new byte[Mtu + 1];
    readonly int capacity;
    readonly IPEndPoint? server;
    readonly ulong clientNonce;
    readonly long started = Environment.TickCount64;
    uint conversation;
    ulong nextId;
    long nextHello;
    string? error;
    bool polling, disposed;

    public bool IsServer => server == null;
    public int Port { get; }

    public static KcpTransport Listen(int port = 31242, int capacity = 16, string bindAddress = "127.0.0.1")
    {
        if (capacity is < 1 or > NetworkLimits.MaxPlayers) throw new ArgumentOutOfRangeException(nameof(capacity));
        return new KcpTransport(new IPEndPoint(IPAddress.Parse(bindAddress), port), capacity);
    }

    public static KcpTransport Connect(string host, int port = 31242)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        var address = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? IPAddress.Loopback : IPAddress.Parse(host);
        return new KcpTransport(new IPEndPoint(address, port), 0);
    }

    KcpTransport(IPEndPoint endpoint, int capacity)
    {
        this.capacity = capacity;
        var family = endpoint.AddressFamily;
        if (capacity == 0)
        {
            server = endpoint;
            clientNonce = BinaryPrimitives.ReadUInt64LittleEndian(RandomNumberGenerator.GetBytes(8));
        }
        socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Blocking = false;
            socket.ReceiveBufferSize = 1024 * 1024;
            socket.Bind(IsServer ? endpoint : new IPEndPoint(
                family == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0));
            Port = server?.Port ?? ((IPEndPoint)socket.LocalEndPoint!).Port;
        }
        catch { socket.Dispose(); throw; }
    }

    static bool Transient(SocketException e) => e.SocketErrorCode is SocketError.WouldBlock
        or SocketError.NoBufferSpaceAvailable or SocketError.ConnectionReset or SocketError.MessageSize
        or SocketError.NetworkUnreachable or SocketError.HostUnreachable or SocketError.ConnectionRefused;

    void Transmit(IPEndPoint endpoint, ReadOnlySpan<byte> data)
    {
        try { socket.SendTo(data, SocketFlags.None, endpoint); }
        catch (SocketException e) when (Transient(e)) { } // KCP and dialing will retransmit.
        catch (SocketException e) { error = e.Message; }
    }

    void Signal(IPEndPoint endpoint, Control kind, ulong nonce, uint session)
    {
        Span<byte> data = stackalloc byte[HeaderSize];
        "CGK1"u8.CopyTo(data);
        data[4] = (byte)kind;
        BinaryPrimitives.WriteUInt64LittleEndian(data[5..], nonce);
        BinaryPrimitives.WriteUInt32LittleEndian(data[13..], session);
        Transmit(endpoint, data);
    }

    void Open(IPEndPoint endpoint, ulong nonce, uint session)
    {
        ulong id = IsServer ? ++nextId : 0;
        var peer = new Peer(this, id, endpoint, nonce, session);
        peers.Add(id, peer);
        byAddress.Add(endpoint, peer);
    }

    void HandleControl(IPEndPoint endpoint, ReadOnlySpan<byte> data, long now)
    {
        if (!data[..4].SequenceEqual("CGK1"u8)) return;
        var kind = (Control)data[4];
        ulong nonce = BinaryPrimitives.ReadUInt64LittleEndian(data[5..]);
        uint session = BinaryPrimitives.ReadUInt32LittleEndian(data[13..]);
        if (byAddress.TryGetValue(endpoint, out var peer))
        {
            if (peer.Nonce != nonce || peer.Kcp.conv != session) return;
            if (kind == Control.Close) peer.Reason = "对方已断开连接";
            else if (IsServer && kind == Control.Confirm) Signal(endpoint, Control.Accept, nonce, session);
            return;
        }
        if (!IsServer)
        {
            if (nonce != clientNonce || conversation != 0 && session != conversation) return;
            if (kind == Control.Full) { error = "KCP 房间已满"; return; }
            if (session == 0) return;
            if (kind == Control.Challenge)
            {
                conversation = session;
                nextHello = now + 250;
                Signal(endpoint, Control.Confirm, nonce, session);
            }
            else if (kind == Control.Accept && session == conversation) Open(endpoint, nonce, session);
            else if (kind == Control.Close) error = "KCP 主机已停止";
            return;
        }
        if (kind is not (Control.Hello or Control.Confirm)) return;
        if (peers.Count >= capacity) { Signal(endpoint, Control.Full, nonce, session); return; }
        bool found = pending.TryGetValue(endpoint, out var challenge) && challenge.Nonce == nonce && challenge.Expires > now;
        if (kind == Control.Hello && session == 0)
        {
            if (!found)
            {
                if (pending.Count >= 64) return;
                challenge = new(nonce, (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue), now + HandshakeMs);
                pending[endpoint] = challenge;
            }
            Signal(endpoint, Control.Challenge, nonce, challenge.Conversation);
        }
        else if (kind == Control.Confirm && found && challenge.Conversation == session)
        {
            pending.Remove(endpoint);
            Open(endpoint, nonce, session);
            Signal(endpoint, Control.Accept, nonce, session);
        }
    }

    void Receive(long now)
    {
        for (int i = 0; i < 512 && error == null && socket.Poll(0, SelectMode.SelectRead); ++i)
        {
            EndPoint from = socket.LocalEndPoint!;
            int count;
            try { count = socket.ReceiveFrom(buffer, SocketFlags.None, ref from); }
            catch (SocketException e) when (Transient(e)) { continue; }
            if (from is not IPEndPoint endpoint || server != null && !server.Equals(endpoint)) continue;
            var packet = buffer.AsSpan(0, count);
            if (count == HeaderSize) HandleControl(endpoint, packet, now);
            else if (count is >= 24 and <= Mtu && byAddress.TryGetValue(endpoint, out var peer) &&
                peer.Reason == null && BinaryPrimitives.ReadUInt32LittleEndian(packet) == peer.Kcp.conv &&
                peer.Kcp.Input(packet) < 0) peer.Reason = "无效的 KCP 数据段";
        }
    }

    public void Poll(Action<NetworkEvent> dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        if (disposed) return;
        if (polling) throw new InvalidOperationException("KCP Poll 不可重入");
        polling = true;
        try
        {
            long now = Environment.TickCount64;
            foreach (var (endpoint, challenge) in pending)
                if (challenge.Expires <= now) pending.Remove(endpoint);
            if (server != null && peers.Count == 0)
            {
                if (now - started >= HandshakeMs) error = "KCP 连接超时";
                else if (now >= nextHello)
                {
                    nextHello = now + 250;
                    Signal(server, conversation == 0 ? Control.Hello : Control.Confirm, clientNonce, conversation);
                }
            }
            try { Receive(now); }
            catch (SocketException e) { error = e.Message; }
            if (error != null)
            {
                Dispose();
                dispatch(new(NetworkEventKind.Error, 0, Reason: error));
                return;
            }
            frame.AddRange(peers.Values);
            var clock = DateTimeOffset.FromUnixTimeMilliseconds(now);
            foreach (var peer in frame)
            {
                if (disposed) break;
                if (!peer.Ready)
                {
                    peer.Ready = true;
                    dispatch(new(NetworkEventKind.Connected, peer.Id));
                }
                for (int i = 0; i < 128 && !disposed && peer.Reason == null; ++i)
                {
                    int size = peer.Kcp.PeekSize();
                    if (size < 0) break;
                    if (size is 0 or > NetworkLimits.MaxPacketSize) { peer.Reason = "无效的 KCP 包长度"; break; }
                    var data = new byte[size];
                    if (peer.Kcp.Recv(data) != size) { peer.Reason = "KCP 接收失败"; break; }
                    peer.LastReceived = now;
                    dispatch(new(NetworkEventKind.Data, peer.Id, data));
                }
                if (disposed) break;
                if (now - peer.LastReceived >= 30_000) peer.Reason ??= "KCP 接收超时";
                if (peer.Reason == null) peer.Kcp.Update(clock);
                else
                {
                    Close(peer);
                    peers.Remove(peer.Id);
                    byAddress.Remove(peer.Address);
                    if (!IsServer) Dispose();
                    dispatch(new(NetworkEventKind.Disconnected, peer.Id, Reason: peer.Reason));
                }
            }
        }
        finally { frame.Clear(); polling = false; }
    }

    public void Send(ulong peer, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length is < 1 or > NetworkLimits.MaxPacketSize) throw new ArgumentOutOfRangeException(nameof(payload));
        if (!peers.TryGetValue(peer, out var link) || link.Reason != null) return;
        int fragments = (payload.Length - 1) / (Mtu - 24) + 1;
        if (link.Kcp.WaitSnd + fragments > 1024) link.Reason = "KCP 发送队列已满";
        else if (link.Kcp.Send(payload) < 0) link.Reason = "KCP 发送失败";
    }

    public void Disconnect(ulong peer)
    {
        if (peers.TryGetValue(peer, out var link)) link.Reason ??= "本机已关闭连接";
        else if (!IsServer && peer == 0) error = "取消 KCP 连接";
    }

    void Close(Peer peer)
    {
        Signal(peer.Address, Control.Close, peer.Nonce, peer.Kcp.conv);
        peer.Kcp.Dispose();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var peer in peers.Values) Close(peer);
        peers.Clear();
        byAddress.Clear();
        pending.Clear();
        socket.Dispose();
    }

    sealed class Peer : IKcpCallback
    {
        readonly KcpTransport owner;
        public readonly ulong Id, Nonce;
        public readonly IPEndPoint Address;
        public readonly PoolSegManager.Kcp Kcp;
        public bool Ready;
        public long LastReceived = Environment.TickCount64;
        public string? Reason;

        public Peer(KcpTransport owner, ulong id, IPEndPoint address, ulong nonce, uint session)
        {
            this.owner = owner;
            Id = id;
            Nonce = nonce;
            Address = address;
            Kcp = new PoolSegManager.Kcp(session, this);
            Kcp.SetMtu(Mtu);
            Kcp.WndSize(128, 128);
            // LAN profile: fast retransmit on two skipped ACKs, no congestion-window slow start.
            // Keep the send/receive windows bounded even during a late join snapshot.
            Kcp.NoDelay(1, 10, 2, 1);
        }

        public void Output(IMemoryOwner<byte> buffer, int length)
        {
            using (buffer) owner.Transmit(Address, buffer.Memory.Span[..length]);
        }
    }
}

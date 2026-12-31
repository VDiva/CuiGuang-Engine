using System.Buffers;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Net.Sockets.Kcp;
using System.Security.Cryptography;

namespace CuiGuang.Networking;

/// <summary>
/// KCP reliable ordered messages and raw framed unreliable datagrams over UDP.
/// For trusted direct connections, without authentication or encryption.
/// The connection exchange runs outside KCP and verifies the return path before allocating a conversation.
/// </summary>
public sealed class KcpTransport : INetworkTransport
{
    const int Mtu = 1200;
    const int HeaderSize = 17; // control frames only, shorter than a KCP segment header
    const int UnreliableHeaderSize = 8; // "CGU1" (4) + conversation (4)
    const int MaxUnreliablePayload = Mtu - UnreliableHeaderSize;
    const int MaxUnreliableQueue = 256;
    const uint ControlMagic = 0x314B4743;    // "CGK1" little-endian
    const uint UnreliableMagic = 0x31554743; // "CGU1" little-endian
    const int HandshakeMs = 10_000;
    const int MaxPending = 64;
    const int MaxPendingPerIp = 8;
    const int MaxHellosPerSecondPerIp = 24;
    const int MaxRateEntries = 256;
    const int MaxValidDatagramsPerPoll = 512;
    const int MaxInvalidDatagramsPerPoll = 2048;

    enum Control : byte { Hello = 1, Challenge, Confirm, Accept, Full, Close }
    readonly record struct Challenge(ulong Nonce, uint Conversation, long Created, long Expires);
    struct RateBucket
    {
        public long WindowStart;
        public int Count;
    }

    readonly Dictionary<IPEndPoint, Challenge> pending = [];
    readonly Dictionary<IPAddress, RateBucket> helloRates = [];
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
    public bool LanProfile { get; }
    public int Port { get; }

    public static KcpTransport Listen(int port = 31242, int capacity = 16, string bindAddress = "127.0.0.1", bool lanProfile = false)
    {
        if (capacity is < 1 or > NetworkLimits.MaxPlayers) throw new ArgumentOutOfRangeException(nameof(capacity));
        if (port is < 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        var ip = bindAddress.Equals("localhost", StringComparison.OrdinalIgnoreCase)
            ? IPAddress.Loopback : IPAddress.Parse(bindAddress);
        return new KcpTransport(new IPEndPoint(ip, port), capacity, lanProfile);
    }

    public static KcpTransport Connect(string host, int port = 31242, bool lanProfile = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        IPAddress address;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) address = IPAddress.Loopback;
        else if (IPAddress.TryParse(host, out var parsed)) address = parsed;
        else
        {
            var resolved = Dns.GetHostAddresses(host);
            address = resolved.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                ?? resolved.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6)
                ?? throw new SocketException((int)SocketError.HostNotFound);
        }
        return new KcpTransport(new IPEndPoint(address, port), 0, lanProfile);
    }

    KcpTransport(IPEndPoint endpoint, int capacity, bool lanProfile)
    {
        this.capacity = capacity;
        LanProfile = lanProfile;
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

    static IPAddress NormalizeIp(IPAddress address) =>
        address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;

    static uint NextConversation()
    {
        uint conv;
        do { conv = (uint)RandomNumberGenerator.GetInt32(1, int.MaxValue); }
        while (conv is ControlMagic or UnreliableMagic);
        return conv;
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
        byAddress[endpoint] = peer;
    }

    int ActivePeerCount()
    {
        int count = 0;
        foreach (var p in peers.Values)
            if (p.Reason == null) count++;
        return count;
    }

    bool AllowHello(IPAddress rawAddress, long now)
    {
        var ip = NormalizeIp(rawAddress);
        if (helloRates.TryGetValue(ip, out var bucket))
        {
            if (now - bucket.WindowStart >= 1000)
                bucket = new RateBucket { WindowStart = now, Count = 1 };
            else
            {
                if (bucket.Count >= MaxHellosPerSecondPerIp) return false;
                bucket.Count++;
            }
            helloRates[ip] = bucket;
            return true;
        }
        if (helloRates.Count >= MaxRateEntries)
        {
            IPAddress? oldestIp = null;
            long oldestWindow = long.MaxValue;
            foreach (var (key, value) in helloRates)
            {
                if (now - value.WindowStart >= 1000) helloRates.Remove(key);
                else if (value.WindowStart < oldestWindow) { oldestWindow = value.WindowStart; oldestIp = key; }
            }
            if (helloRates.Count >= MaxRateEntries && oldestIp != null) helloRates.Remove(oldestIp);
        }
        helloRates[ip] = new RateBucket { WindowStart = now, Count = 1 };
        return true;
    }

    bool TryIssueChallenge(IPEndPoint endpoint, ulong nonce, long now, out Challenge challenge)
    {
        if (pending.TryGetValue(endpoint, out challenge) && challenge.Nonce == nonce && challenge.Expires > now)
            return true;
        if (!AllowHello(endpoint.Address, now)) return false;

        var ip = NormalizeIp(endpoint.Address);
        int sameIp = 0;
        IPEndPoint? oldestOverall = null;
        long oldestCreated = long.MaxValue;
        foreach (var (ep, entry) in pending)
        {
            if (entry.Expires <= now) { pending.Remove(ep); continue; }
            if (!ep.Equals(endpoint) && NormalizeIp(ep.Address).Equals(ip)) sameIp++;
            if (entry.Created < oldestCreated) { oldestCreated = entry.Created; oldestOverall = ep; }
        }
        if (sameIp >= MaxPendingPerIp) return false;
        if (pending.Count >= MaxPending && !pending.ContainsKey(endpoint) && oldestOverall != null)
            pending.Remove(oldestOverall);

        challenge = new(nonce, NextConversation(), now, now + HandshakeMs);
        pending[endpoint] = challenge;
        return true;
    }

    bool HandleControl(IPEndPoint endpoint, ReadOnlySpan<byte> data, long now)
    {
        if (!data[..4].SequenceEqual("CGK1"u8)) return false;
        var kind = (Control)data[4];
        ulong nonce = BinaryPrimitives.ReadUInt64LittleEndian(data[5..]);
        uint session = BinaryPrimitives.ReadUInt32LittleEndian(data[13..]);
        if (byAddress.TryGetValue(endpoint, out var peer))
        {
            if (peer.Nonce == nonce && peer.Kcp.conv == session)
            {
                if (kind == Control.Close) peer.Reason = "对方已断开连接";
                else if (IsServer && kind == Control.Confirm) Signal(endpoint, Control.Accept, nonce, session);
                return true;
            }
            if (!IsServer || peer.Nonce == nonce) return false;
            // Allow a restarted client on the same NAT/endpoint to replace a stale peer after return-path verification.
            if (kind == Control.Hello && session == 0)
            {
                if (!TryIssueChallenge(endpoint, nonce, now, out var replacement)) return false;
                Signal(endpoint, Control.Challenge, nonce, replacement.Conversation);
                return true;
            }
            if (kind == Control.Confirm && pending.TryGetValue(endpoint, out var confirmed) &&
                confirmed.Nonce == nonce && confirmed.Conversation == session && confirmed.Expires > now)
            {
                pending.Remove(endpoint);
                peer.Reason ??= "对方已重新连接";
                peer.Replaced = true;
                byAddress.Remove(endpoint);
                Open(endpoint, nonce, session);
                Signal(endpoint, Control.Accept, nonce, session);
                return true;
            }
            return false;
        }
        if (!IsServer)
        {
            if (nonce != clientNonce || conversation != 0 && session != conversation) return false;
            if (kind == Control.Full) { error = "KCP 房间已满"; return true; }
            if (session == 0) return false;
            if (kind == Control.Challenge)
            {
                conversation = session;
                nextHello = now + 250;
                Signal(endpoint, Control.Confirm, nonce, session);
                return true;
            }
            if (kind == Control.Accept && session == conversation) { Open(endpoint, nonce, session); return true; }
            if (kind == Control.Close) { error = "KCP 主机已停止"; return true; }
            return false;
        }
        if (kind is not (Control.Hello or Control.Confirm)) return false;
        if (ActivePeerCount() >= capacity)
        {
            if (AllowHello(endpoint.Address, now)) Signal(endpoint, Control.Full, nonce, session);
            return false;
        }
        if (kind == Control.Hello && session == 0)
        {
            if (!TryIssueChallenge(endpoint, nonce, now, out var challenge)) return false;
            Signal(endpoint, Control.Challenge, nonce, challenge.Conversation);
            return true;
        }
        if (kind == Control.Confirm && pending.TryGetValue(endpoint, out var found) &&
            found.Nonce == nonce && found.Expires > now && found.Conversation == session)
        {
            pending.Remove(endpoint);
            Open(endpoint, nonce, session);
            Signal(endpoint, Control.Accept, nonce, session);
            return true;
        }
        return false;
    }

    void Receive(long now)
    {
        int valid = 0, invalid = 0;
        while (valid < MaxValidDatagramsPerPoll && invalid < MaxInvalidDatagramsPerPoll &&
            error == null && socket.Poll(0, SelectMode.SelectRead))
        {
            EndPoint from = socket.LocalEndPoint!;
            int count;
            try { count = socket.ReceiveFrom(buffer, SocketFlags.None, ref from); }
            catch (SocketException e) when (Transient(e)) { continue; }
            if (from is not IPEndPoint endpoint || server != null && !server.Equals(endpoint)) { invalid++; continue; }
            var packet = buffer.AsSpan(0, count);
            if (count == HeaderSize && packet[..4].SequenceEqual("CGK1"u8))
            {
                if (HandleControl(endpoint, packet, now)) valid++;
                else invalid++;
            }
            else if (count > UnreliableHeaderSize && count <= Mtu && packet[..4].SequenceEqual("CGU1"u8))
            {
                uint conv = BinaryPrimitives.ReadUInt32LittleEndian(packet[4..]);
                if (byAddress.TryGetValue(endpoint, out var peer) && peer.Reason == null && peer.Kcp.conv == conv)
                {
                    peer.LastReceived = now;
                    peer.EnqueueUnreliable(packet[UnreliableHeaderSize..].ToArray());
                    valid++;
                }
                else invalid++;
            }
            else if (count is >= 24 and <= Mtu && byAddress.TryGetValue(endpoint, out var peer) &&
                peer.Reason == null && BinaryPrimitives.ReadUInt32LittleEndian(packet) == peer.Kcp.conv)
            {
                if (peer.Kcp.Input(packet) < 0) peer.Reason = "无效的 KCP 数据段";
                valid++;
            }
            else invalid++;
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
            // Process closing/replaced peers before new peers so Disconnect precedes reconnect Connected.
            foreach (var peer in peers.Values)
                if (peer.Reason != null) frame.Add(peer);
            foreach (var peer in peers.Values)
                if (peer.Reason == null) frame.Add(peer);
            var clock = DateTimeOffset.FromUnixTimeMilliseconds(now);
            foreach (var peer in frame)
            {
                if (disposed) break;
                if (!peer.Ready && peer.Reason == null)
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
                for (int i = 0; i < 128 && !disposed && peer.Reason == null && peer.TryDequeueUnreliable(out var datagram); ++i)
                    dispatch(new(NetworkEventKind.Data, peer.Id, datagram));
                if (disposed) break;
                if (now - peer.LastReceived >= 30_000) peer.Reason ??= "KCP 接收超时";
                if (peer.Reason == null) peer.Kcp.Update(clock);
                else
                {
                    Close(peer);
                    peers.Remove(peer.Id);
                    if (byAddress.TryGetValue(peer.Address, out var mapped) && ReferenceEquals(mapped, peer))
                        byAddress.Remove(peer.Address);
                    if (!IsServer) Dispose();
                    if (peer.Ready) dispatch(new(NetworkEventKind.Disconnected, peer.Id, Reason: peer.Reason));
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
        if (!peers.TryGetValue(peer, out var link) || link.Reason != null) return;
        if (mode == DeliveryMode.Unreliable && payload.Length <= MaxUnreliablePayload)
        {
            Span<byte> datagram = stackalloc byte[UnreliableHeaderSize + payload.Length];
            "CGU1"u8.CopyTo(datagram);
            BinaryPrimitives.WriteUInt32LittleEndian(datagram[4..], link.Kcp.conv);
            payload.CopyTo(datagram[UnreliableHeaderSize..]);
            Transmit(link.Address, datagram);
            return;
        }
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
        if (!peer.Replaced) Signal(peer.Address, Control.Close, peer.Nonce, peer.Kcp.conv);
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
        helloRates.Clear();
        socket.Dispose();
    }

    sealed class Peer : IKcpCallback
    {
        readonly KcpTransport owner;
        readonly Queue<byte[]> unreliableIncoming = [];
        public readonly ulong Id, Nonce;
        public readonly IPEndPoint Address;
        public readonly PoolSegManager.Kcp Kcp;
        public bool Ready;
        public bool Replaced;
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
            // Congestion control enabled by default (nc=0); opt-in LanProfile disables it (nc=1).
            Kcp.NoDelay(1, 10, 2, owner.LanProfile ? 1 : 0);
        }

        public void EnqueueUnreliable(byte[] data)
        {
            if (unreliableIncoming.Count >= MaxUnreliableQueue) unreliableIncoming.Dequeue();
            unreliableIncoming.Enqueue(data);
        }

        public bool TryDequeueUnreliable(out byte[] data) => unreliableIncoming.TryDequeue(out data!);

        public void Output(IMemoryOwner<byte> buffer, int length)
        {
            using (buffer) owner.Transmit(Address, buffer.Memory.Span[..length]);
        }
    }
}

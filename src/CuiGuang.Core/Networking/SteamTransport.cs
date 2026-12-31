using System.Buffers.Binary;
using System.Globalization;
using Steamworks;

namespace CuiGuang.Networking;

/// <summary>
/// One friends-only Steam lobby per process. The lobby owner hosts the game.
/// Host and Join are asynchronous. Pump Poll on the game thread, including while waiting for an invite.
/// </summary>
public sealed class SteamTransport : INetworkTransport
{
    // SteamNetworkingMessages has no peer-open/peer-close notification. A short handshake
    // binds the ordered channel to this lobby, and heartbeats detect silent departures.
    enum Kind : byte { Hello = 1, Welcome, Data, Ping, Bye }
    const int Header = sizeof(ulong) + sizeof(byte);
    internal const int MaxMessage = Header + NetworkLimits.MaxPacketSize;
    const int TimeoutMs = 30_000;
    readonly ISteamApi api;
    readonly int capacity;
    readonly Queue<NetworkEvent> events = [];
    readonly Dictionary<ulong, long> peers = [];
    readonly HashSet<ulong> denied = [];
    HashSet<ulong> members = [];
    ulong joining, owner;
    long deadline, nextPing;
    bool polling, disposed, ended;

    public bool IsServer => capacity > 0;
    public ulong LobbyId { get; private set; }

    /// <summary>Optional before graphics startup on the game thread. Dispose at process exit.</summary>
    public static IDisposable PrepareOverlay(uint appId) => SteamApi.Prepare(appId);

    /// <param name="capacity">Includes the host player.</param>
    public static SteamTransport Host(uint appId, int capacity = 16)
    {
        if (capacity is < 1 or > NetworkLimits.MaxPlayers) throw new ArgumentOutOfRangeException(nameof(capacity));
        return new(new SteamApi(), appId, capacity, 0);
    }

    public static SteamTransport Join(uint appId, ulong lobbyId)
    {
        if (!IsLobby(lobbyId)) throw new ArgumentException("请填写有效的 Steam 房间 ID。", nameof(lobbyId));
        return new(new SteamApi(), appId, 0, lobbyId);
    }

    /// <summary>Handle a Steam launch invitation or wait for the user to accept one in game.</summary>
    public static SteamTransport WaitForInvite(uint appId) => new(new SteamApi(), appId, 0, 0);

    static bool IsLobby(ulong id) => new CSteamID(id).IsValid() && new CSteamID(id).IsLobby();

    /// <summary>Read Steam's +connect_lobby launch argument. Returns zero for an ordinary launch.</summary>
    public static ulong ParseLaunchLobby(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        int i = Array.IndexOf(args, "+connect_lobby");
        if (i < 0) return 0;
        if (i + 1 >= args.Length || !ulong.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture,
            out ulong id) || !IsLobby(id)) throw new ArgumentException("Steam 启动参数 +connect_lobby 无效。", nameof(args));
        return id;
    }

    internal SteamTransport(ISteamApi api, uint appId, int capacity, ulong lobbyId)
    {
        if (appId == 0) throw new ArgumentOutOfRangeException(nameof(appId), "请设置游戏的 Steam App ID。");
        this.api = api;
        this.capacity = capacity;
        try
        {
            api.Initialize(this, appId);
            if (IsServer)
            {
                deadline = Environment.TickCount64 + TimeoutMs;
                api.CreateLobby(capacity);
            }
            else Invited(lobbyId != 0 ? lobbyId : api.LaunchLobby());
        }
        catch { api.Dispose(); throw; }
    }

    /// <summary>Opens the Steam overlay. The player chooses the recipient and sends the invitation.</summary>
    public void InviteFriends()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (!IsServer || LobbyId == 0 || ended) throw new InvalidOperationException("请等主机创建 Steam 房间后再邀请好友。");
        api.Invite();
    }

    internal void Invited(ulong id)
    {
        if (IsServer || LobbyId != 0 || joining != 0 || ended || !IsLobby(id)) return;
        joining = id;
        deadline = Environment.TickCount64 + TimeoutMs;
        api.JoinLobby(id);
    }

    internal void LobbyChanged(ulong id, ulong host, HashSet<ulong> current)
    {
        if (ended) return;
        if (host == 0 || !current.Contains(api.UserId) || !current.Contains(host) ||
            (api.UserId == host) != IsServer || (!IsServer && joining != id) ||
            (LobbyId != 0 && (LobbyId != id || owner != host)))
        {
            Fail("Steam 房主已离开或房间成员身份已变更。");
            return;
        }
        bool first = LobbyId == 0;
        LobbyId = id;
        owner = host;
        members = current;
        denied.IntersectWith(members);
        foreach (ulong peer in peers.Keys.ToArray())
            if (!members.Contains(peer)) Drop(peer, "玩家已离开 Steam 房间。");
        if (first)
        {
            if (IsServer) deadline = 0;
            else Write(owner, Kind.Hello);
        }
    }

    internal bool Accepts(ulong remote) => !ended && LobbyId != 0 && remote != 0 && remote != api.UserId &&
        members.Contains(remote) && !denied.Contains(remote) && (IsServer || remote == owner);

    internal void Received(ulong remote, ReadOnlySpan<byte> packet)
    {
        if (!Accepts(remote)) return;
        if (packet.Length is < Header or > MaxMessage) { Drop(remote, "Steam 消息长度无效。"); return; }
        if (BinaryPrimitives.ReadUInt64LittleEndian(packet) != LobbyId) return;
        var kind = (Kind)packet[Header - 1];
        if ((kind == Kind.Data) != (packet.Length > Header)) { Drop(remote, "Steam 消息格式无效。"); return; }
        if (!peers.ContainsKey(remote))
        {
            if (kind != (IsServer ? Kind.Hello : Kind.Welcome) || (IsServer && peers.Count >= capacity - 1))
            {
                Drop(remote, "Steam 握手失败或房间已满。");
                return;
            }
            if (IsServer && !Write(remote, Kind.Welcome)) return;
            deadline = 0;
            peers.Add(remote, Environment.TickCount64);
            events.Enqueue(new(NetworkEventKind.Connected, IsServer ? remote : 0));
            return;
        }
        peers[remote] = Environment.TickCount64;
        switch (kind)
        {
            case Kind.Ping: break;
            case Kind.Bye: Drop(remote, "对方已断开 Steam 联机。"); break;
            case Kind.Data:
                events.Enqueue(new(NetworkEventKind.Data, IsServer ? remote : 0, packet[Header..].ToArray()));
                break;
            default: Drop(remote, "Steam 消息类型无效。"); break;
        }
    }

    bool Write(ulong remote, Kind kind, ReadOnlySpan<byte> data = default, DeliveryMode mode = DeliveryMode.Reliable)
    {
        var packet = new byte[Header + data.Length];
        BinaryPrimitives.WriteUInt64LittleEndian(packet, LobbyId);
        packet[Header - 1] = (byte)kind;
        data.CopyTo(packet.AsSpan(Header));
        if (api.Send(remote, packet, mode)) return true;
        // A dropped pose is recovered by the next snapshot or reliable rest confirmation.
        // Reliable control messages and the heartbeat still detect a lost connection.
        if (mode == DeliveryMode.Reliable) Drop(remote, "Steam 发送失败。");
        return false;
    }

    public void Send(ulong peer, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        Send(peer, payload.AsSpan(), DeliveryMode.Reliable);
    }

    public void Send(ulong peer, ReadOnlySpan<byte> payload, DeliveryMode mode = DeliveryMode.Reliable)
    {
        if (payload.Length is < 1 or > NetworkLimits.MaxPacketSize) throw new ArgumentOutOfRangeException(nameof(payload));
        ulong remote = IsServer ? peer : owner;
        if (!ended && (IsServer || peer == 0) && peers.ContainsKey(remote)) Write(remote, Kind.Data, payload, mode);
    }

    public void Disconnect(ulong peer)
    {
        ulong remote = IsServer ? peer : owner;
        if (!ended && (IsServer || peer == 0) && peers.ContainsKey(remote) && Write(remote, Kind.Bye))
            Drop(remote, "本机已关闭 Steam 连接。");
    }

    internal void Drop(ulong remote, string reason)
    {
        if (ended || remote == 0 || (!peers.ContainsKey(remote) && !Accepts(remote))) return;
        if (members.Contains(remote)) denied.Add(remote);
        api.Close(remote);
        if (peers.Remove(remote)) events.Enqueue(new(NetworkEventKind.Disconnected, IsServer ? remote : 0, Reason: reason));
        else if (!IsServer) Fail(reason);
        if (!IsServer) ended = true;
    }

    internal void Fail(string reason)
    {
        if (ended) return;
        ended = true;
        events.Clear();
        events.Enqueue(new(NetworkEventKind.Error, 0, Reason: reason));
    }

    public void Poll(Action<NetworkEvent> dispatch)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        if (disposed) return;
        if (polling) throw new InvalidOperationException("Steam Poll 不可重入。");
        polling = true;
        try
        {
            if (!ended) api.Poll();
            long now = Environment.TickCount64;
            if (deadline != 0 && now >= deadline) Fail("Steam 房间或联机握手超时。");
            if (!ended && now >= nextPing)
            {
                nextPing = now + 4_000;
                foreach (ulong peer in peers.Keys.ToArray())
                    if (now - peers[peer] >= TimeoutMs) Drop(peer, "Steam 连接超时。");
                    else Write(peer, Kind.Ping);
            }
            // Never enter game code or shut Steam down from inside a native callback.
            while (events.TryDequeue(out var message))
            {
                if (message.Kind is NetworkEventKind.Connected or NetworkEventKind.Data &&
                    !peers.ContainsKey(IsServer ? message.Peer : owner)) continue;
                if (ended && events.Count == 0) Dispose();
                dispatch(message);
            }
        }
        finally { polling = false; }
    }

    public void Dispose()
    {
        if (disposed) return;
        ended = disposed = true;
        events.Clear();
        try
        {
            foreach (ulong peer in members)
                if (peer != api.UserId && (IsServer || peer == owner)) api.Close(peer);
        }
        finally
        {
            peers.Clear();
            LobbyId = 0;
            api.Dispose();
        }
    }
}

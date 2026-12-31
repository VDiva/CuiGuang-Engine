using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.Networking;

/// <summary>One session per PlaySession. All state and callbacks, including host loopback, run on the game thread.</summary>
public sealed partial class NetworkManager
{
    enum Message : byte { Hello = 1, Welcome, Room, Ready, Spawn, State, Destroy, Command, Rpc, Ping }
    // Keep existing games on CGN2. CGN3 adds an optional local pose after the world pose.
    uint Protocol => SyncPlatformParents ? 0x334E4743u : 0x324E4743u;
    const int MaxSpawnsPerTick = 64;
    const int MaxSpawnBytesPerTick = 256 * 1024;
    const int MaxDestroysPerTick = 64;
    const int PoseOnlyStateLength = sizeof(double) + 9 * sizeof(float);
    bool IsPoseLength(long size) => SyncPlatformParents
        ? size is PoseOnlyStateLength + sizeof(uint) or PoseOnlyStateLength + sizeof(uint) + 9 * sizeof(float)
        : size == PoseOnlyStateLength;

    sealed class Connection
    {
        public uint Player;
        public long Accepted = Environment.TickCount64;
        public long Window = Environment.TickCount64;
        public int Requests;
        public readonly HashSet<uint> KnownObjects = [];
        public readonly Queue<uint> PendingSpawns = [];
        public readonly HashSet<uint> PendingSpawnSet = [];
        public readonly Queue<uint> PendingDestroys = [];
        public int TickDestroys;
        public int TickSpawns;
        public int TickSpawnBytes;

        public void EnqueueSpawn(uint netId)
        {
            if (!KnownObjects.Contains(netId) && PendingSpawnSet.Add(netId))
                PendingSpawns.Enqueue(netId);
        }

        public void CancelSpawn(uint netId) => PendingSpawnSet.Remove(netId);
    }

    readonly PlaySession session;
    readonly Dictionary<ulong, Connection> peers = [];
    readonly Dictionary<uint, bool> players = [];
    readonly Dictionary<uint, NetworkIdentity> objects = [];
    readonly Dictionary<uint, Vector3> observerPositions = [];
    uint nextPlayer, nextId;
    long nextPing;
    float elapsed;
    double serverTime;
    int capacity;
    bool stopping;
    bool filteredLastTick;
    string? playerPrefab;
    bool syncPlatformParents;
    int stateSendRate = 20;
    Vector3? joinCheckpoint;

    internal NetworkManager(PlaySession game)
    {
        session = game;
        Room = new(this, players.AsReadOnly());
        Objects = objects.AsReadOnly();
    }

    public INetworkTransport? Transport { get; private set; }
    public bool Active => Transport != null;
    public bool IsServer => Transport?.IsServer == true;
    public bool IsClient { get; private set; }
    public uint LocalPlayerId { get; private set; }
    public NetworkRoomManager Room { get; }
    public IReadOnlyDictionary<uint, NetworkIdentity> Objects { get; }
    public NetworkIdentity? LocalPlayer => objects.Values.FirstOrDefault(x => x.IsPlayer && x.IsOwned);
    public string? LastError { get; private set; }
    public string GameKey { get; set; } = "CuiGuang";
    /// <summary>Enable on both peers before connecting to synchronize direct network parents and local poses (CGN3).</summary>
    public bool SyncPlatformParents
    {
        get => syncPlatformParents;
        set
        {
            if (Active && value != syncPlatformParents) throw new InvalidOperationException("请在联机前选择平台同步模式。");
            syncPlatformParents = value;
        }
    }
    /// <summary>Maximum server state broadcasts per simulated second, bounded by Step frequency. Default is 20 Hz.</summary>
    public int StateSendRate
    {
        get => stateSendRate;
        set => stateSendRate = value > 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    /// <summary>Keep the running room, registered templates and spawned actors during local scene changes.</summary>
    public bool KeepAliveOnSceneLoad { get; set; }
    /// <summary>Server-selected world position for new and returning players. Null uses the prefab spawn point.</summary>
    public Vector3? JoinCheckpoint
    {
        get => joinCheckpoint;
        set
        {
            if (Active && !IsServer) throw new InvalidOperationException("只有服务端可以设置加入安全点。");
            if (value is { } p && (!float.IsFinite(p.X) || !float.IsFinite(p.Y) || !float.IsFinite(p.Z)))
                throw new ArgumentOutOfRangeException(nameof(value));
            joinCheckpoint = value;
        }
    }
    /// <summary>Optional AOI distance culling radius in world units (values &lt;= 0 disable distance culling).</summary>
    public float InterestRadius { get; set; }
    /// <summary>Optional custom server-side AOI visibility predicate (playerId, identity) =&gt; visible.</summary>
    public Func<uint, NetworkIdentity, bool>? InterestFilter { get; set; }
    public event Action<uint>? PlayerJoined;
    public event Action<uint>? PlayerLeft;
    public event Action<string>? Disconnected;

    bool HasAoi => InterestRadius > 0 || InterestFilter != null;

    public void StartHost(INetworkTransport server, string? playerPrefab = null, int capacity = 16) =>
        Start(server, true, true, playerPrefab, capacity);
    public void StartServer(INetworkTransport server, string? playerPrefab = null, int capacity = 16) =>
        Start(server, true, false, playerPrefab, capacity);
    public void StartClient(INetworkTransport client) => Start(client, false, true, null, NetworkLimits.MaxPlayers);

    void Start(INetworkTransport transport, bool server, bool client, string? prefab, int limit)
    {
        ArgumentNullException.ThrowIfNull(transport);
        if (ReferenceEquals(transport, Transport)) throw new InvalidOperationException("该传输已在运行。");
        try
        {
            if (Active || stopping) throw new InvalidOperationException("请先停止当前联机。");
            if (transport.IsServer != server) throw new ArgumentException("传输角色不匹配。");
            if (limit is < 1 or > NetworkLimits.MaxPlayers) throw new ArgumentOutOfRangeException(nameof(limit));
            if (prefab != null && !factories.ContainsKey(prefab)) throw new ArgumentException("未注册玩家预制体 " + prefab);
            ArgumentException.ThrowIfNullOrWhiteSpace(GameKey);
            Transport = transport;
            IsClient = client;
            capacity = limit;
            playerPrefab = prefab;
            LastError = null;
            elapsed = 0;
            serverTime = 0;
            nextPing = Environment.TickCount64 + 3000;
            if (server && client)
            {
                LocalPlayerId = ++nextPlayer;
                Join(LocalPlayerId);
            }
        }
        catch
        {
            if (ReferenceEquals(transport, Transport)) Stop();
            else transport.Dispose();
            throw;
        }
    }

    internal void Poll()
    {
        if (config != null) { Controls(); Status(); }
        if (!Active) return;
        try
        {
            Transport!.Poll(Dispatch);
            if (!Active) return;
            var now = Environment.TickCount64;
            foreach (var (id, link) in peers)
                if (link.Player == 0 && now - link.Accepted > 10000) Transport!.Disconnect(id);
            if (now >= nextPing)
            {
                nextPing = now + 3000;
                if (IsServer) Broadcast([(byte)Message.Ping]);
                else if (LocalPlayerId != 0) Transport!.Send(0, [(byte)Message.Ping]);
            }
        }
        catch (Exception ex) { Fail(ex.GetBaseException().Message); }
    }

    internal void Flush(float dt)
    {
        if (!IsServer) return;
        serverTime += dt;
        elapsed += dt;
        float interval = 1f / StateSendRate;
        if (elapsed < interval) return;
        elapsed %= interval;
        try
        {
            // 1. Destroy objects removed from the scene.
            foreach (var identity in objects.Values.ToArray())
            {
                if (!session.Scene.Objects.Contains(identity.Actor))
                    Destroy(identity);
            }

            // 2. Broadcast state deltas to peers that already know each object, then commit baselines.
            foreach (var identity in objects.Values.ToArray())
            {
                if (!identity.Spawned) continue;
                FlushObjectState(identity);
            }

            // 3. Reconcile once more when filtering is turned off, so hidden actors return.
            if (HasAoi || filteredLastTick)
            {
                filteredLastTick = HasAoi;
                RefreshObservers();
                foreach (var (peerId, connection) in peers.ToArray())
                {
                    if (connection.Player == 0) continue;
                    foreach (uint knownId in connection.KnownObjects.ToArray())
                    {
                        if (!objects.TryGetValue(knownId, out var actor) || !IsInterested(connection.Player, actor, currentlyKnown: true))
                        {
                            connection.KnownObjects.Remove(knownId);
                            if (actor != null) SendOrQueueDestroy(peerId, connection, knownId);
                        }
                    }
                    foreach (var actor in objects.Values)
                    {
                        if (!actor.Spawned || connection.KnownObjects.Contains(actor.NetId)) continue;
                        if (IsInterested(connection.Player, actor, currentlyKnown: false))
                            connection.EnqueueSpawn(actor.NetId);
                    }
                }
            }

            // 4. Pace initial late-join and newly-entered AOI spawns smoothly across ticks.
            foreach (var (peerId, connection) in peers.ToArray())
            {
                // Drain removals before spawning replacements. A player may leave
                // and re-enter the same AOI while its old objects are still queued.
                while (connection.TickDestroys < MaxDestroysPerTick && connection.PendingDestroys.TryDequeue(out uint old))
                {
                    Transport!.Send(peerId, Packet(Message.Destroy, w => w.Write(old)));
                    connection.TickDestroys++;
                }
                connection.TickDestroys = 0;
                // Immediate spawns (including the joining player's avatar) and
                // queued snapshots share the same per-peer network tick budget.
                if (connection.Player != 0 && connection.PendingDestroys.Count == 0 && connection.PendingSpawns.Count != 0)
                    FlushPendingSpawns(peerId, connection);
                connection.TickSpawns = 0;
                connection.TickSpawnBytes = 0;
            }
        }
        catch (Exception ex) { Fail(ex.GetBaseException().Message); }
    }

    void RefreshObservers()
    {
        observerPositions.Clear();
        if (InterestRadius <= 0) return;
        foreach (var obj in objects.Values)
            if (obj.IsPlayer && obj.OwnerId != 0) observerPositions[obj.OwnerId] = obj.Actor.WorldPosition;
    }

    bool IsInterested(uint playerId, NetworkIdentity identity, bool currentlyKnown)
    {
        if (!HasAoi || identity.OwnerId == playerId) return true;
        if (InterestFilter != null && !InterestFilter(playerId, identity)) return false;
        if (InterestRadius > 0 && observerPositions.TryGetValue(playerId, out var pos))
        {
            float radius = currentlyKnown ? InterestRadius * 1.1f : InterestRadius;
            if (Vector3.DistanceSquared(pos, identity.Actor.WorldPosition) > radius * radius) return false;
        }
        return true;
    }

    bool HasKnownPeers(uint netId)
    {
        foreach (var connection in peers.Values)
            if (connection.Player != 0 && connection.KnownObjects.Contains(netId)) return true;
        return false;
    }

    void FlushPendingSpawns(ulong peerId, Connection connection)
    {
        int sentCount = connection.TickSpawns, sentBytes = connection.TickSpawnBytes;
        while (sentCount < MaxSpawnsPerTick && sentBytes < MaxSpawnBytesPerTick && connection.PendingSpawns.Count > 0)
        {
            uint netId = connection.PendingSpawns.Peek();
            if (!connection.PendingSpawnSet.Contains(netId) || !objects.TryGetValue(netId, out var actor) ||
                !actor.Spawned || connection.KnownObjects.Contains(netId))
            {
                connection.PendingSpawns.Dequeue();
                connection.PendingSpawnSet.Remove(netId);
                continue;
            }
            if (!IsInterested(connection.Player, actor, currentlyKnown: false))
            {
                connection.PendingSpawns.Dequeue();
                connection.PendingSpawnSet.Remove(netId);
                continue;
            }
            var packet = WriteSpawn(actor);
            if (sentCount > 0 && sentBytes + packet.Length > MaxSpawnBytesPerTick) break;
            connection.PendingSpawns.Dequeue();
            connection.PendingSpawnSet.Remove(netId);
            Transport!.Send(peerId, packet);
            connection.KnownObjects.Add(netId);
            sentCount++;
            sentBytes += packet.Length;
        }
    }

    static byte[] Packet(Message kind, Action<BinaryWriter> write)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((byte)kind);
        write(writer);
        if (buffer.Length > NetworkLimits.MaxPacketSize) throw new InvalidOperationException("网络包超过 64 KiB。");
        return buffer.ToArray();
    }

    void Broadcast(byte[] packet, DeliveryMode mode = DeliveryMode.Reliable)
    {
        foreach (var (id, connection) in peers)
        {
            if (connection.Player == 0) continue;
            if (mode == DeliveryMode.Reliable) Transport!.Send(id, packet);
            else Transport!.Send(id, packet, mode);
        }
    }

    void BroadcastForObject(uint netId, byte[] packet, DeliveryMode mode = DeliveryMode.Reliable)
    {
        foreach (var (id, connection) in peers)
        {
            if (connection.Player == 0 || !connection.KnownObjects.Contains(netId)) continue;
            if (mode == DeliveryMode.Reliable) Transport!.Send(id, packet);
            else Transport!.Send(id, packet, mode);
        }
    }

    void BroadcastSpawn(NetworkIdentity identity)
    {
        if (HasAoi && identity.IsPlayer && identity.OwnerId != 0)
            observerPositions[identity.OwnerId] = identity.Actor.WorldPosition;
        byte[]? packet = null;
        foreach (var (id, connection) in peers)
        {
            if (connection.Player == 0 || connection.KnownObjects.Contains(identity.NetId)) continue;
            if (!IsInterested(connection.Player, identity, currentlyKnown: false)) continue;
            if (connection.PendingDestroys.Count > 0 || connection.PendingSpawns.Count > 0 || connection.TickSpawns >= MaxSpawnsPerTick ||
                connection.TickSpawnBytes >= MaxSpawnBytesPerTick)
            {
                connection.EnqueueSpawn(identity.NetId);
                continue;
            }
            packet ??= WriteSpawn(identity);
            if (connection.TickSpawns > 0 && connection.TickSpawnBytes + packet.Length > MaxSpawnBytesPerTick)
            {
                connection.EnqueueSpawn(identity.NetId);
                continue;
            }
            Transport!.Send(id, packet);
            connection.KnownObjects.Add(identity.NetId);
            connection.TickSpawns++;
            connection.TickSpawnBytes += packet.Length;
        }
    }

    void SendOrQueueDestroy(ulong peerId, Connection connection, uint netId)
    {
        if (connection.PendingDestroys.Count > 0 || connection.TickDestroys >= MaxDestroysPerTick)
            connection.PendingDestroys.Enqueue(netId);
        else
        {
            Transport!.Send(peerId, Packet(Message.Destroy, w => w.Write(netId)));
            connection.TickDestroys++;
        }
    }

    void BroadcastDestroy(uint netId)
    {
        foreach (var (id, connection) in peers)
        {
            if (connection.Player == 0) continue;
            connection.CancelSpawn(netId);
            if (!connection.KnownObjects.Remove(netId)) continue;
            SendOrQueueDestroy(id, connection, netId);
        }
    }

    void Dispatch(NetworkEvent e)
    {
        if (!Active) return;
        if (e.Kind == NetworkEventKind.Error) { Fail(e.Reason ?? "传输失败。"); return; }
        if (e.Kind == NetworkEventKind.Disconnected)
        {
            if (!IsServer) Fail(e.Reason ?? "与主机断开。");
            else Leave(e.Peer);
            return;
        }
        if (e.Kind == NetworkEventKind.Connected)
        {
            if ((e.Peer != 0) != IsServer || peers.Count >= capacity || !peers.TryAdd(e.Peer, new()))
            {
                Transport!.Disconnect(e.Peer);
                return;
            }
            if (!IsServer) Transport!.Send(0, Packet(Message.Hello, w => { w.Write(Protocol); Wire.Text(w, GameKey); }));
            return;
        }
        if (!peers.TryGetValue(e.Peer, out var link)) return;
        try
        {
            if (e.Payload is not { Length: > 0 and <= NetworkLimits.MaxPacketSize }) throw new InvalidDataException();
            using var reader = new BinaryReader(new MemoryStream(e.Payload, writable: false));
            var message = (Message)reader.ReadByte();
            if (IsServer)
            {
                long now = Environment.TickCount64;
                if (now - link.Window >= 1000) { link.Requests = 0; link.Window = now; }
                if (++link.Requests > 256) throw new InvalidDataException("请求过于频繁。");
            }
            if (link.Player == 0)
            {
                Handshake(e.Peer, link, message, reader);
                return;
            }
            switch (message)
            {
                case Message.Ping: Wire.End(reader); break;
                case Message.Ready when IsServer:
                    bool ready = Wire.Boolean(reader);
                    Wire.End(reader);
                    Ready(link.Player, ready);
                    break;
                case Message.Room when !IsServer: ReadRoom(reader); break;
                case Message.Spawn when !IsServer: ReadSpawn(reader); break;
                case Message.State when !IsServer:
                    uint targetId = reader.ReadUInt32();
                    byte flags = reader.ReadByte();
                    if (!objects.TryGetValue(targetId, out var target))
                    {
                        // Ignore stale unreliable pose datagrams arriving after Destroy/AOI despawn.
                        if (flags == 1 && IsPoseLength(reader.BaseStream.Length - reader.BaseStream.Position))
                            break;
                        throw new InvalidDataException();
                    }
                    ReadStateDelta(target, flags, reader);
                    break;
                case Message.Destroy when !IsServer:
                    uint id = reader.ReadUInt32();
                    Wire.End(reader);
                    if (!objects.TryGetValue(id, out var old)) throw new InvalidDataException();
                    Remove(old);
                    break;
                case Message.Command when IsServer: ReceiveCall(reader, true, link.Player); break;
                case Message.Rpc when !IsServer: ReceiveCall(reader, false, 0); break;
                default: throw new InvalidDataException("消息方向或类型错误。");
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or ArgumentException)
        {
            var reason = "联机协议不匹配或消息无效 · " + ex.Message;
            if (!IsServer) Fail(reason);
            else
            {
                Debug.Log(reason);
                Transport!.Disconnect(e.Peer);
                Leave(e.Peer);
            }
        }
    }

    void Handshake(ulong peer, Connection link, Message message, BinaryReader reader)
    {
        if (message != (IsServer ? Message.Hello : Message.Welcome) || reader.ReadUInt32() != Protocol ||
            Wire.Text(reader) != GameKey) throw new InvalidDataException("游戏或版本不一致。");
        if (!IsServer)
        {
            uint player = reader.ReadUInt32();
            Wire.End(reader);
            if (player == 0) throw new InvalidDataException();
            link.Player = LocalPlayerId = player;
            return;
        }
        Wire.End(reader);
        if (players.Count >= capacity || (Room.Started && !Room.AllowLateJoin))
            throw new InvalidDataException("房间已满或已经开始。");
        uint assigned = checked(++nextPlayer);
        Transport!.Send(peer, Packet(Message.Welcome, w =>
        {
            w.Write(Protocol);
            Wire.Text(w, GameKey);
            w.Write(assigned);
        }));
        link.Player = assigned;
        // Join spawns the player's own avatar first (establishing AOI observer position), then enqueue existing objects
        // into the per-peer paced spawn queue so large rooms never overflow the 512-packet transport send queue.
        Join(assigned);
        RefreshObservers();
        foreach (var actor in objects.Values)
        {
            if (!actor.Spawned || link.KnownObjects.Contains(actor.NetId)) continue;
            if (IsInterested(assigned, actor, currentlyKnown: false))
                link.EnqueueSpawn(actor.NetId);
        }
    }

    void Join(uint player)
    {
        players.Add(player, false);
        PublishRoom();
        if (playerPrefab != null) SpawnInternal(playerPrefab, player, true, JoinCheckpoint);
        PlayerJoined?.Invoke(player);
    }

    void Leave(ulong peer)
    {
        if (!peers.Remove(peer, out var link) || !players.Remove(link.Player)) return;
        foreach (var obj in objects.Values.Where(o => o.OwnerId == link.Player).ToArray()) Destroy(obj);
        PublishRoom();
        PlayerLeft?.Invoke(link.Player);
    }

    internal void Ready(uint player, bool value)
    {
        if (player == 0 || !players.TryGetValue(player, out bool old)) throw new InvalidOperationException("尚未加入房间。");
        if (Room.Started || old == value && IsServer) return;
        if (!IsServer) Transport!.Send(0, Packet(Message.Ready, w => w.Write(value)));
        else { players[player] = value; PublishRoom(); }
    }

    internal void PublishRoom()
    {
        Broadcast(Packet(Message.Room, w =>
        {
            w.Write(Room.Started);
            w.Write((byte)players.Count);
            foreach (var (id, ready) in players) { w.Write(id); w.Write(ready); }
        }));
    }

    void ReadRoom(BinaryReader reader)
    {
        Room.Started = Wire.Boolean(reader);
        int count = reader.ReadByte();
        if (count is < 1 or > NetworkLimits.MaxPlayers) throw new InvalidDataException();
        var old = players.Keys.ToHashSet();
        players.Clear();
        for (int i = 0; i < count; i++)
        {
            uint id = reader.ReadUInt32();
            if (id == 0 || !players.TryAdd(id, Wire.Boolean(reader))) throw new InvalidDataException();
        }
        Wire.End(reader);
        if (!players.ContainsKey(LocalPlayerId)) throw new InvalidDataException();
        foreach (uint id in old.Except(players.Keys).ToArray()) PlayerLeft?.Invoke(id);
        foreach (uint id in players.Keys.Except(old).ToArray()) PlayerJoined?.Invoke(id);
    }

    internal void Fail(string reason)
    {
        LastError = reason;
        Debug.Log("联机已停止 · " + reason);
        Stop();
        Disconnected?.Invoke(reason);
    }

    public void Stop()
    {
        if (!Active || stopping) return;
        stopping = true;
        try
        {
            foreach (var identity in objects.Values.ToArray()) Remove(identity);
            Transport!.Dispose();
        }
        finally
        {
            Transport = null;
            peers.Clear();
            players.Clear();
            observerPositions.Clear();
            LocalPlayerId = nextId = nextPlayer = 0;
            serverTime = 0;
            joinCheckpoint = null;
            IsClient = Room.Started = stopping = filteredLastTick = false;
        }
    }

    internal void Reset()
    {
        Stop();
        roomOwner = null;
        config = null;
        LastError = null;
        Room.AllowLateJoin = true;
        stateSendRate = 20;
        KeepAliveOnSceneLoad = syncPlatformParents = false;
        joinCheckpoint = null;
        InterestRadius = 0;
        InterestFilter = null;
        factories.Clear();
        templates.Clear();
        PlayerJoined = PlayerLeft = null;
        Disconnected = null;
    }
}

public sealed class NetworkRoomManager
{
    readonly NetworkManager manager;
    internal NetworkRoomManager(NetworkManager manager, IReadOnlyDictionary<uint, bool> players)
    {
        this.manager = manager;
        Players = players;
    }

    /// <summary>Player IDs and ready flags. IDs are assigned by this server, independent of Steam IDs.</summary>
    public IReadOnlyDictionary<uint, bool> Players { get; }
    public bool Started { get; internal set; }
    public bool AllowLateJoin { get; set; } = true;
    public bool AllReady => Players.Count > 0 && Players.Values.All(ready => ready);
    public void SetReady(bool ready) => manager.Ready(manager.LocalPlayerId, ready);

    public bool StartGame()
    {
        if (!manager.IsServer || Started || !AllReady) return false;
        Started = true;
        manager.PublishRoom();
        return true;
    }
}

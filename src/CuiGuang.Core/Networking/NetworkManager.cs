using CuiGuang.Core;

namespace CuiGuang.Networking;

/// <summary>One session per PlaySession. All state and callbacks, including host loopback, run on the game thread.</summary>
public sealed partial class NetworkManager
{
    enum Message : byte { Hello = 1, Welcome, Room, Ready, Spawn, State, Destroy, Command, Rpc, Ping }
    const uint Protocol = 0x324E4743; // CGN2
    sealed class Connection
    {
        public uint Player;
        public long Accepted = Environment.TickCount64;
        public long Window = Environment.TickCount64;
        public int Requests;
    }

    readonly PlaySession session;
    readonly Dictionary<ulong, Connection> peers = [];
    readonly Dictionary<uint, bool> players = [];
    readonly Dictionary<uint, NetworkIdentity> objects = [];
    uint nextPlayer, nextId;
    long nextPing;
    float elapsed;
    int capacity;
    bool stopping;
    string? playerPrefab;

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
    public event Action<uint>? PlayerJoined;
    public event Action<uint>? PlayerLeft;
    public event Action<string>? Disconnected;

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
        elapsed += dt;
        if (elapsed < .05f) return;
        elapsed %= .05f;
        try
        {
            foreach (var identity in objects.Values.ToArray())
            {
                if (!session.Scene.Objects.Contains(identity.Actor) || identity.Actor.Parent != null)
                {
                    Destroy(identity);
                    continue;
                }
                var packet = State(identity, false);
                if (identity.LastState.AsSpan().SequenceEqual(packet)) continue;
                identity.LastState = packet;
                Broadcast(packet);
            }
        }
        catch (Exception ex) { Fail(ex.GetBaseException().Message); }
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

    void Broadcast(byte[] packet)
    {
        foreach (var (id, connection) in peers)
            if (connection.Player != 0) Transport!.Send(id, packet);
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
                    if (!objects.TryGetValue(reader.ReadUInt32(), out var target)) throw new InvalidDataException();
                    ReadState(target, reader, false);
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
        // A late joiner gets a fresh snapshot, including unchanged states, before subsequent deltas.
        foreach (var actor in objects.Values)
        {
            Transport.Send(peer, State(actor, true));
            // If the state changes back before the next tick the new peer still needs that update.
            actor.LastState = [];
        }
        Join(assigned);
    }

    void Join(uint player)
    {
        players.Add(player, false);
        PublishRoom();
        if (playerPrefab != null) SpawnInternal(playerPrefab, player, true, null);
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
            LocalPlayerId = nextId = nextPlayer = 0;
            IsClient = Room.Started = stopping = false;
        }
    }

    internal void Reset()
    {
        Stop();
        roomOwner = null;
        config = null;
        LastError = null;
        Room.AllowLateJoin = true;
        factories.Clear();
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

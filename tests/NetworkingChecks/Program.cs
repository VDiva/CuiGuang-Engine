using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Networking;
using Input = CuiGuang.Input;

static void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
}

static byte[] Compile(string path)
{
    var result = GameCompiler.Compile([path]);
    return result.Assembly ?? throw new InvalidOperationException(string.Join("\n", result.Issues.AsEnumerable()));
}

static void Wait(Func<bool> condition, params PlaySession[] games)
{
    var start = Stopwatch.StartNew();
    while (!condition())
    {
        if (start.ElapsedMilliseconds > 5000)
            throw new TimeoutException("Timed out with " + string.Join(", ", games.Select(g => g.Network.LastError ?? g.Network.Objects.Count.ToString())));
        foreach (var game in games) game.Step(.025f);
        Thread.Sleep(3);
    }
}

static void Key(PlaySession game, string key)
{
    Input.Sample([key], default, []);
    game.Step(.025f);
    Input.Sample([], default, []);
    game.Step(.025f);
}

static NetworkBehaviour Script(NetworkIdentity obj) => obj.GetBehaviour<NetworkBehaviour>() ?? throw new Exception("missing script");
static T Field<T>(NetworkBehaviour b, string field) => (T)b.GetType().GetField(field)!.GetValue(b)!;

var example = Path.GetFullPath("examples/Multiplayer");
var scene = SceneFile.Load(Path.Combine(example, "Assets/Scenes/Main.cgs"));
byte[] scripts = Compile(Path.Combine(example, "Assets/Scripts/NetworkAvatar.cs"));
if (args is ["--export", var template, var folder])
{
    Console.WriteLine(GameBuilder.WriteGame(folder, scene, Path.GetFullPath(template), scripts, example));
    return;
}
using var lib = new ScriptLibrary(scripts);
CuiGuang.Debug.Sink = Console.WriteLine;
PredictionChecks.Run();
using (var host = new PlaySession(scene.Clone()))
using (var client = new PlaySession(scene.Clone()))
{
    using var port = TcpTransport.Listen(0);
    var c = host.Find("联机房间")!.Get<NetworkRoomComponent>()!;
    var b = client.Find("联机房间")!.Get<NetworkRoomComponent>()!;
    c.Port = b.Port = port.Port;
    port.Dispose();
    host.Start(lib);
    client.Start(lib);
    Check(!host.Network.Active && !client.Network.Active, "Menu must not listen automatically");
    Key(host, "H");
    Key(client, "J");
    var s = host.Network;
    var t = client.Network;
    Wait(() => t.Objects.Count == 2 && s.Objects.Count == 2, host, client);
    Check(s.IsServer && s.IsClient && !t.IsServer && t.IsClient && s.Room.Players.Count == 2, "Host roles");
    var first = s.LocalPlayer!;
    var second = t.LocalPlayer!;
    Check(first.NetId != second.NetId && s.Objects[second.NetId].OwnerId == t.LocalPlayerId, "Distinct owners");
    var target = Script(first);
    var remote = Script(t.Objects[first.NetId]);
    var player = Script(second);
    Check(first.Actor.Position == remote.gameObject.Position && first.Actor.Position.X < 0, "Initial server position");
    Check(target.isLocalPlayer && player.isLocalPlayer && !remote.isOwned && !remote.isLocalPlayer, "Local authority");
    Check(client.Scene.DescendantsOf(second.Actor).Count() == 3, "Network template child hierarchy");
    Key(client, "Space");
    Wait(() => Field<int>(remote,"Health") == 80 && Field<int>(player,"Hits") == 1, host, client);
    Check(Field<SyncList<uint>>(remote, "RecentAttackers").SequenceEqual([second.OwnerId]), "SyncList");
    Check(Field<int>(target, "Health") == 80, "Server applied command");
    Check(target.gameObject.Tint.Y < .1f && remote.gameObject.Tint.Y < .1f, "ClientRpc on host and peer");
    Key(host, "Space");
    Wait(() => Field<int>(player, "Health") == 80, host, client);
    Check(Field<int>(target, "Hits") == 1, "Host command loopback exactly once");
    var old = second.Actor.Position;
    for (int i = 0; i < 7; i++)
    {
        Input.Sample(["D"], default, []);
        client.Step(.05f);
        Input.Sample([], default, []);
        host.Step(.05f);
    }
    Wait(() => second.Actor.Position.X > old.X + .3f, host, client);
    Check(s.Objects[second.NetId].Actor.Position.X > old.X + .3f && first.Actor.Position.X == -.8f, "Only the owner moved");
    try
    {
        remote.GetType().GetMethod("CmdAttack", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(remote, null);
        throw new Exception("Client controlled another actor");
    }
    catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { }
    try { t.Spawn("player"); throw new Exception("Client spawned actor"); } catch (InvalidOperationException) { }
    // Capture a genuine command, then change only the target. The receiver must enforce ownership too.
    var bad = new RewriteCommand(TcpTransport.Connect("127.0.0.1", c.Port), first.NetId);
    using var attacker = new PlaySession(scene.Clone());
    attacker.Start(lib);
    attacker.Network.GameKey = c.GameKey;
    attacker.Network.RegisterTemplate("player", attacker.Find("玩家模板")!);
    attacker.Network.StartClient(bad);
    Wait(() => bad.Changed && !attacker.Network.Active, host, client, attacker);
    Check(s.Room.Players.Count == 2 && t.Active && s.Active && Field<int>(target,"Health") == 80, "Rejected only the offending peer");
    Key(client,"B");
    Wait(() => s.Objects.Count == 1, host);
    Check(t.Objects.Count == 0 && !client.Scene.Objects.Contains(second.Actor) &&
        client.Scene.Objects.Count == scene.Objects.Count, "Client hierarchy removed");
    s.JoinCheckpoint = new Vector3(2,1,2);
    Key(client,"J");
    Wait(() => t.LocalPlayer != null && t.Objects.Count == 2, host, client);
    Check(t.LocalPlayerId != second.OwnerId && Field<int>(Script(t.Objects[first.NetId]),"Health") == 80,
        "Late join receives full state");
    Check(t.LocalPlayer!.Actor.WorldPosition == s.JoinCheckpoint && s.Objects[t.LocalPlayer.NetId].Actor.WorldPosition == s.JoinCheckpoint,
        "Rejoin uses the host checkpoint even when OnStartServer sets an initial formation");
    try { t.JoinCheckpoint = Vector3.Zero; throw new Exception("Client changed checkpoint"); }
    catch (InvalidOperationException) { }
    s.Room.SetReady(true);
    t.Room.SetReady(true);
    Wait(() => s.Room.AllReady, host, client);
    Check(s.Room.StartGame() && !t.Room.StartGame(), "Only host starts");
    Wait(() => t.Room.Started, host, client);
    host.Scripts.Bind(host.Scene, lib);
    Wait(() => !t.Active, client);
    Check(!s.Active && host.Scene.Objects.Count == scene.Objects.Count, "Hot reload tears down the right session");
    Console.WriteLine("PASS  arena / roles / commands / RPC / combat / SyncVar / SyncList / authority / ready / rejoin / reload");
}

using (var host = new PlaySession(scene.Clone()))
using (var client = new PlaySession(scene.Clone()))
{
    var listen = host.Find("联机房间")!.Get<NetworkRoomComponent>()!;
    var menu = client.Find("联机房间")!;
    var join = menu.Get<NetworkRoomComponent>()!;
    using (var reserve = TcpTransport.Listen(0)) listen.Port = reserve.Port;
    listen.WebSocketPath = "/arena/test";
    // A complete URL must take precedence over separate port and path fields.
    join.Address = $"ws://127.0.0.1:{listen.Port}{listen.WebSocketPath}?room=arena-demo";
    join.Port = 0;
    host.Start(lib);
    client.Start(lib);
    var s = host.Network;
    var t = client.Network;
    Check(!s.Active && !t.Active, "WebSocket menu starts offline");
    Key(host, "U");
    Key(client, "Y");
    Wait(() => s.Objects.Count == 2 && t.Objects.Count == 2, host, client);
    Check(s.Transport is WebSocketTransport { IsServer: true } && t.Transport is WebSocketTransport { IsServer: false }
        && s.Room.Players.Count == 2 && t.Room.Players.Count == 2, "WebSocket menu joined both players");
    var status = menu.Get<HudComponent>()!.Text;
    Check(status.Contains($"127.0.0.1:{listen.Port}") && !status.Contains("arena-demo"), "WebSocket HUD hides query");
    var target = s.LocalPlayer!;
    var remote = Script(t.Objects[target.NetId]);
    var attacker = t.LocalPlayer!;
    Key(client, "Space");
    Wait(() => Field<int>(remote, "Health") == 80 && Field<int>(Script(attacker), "Hits") == 1, host, client);
    Check(Field<int>(Script(target), "Health") == 80 &&
        Field<SyncList<uint>>(remote, "RecentAttackers").SequenceEqual([attacker.OwnerId]), "WebSocket CmdAttack and replicated state");
    Key(client, "B");
    Wait(() => s.Room.Players.Count == 1 && s.Objects.Count == 1, host);
    Key(host, "B");
    Check(!s.Active && !t.Active && host.Scene.Objects.Count == scene.Objects.Count &&
        client.Scene.Objects.Count == scene.Objects.Count, "WebSocket menu cleans up both scenes");
    Console.WriteLine("PASS  WebSocket arena / U and Y / custom URL / CmdAttack / SyncVar / SyncList / leave");
}

static GameObject MakeNpc()
{
    var obj = new GameObject("NPC");
    obj.Add(new NetworkTransform { Interpolation = .1f });
    obj.Add(new AnimatorComponent { Clip = 1 });
    obj.Add(new NetworkAnimator());
    obj.Add(new RigidBodyComponent { Gravity = false });
    obj.Add(new CharacterComponent());
    return obj;
}

using (var server = new PlaySession(World.Create(false)))
using (var client = new PlaySession(World.Create(false)))
{
    var listener = KcpTransport.Listen(0);
    server.Start();
    client.Start();
    var s = server.Network;
    var t = client.Network;
    s.RegisterPrefab("npc", MakeNpc);
    t.RegisterPrefab("npc", MakeNpc);
    s.StartServer(listener);
    var npc = s.Spawn("npc", position: new Vector3(3,0,2));
    t.StartClient(KcpTransport.Connect("127.0.0.1", listener.Port));
    Wait(() => t.Objects.Count == 1 && t.Room.Players.Count == 1, server, client);
    var copy = t.Objects[npc.NetId].Actor;
    Check(!s.IsClient && s.IsServer && s.LocalPlayer == null && copy.Position == npc.Actor.Position, "Dedicated server");
    Check(npc.Actor.Get<CharacterComponent>() == null && copy.Get<RigidBodyComponent>() == null, "No proxy physics");
    npc.Actor.Position += Vector3.UnitX;
    npc.Actor.Get<AnimatorComponent>()!.Clip = 7;
    Wait(() => copy.Get<AnimatorComponent>()!.Clip == 7, server, client);
    Check(copy.Position.X > 3 && copy.Position.X < 4, "Interpolated motion");
    Wait(() => copy.Position.X == 4, server, client);
    s.Destroy(npc);
    Wait(() => t.Objects.Count == 0, server, client);
    Check(!client.Scene.Objects.Contains(copy), "Despawn");
    Console.WriteLine("PASS  KCP server / spawn / NetworkTransform / NetworkAnimator / despawn");
}

foreach (bool relative in new[] { false, true })
using (var host = new PlaySession(World.Create(false)))
using (var client = new PlaySession(World.Create(false)))
{
    host.Start();
    client.Start();
    var s = host.Network;
    var t = client.Network;
    foreach (var manager in new[] { s, t })
    {
        manager.SyncPlatformParents = relative;
        manager.RegisterPrefab("unit", () => new GameObject("Unit")
        {
            Components = { new NetworkTransform { Interpolation = 0 }, new AnimatorComponent(), new NetworkAnimator() }
        });
    }
    var listener = TcpTransport.Listen(0);
    var wire = new DelayPose(listener);
    s.StartServer(wire, "unit");
    var rider = s.Spawn("unit", position: new(1,2,0));
    var platform = s.Spawn("unit", position: new(80,0,0));
    platform.Actor.Rotation = new(0,90,0);
    platform.Actor.Scale = new(2);
    Check(host.Scene.Reparent(rider.Actor, platform.Actor, false), "Attach before late join");
    s.JoinCheckpoint = rider.Actor.WorldPosition;
    s.InterestRadius = 8;
    t.StartClient(TcpTransport.Connect("127.0.0.1", listener.Port));
    Wait(() => t.Objects.Count == 3, host, client);
    var copy = t.Objects[rider.NetId].Actor;
    var deck = t.Objects[platform.NetId].Actor;
    bool Aligned() => Vector3.Distance(copy.WorldPosition, rider.Actor.WorldPosition) < .0001f &&
        MathF.Abs(Quaternion.Dot(copy.WorldRotation, rider.Actor.WorldRotation)) > .9999f;
    Check(Aligned() && (relative ? copy.Parent == deck && copy.Position == rider.Actor.Position :
        copy.Parent == null && Vector3.Distance(copy.Scale, new Vector3(2)) < .0001f),
        "Late join resolves rider before platform, world-scale transform and world-space AOI");
    platform.Actor.Position += Vector3.UnitX;
    platform.Actor.Rotation = new(0,150,0);
    Wait(Aligned, host, client);
    s.InterestFilter = (_, id) => id != platform;
    Wait(() => !t.Objects.ContainsKey(platform.NetId), host, client);
    Check(copy.Parent == null && Aligned(), "AOI detaches riders in world space");
    platform.Actor.Position += Vector3.UnitZ;
    Wait(Aligned, host, client);
    s.InterestFilter = null;
    Wait(() => t.Objects.ContainsKey(platform.NetId), host, client);
    Check(Aligned() && (!relative || copy.Parent == t.Objects[platform.NetId].Actor), "AOI restores local platform pose");
    s.Destroy(platform);
    Wait(() => !t.Objects.ContainsKey(platform.NetId), host, client);
    Check(rider.Actor.Parent == null && copy.Parent == null && s.Objects.ContainsKey(rider.NetId) && t.Objects.ContainsKey(rider.NetId) &&
        Aligned(), "Destroying platform keeps rider alive");
    s.InterestRadius = 0;
    for (int i=0;i<4;i++) {host.Step(.05f); client.Step(.05f);}
    foreach (float interpolation in new[] { 0f, .1f })
    {
        copy.Get<NetworkTransform>()!.Interpolation = interpolation;
        wire.DelayNext = true;
        rider.Actor.Position += 10 * Vector3.UnitZ;
        host.Step(.05f);
        Check(wire.Held, "Held an unreliable pose");
        rider.Actor.Position += 10 * Vector3.UnitZ;
        Wait(Aligned, host, client);
        // Send a reliable spawn behind the old pose to prove the delayed packet was consumed.
        wire.Release();
        var marker = s.Spawn("unit");
        Wait(() => t.Objects.ContainsKey(marker.NetId), host, client);
        Check(Aligned(), "Out-of-order snap or teleport cannot rewind newer pose");
    }
    Check(s.StateSendRate==20, "Default 20 Hz replication");
    s.StateSendRate = 40;
    wire.DelayNext = true;
    rider.Actor.Position += 10 * Vector3.UnitZ;
    host.Step(.025f);
    Check(wire.Held, "Configurable state interval");
    rider.Actor.Get<AnimatorComponent>()!.Clip = 123;
    host.Step(.025f);
    Wait(() => copy.Get<AnimatorComponent>()!.Clip==123,client);
    Check(Aligned(), "Reliable animator delta confirms lost final pose");
    wire.Release();
    Console.WriteLine($"PASS  CGN{(relative ? 3 : 2)} / late join / moving platform / AOI / despawn / stale teleports");
}

using (var host = new PlaySession(World.Create(false)))
using (var guest1 = new PlaySession(World.Create(false)))
using (var guest2 = new PlaySession(World.Create(false)))
using (var guest3 = new PlaySession(World.Create(false)))
{
    var games = new[] { host, guest1, guest2, guest3 };
    var clock = new SimulationClock();
    var listener = TcpTransport.Listen(0);
    var wire = new SimulatedTransport(listener, 50, .02, 123, clock);
    foreach (var game in games)
    {
        game.Start();
        game.Network.RegisterPrefab("unit", () => new GameObject("Unit") { Components = { new NetworkTransform() } });
        if (game == host) game.Network.StartHost(wire, "unit", 4);
        else game.Network.StartClient(new SimulatedTransport(TcpTransport.Connect("127.0.0.1", listener.Port), 50, .02, 123, clock));
    }
    void Frame()
    {
        clock.Advance(25);
        foreach (var game in games)
        {
            game.Step(.025f);
            Check(game.Network.Active, game.Network.LastError ?? "Simulation unexpectedly disconnected");
        }
        Thread.Sleep(1);
    }
    for (int i=0; i<1000 && games.Any(g=>g.Network.Objects.Count!=4); i++) Frame();
    Check(games.All(g=>g.Network.Objects.Count==4 && g.Network.Room.Players.Count==4), "Four players joined");
    var mover = host.Network.LocalPlayer!;
    for (int i=1;i<=160;i++)
    {
        mover.Actor.Position = new(i*.1f,1,0);
        Frame();
        Frame();
        if (i==1) Check(guest1.Network.Objects[mover.NetId].Actor.Position==Vector3.Zero, "Simulated motion is delayed");
    }
    bool Converged() => games.All(g=>g.Network.Objects[mover.NetId].Actor.Position==mover.Actor.Position);
    for (int i=0;i<12;i++) Frame(); // two idle ticks plus transit and interpolation of the reliable confirmation
    for (int i=0;i<1000 && (!Converged() || wire.PendingPackets!=0);i++) Frame();
    Check(Converged() && wire.DroppedPackets>0 && wire.PendingPackets==0,
        $"Reliable resting pose after lost movement (converged={Converged()}, dropped={wire.DroppedPackets}, queued={wire.PendingPackets})");
    Console.WriteLine($"PASS  four TCP players / simulated 100 ms RTT / 2% unreliable loss ({wire.DroppedPackets} dropped) / final convergence");
}

// Real sockets plus a per-frame send counter: localhost may drain even a 600+
// packet burst fast enough to mask an unbounded handshake on a slower link.
using (var host = new PlaySession(World.Create(false)))
using (var client = new PlaySession(World.Create(false)))
{
    host.Start();
    client.Start();
    var s = host.Network;
    var t = client.Network;
    foreach (var manager in new[] { s, t })
        manager.RegisterPrefab("unit", () => new GameObject("Unit") { Components = { new NetworkTransform() } });
    var listener = WebSocketTransport.Listen(0);
    var counter = new SpawnCounter(listener);
    s.StartHost(counter, "unit");
    s.Room.SetReady(true);
    Check(s.Room.StartGame(), "Start a game before the second player connects");
    var units = Enumerable.Range(0, 640).Select(i => s.Spawn("unit", position: new Vector3(i, 0, 0))).ToArray();
    t.StartClient(WebSocketTransport.Connect("127.0.0.1", listener.Port));
    void StepUntil(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition())
        {
            host.Step(.05f);
            client.Step(.05f);
            Check(s.Active && t.Active, s.LastError ?? t.LastError ?? "Large room disconnected");
            if (clock.ElapsedMilliseconds > 10000)
                throw new TimeoutException($"Large room synchronization stalled at {t.Objects.Count}/{s.Objects.Count}");
            Thread.Sleep(2);
        }
    }
    StepUntil(() => t.LocalPlayer != null);
    Check(t.Room.Started && t.Objects.Count < units.Length && counter.First == t.LocalPlayer!.NetId,
        "The local avatar must be available before the initial snapshot finishes");
    var moved = units[^1];
    moved.Actor.Position += Vector3.UnitY;
    var removed = units[^2];
    s.Destroy(removed);
    var replacement = s.Spawn("unit");
    StepUntil(() => t.Objects.Count == s.Objects.Count && t.Objects.ContainsKey(replacement.NetId));
    Check(t.Objects.Count == 642 && !t.Objects.ContainsKey(removed.NetId) &&
        t.Objects[moved.NetId].Actor.Position == moved.Actor.Position, "Paced snapshots use current object state");
    Check(counter.Peak <= 64 && counter.Batches >= 11, $"Unpaced initial snapshot: peak {counter.Peak} spawns");
    s.InterestFilter = (_, actor) => actor.IsPlayer;
    StepUntil(() => t.Objects.Count == 2);
    Check(counter.PeakDestroys <= 64, $"Unpaced AOI removals: peak {counter.PeakDestroys} destroys");
    s.InterestFilter = null;
    StepUntil(() => t.Objects.Count == s.Objects.Count);
    Check(counter.Peak <= 64 && s.Objects.Keys.All(t.Objects.ContainsKey), "AOI re-entry must also be paced");
    Console.WriteLine("PASS  WebSocket late join with 642 objects / owner first / paced snapshots / AOI re-entry");
}

using (var game = new PlaySession(scene.Clone()))
{
    game.Start(lib);
    Key(game, "O");
    Check(!game.Network.Active && game.Network.LastError?.Contains("SteamAppId") == true, "Steam requires an explicit App ID");
    Console.WriteLine("PASS  Steam configuration failure stays offline");
}

sealed class SimulationClock : TimeProvider
{
    long time;
    public override long TimestampFrequency => 1000;
    public override long GetTimestamp() => time;
    public void Advance(int milliseconds) => time += milliseconds;
}

sealed class DelayPose(INetworkTransport source) : INetworkTransport
{
    ulong target;
    byte[]? delayed;
    public bool DelayNext;
    public bool Held => delayed != null;
    public bool IsServer => source.IsServer;
    public void Poll(Action<NetworkEvent> dispatch) => source.Poll(dispatch);
    public void Send(ulong peer, byte[] payload) => source.Send(peer, payload);
    public void Send(ulong peer, ReadOnlySpan<byte> payload, DeliveryMode mode)
    {
        if (DelayNext && mode == DeliveryMode.Unreliable)
        {
            DelayNext = false;
            target = peer;
            delayed = payload.ToArray();
        }
        else source.Send(peer, payload, mode);
    }
    public void Release() { source.Send(target, delayed!); delayed = null; }
    public void Disconnect(ulong peer) => source.Disconnect(peer);
    public void Dispose() => source.Dispose();
}

sealed class SpawnCounter(INetworkTransport source) : INetworkTransport
{
    int count, destroys;
    public bool IsServer => source.IsServer;
    public int Peak { get; private set; }
    public int PeakDestroys { get; private set; }
    public int Batches { get; private set; }
    public uint First { get; private set; }
    public void Poll(Action<NetworkEvent> dispatch)
    {
        count = destroys = 0;
        source.Poll(dispatch);
    }
    public void Send(ulong peer, byte[] payload)
    {
        if (payload[0] == 5)
        {
            if (First == 0) First = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(1));
            if (++count == 1) Batches++;
            Peak = Math.Max(Peak, count);
        }
        else if (payload[0] == 7) PeakDestroys = Math.Max(PeakDestroys, ++destroys);
        source.Send(peer, payload);
    }
    public void Disconnect(ulong peer) => source.Disconnect(peer);
    public void Dispose() => source.Dispose();
}

sealed class RewriteCommand(INetworkTransport source, uint target) : INetworkTransport
{
    public bool IsServer => false;
    public bool Changed { get; private set; }
    public void Disconnect(ulong peer) => source.Disconnect(peer);
    public void Dispose() => source.Dispose();
    public void Poll(Action<NetworkEvent> dispatch) => source.Poll(dispatch);
    public void Send(ulong peer, byte[] payload)
    {
        if (payload[0] == 8)
        {
            Changed = true;
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(1), target);
        }
        source.Send(peer,payload);
    }
}

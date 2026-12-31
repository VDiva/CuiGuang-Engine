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
    Key(client,"J");
    Wait(() => t.LocalPlayer != null && t.Objects.Count == 2, host, client);
    Check(t.LocalPlayerId != second.OwnerId && Field<int>(Script(t.Objects[first.NetId]),"Health") == 80,
        "Late join receives full state");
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

using (var game = new PlaySession(scene.Clone()))
{
    game.Start(lib);
    Key(game, "O");
    Check(!game.Network.Active && game.Network.LastError?.Contains("SteamAppId") == true, "Steam requires an explicit App ID");
    Console.WriteLine("PASS  Steam configuration failure stays offline");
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

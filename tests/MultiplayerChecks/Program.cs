using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Runtime;

static void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
}

static async Task Eventually(Func<bool> predicate, string name)
{
    var timer = Stopwatch.StartNew();
    while (!predicate())
    {
        if (timer.Elapsed > TimeSpan.FromSeconds(4)) throw new TimeoutException(name);
        await Task.Delay(10);
    }
}

static async Task TestRelay()
{
    await using var server = new MultiplayerServer(capacity: 2);
    await using var a = await MultiplayerClient.ConnectAsync(server.Port);
    var local = World.Primitive("球体");
    local.Position = new(1.125f, -.7f, -10);
    local.Rotation = new(-45, 180, 0);
    Check(a.TryPublish(local), "Publish local root");
    await Eventually(() => a.TryGetPlayer(a.Id, out var state) && state.Position == local.Position, "Self echo");
    await using var b = await MultiplayerClient.ConnectAsync(server.Port);
    Check(a.Id > 0 && b.Id != a.Id && server.PlayerCount == 2, "Server-assigned IDs");
    Check(b.TryGetPlayer(a.Id, out var old) && old.Position == local.Position && old.Rotation == local.Rotation,
        "Joining client receives the existing player's pose");
    await Eventually(() => a.Players.Length == 2 && a.TryGetPlayer(b.Id, out _), "Join broadcast");
    bool rejected = false;
    try { await using var excess = await MultiplayerClient.ConnectAsync(server.Port); }
    catch (Exception e) when (e is IOException or SocketException) { rejected = true; }
    Check(rejected && server.PlayerCount == 2, "Capacity");

    var scene = World.Create(false);
    scene.Objects.Add(local);
    int initial = scene.Objects.Count;
    using var replicas = new MultiplayerReplicas(scene, a, id => new GameObject("remote-" + id));
    var position = new Vector3(2.25f, 3, 4);
    var rotation = new Vector3(11, -90, 3);
    for (int frame = 0; frame < 1000; frame++) b.TryPublish(Vector3.One * frame, default);
    Check(b.TryPublish(position, rotation) && !b.TryPublish(new(float.NaN, 0, 0), default) &&
        !b.TryPublish(new(float.PositiveInfinity), default), "Bounds");
    await Eventually(() => a.TryGetPlayer(b.Id, out var pose) && pose.Position == position && pose.Rotation == rotation,
        "Latest pose reaches the other client");
    replicas.Sync();
    replicas.Sync();
    var remote = replicas.Find(b.Id);
    Check(remote != null && remote.Position == position && remote.Rotation == rotation &&
        replicas.Find(a.Id) == null && scene.Objects.Count == initial + 1, "Exactly one remote root");
    var child = new GameObject("child");
    scene.Objects.Add(child);
    Check(scene.Reparent(child, remote, false) && !a.TryPublish(child) && !old.TryApply(child), "Root-only transform policy");
    Check(b.TryPublish(-position, rotation), "Move again");
    await Eventually(() => a.TryGetPlayer(b.Id, out var pose) && pose.Position == -position, "Second pose");
    Check(remote!.Position == position, "Network callbacks leave game objects alone");
    replicas.Sync();
    Check(remote.Position == -position && remote == replicas.Find(b.Id), "Same replica updated");
    await b.DisposeAsync();
    Check(!b.Connected && !b.TryPublish(local) && b.Players.Length == 0, "Client cleared");
    await Eventually(() => server.PlayerCount == 1 && a.Players.Length == 1, "Leave broadcast");
    replicas.Sync();
    Check(scene.Objects.Count == initial && replicas.Find(b.Id) == null && !scene.Objects.Contains(child), "Replica tree cleanup");
    await using var next = await MultiplayerClient.ConnectAsync(server.Port);
    Check(next.Id != b.Id, "Rejoin gets a new ID");
    await Eventually(() => a.TryGetPlayer(next.Id, out _), "Rejoin broadcast");
    replicas.Sync();
    replicas.Dispose();
    Check(scene.Objects.Count == initial, "Dispose active replicas");
    await server.DisposeAsync();
    await Task.WhenAll(a.Completion, next.Completion).WaitAsync(TimeSpan.FromSeconds(4));
    Check(!a.Connected && !next.Connected && server.PlayerCount == 0, "Server shutdown disconnects all");
    Console.WriteLine("PASS  TCP loopback / assigned IDs / capacity / bidirectional transforms / replicas / rejoin / shutdown");
}

static async Task TestFrameLimits()
{
    await using var server = new MultiplayerServer(capacity: 3);
    await using var observer = await MultiplayerClient.ConnectAsync(server.Port);
    using var raw = new TcpClient();
    await raw.ConnectAsync(IPAddress.Loopback, server.Port);
    var stream = raw.GetStream();
    // Fragment a valid hello across two writes. A following invalid frame must only close this client.
    await stream.WriteAsync(new byte[] { 0, 0 });
    await stream.WriteAsync(new byte[] { 0, 4, (byte)'C', (byte)'G', (byte)'M', (byte)'1' });
    await Eventually(() => observer.Players.Length == 2, "Fragmented handshake");
    await stream.WriteAsync(new byte[] { 0x7f, 0xff, 0xff, 0xff });
    await Eventually(() => observer.Players.Length == 1 && server.PlayerCount == 1, "Oversized frame rejected");
    Check(observer.Connected && observer.TryPublish(Vector3.UnitX, default), "Healthy peer remains active");
    await Eventually(() => observer.TryGetPlayer(observer.Id, out var p) && p.Position == Vector3.UnitX, "Relay still works");
    using var unfinished = new TcpClient();
    await unfinished.ConnectAsync(IPAddress.Loopback, server.Port);
    await unfinished.GetStream().WriteAsync(new byte[] { 0, 0 });
    await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
    Console.WriteLine("PASS  fragmented frames / bounded length / isolated disconnect / interrupted handshake");
}

static async Task TestScript()
{
    using var library = new ScriptLibrary(File.ReadAllBytes(typeof(LanAvatar).Assembly.Location));
    await using var server = new MultiplayerServer();
    await using var peer = await MultiplayerClient.ConnectAsync(server.Port);
    var scene = World.Create(false);
    var local = World.Primitive("球体");
    local.Add(new ScriptComponent
    {
        ClassName = "LanAvatar",
        Fields = new() { ["Port"] = ScriptLibrary.Serialize(server.Port) }
    });
    scene.Objects.Add(local);
    using var game = new PlaySession(scene);
    game.Start(library);
    peer.TryPublish(new Vector3(7, 1, 3), default);
    await Eventually(() =>
    {
        CuiGuang.Input.Sample(["D"]);
        game.Step(.05f);
        return game.Find("远端玩家 " + peer.Id)?.Position == new Vector3(7, 1, 3) &&
            peer.Players.Any(p => p.Id != peer.Id && p.Position.X > 0);
    }, "Behaviour transmits and receives movement");
    local.Enabled = false;
    game.Step(.05f);
    await Eventually(() => server.PlayerCount == 1 && game.Find("远端玩家 " + peer.Id) == null, "OnDisable cleanup");
    Console.WriteLine("PASS  example script / ScriptLibrary / PlaySession / remote spawn / input / OnDisable");
}

await TestRelay().WaitAsync(TimeSpan.FromSeconds(20));
await TestFrameLimits().WaitAsync(TimeSpan.FromSeconds(12));
await TestScript().WaitAsync(TimeSpan.FromSeconds(12));

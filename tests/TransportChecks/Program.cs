using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using CuiGuang.Core;
using CuiGuang.Networking;
using static CuiGuang.Networking.NetworkEventKind;

static void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
}

static void Until(Func<bool> pump, string description, int seconds = 5)
{
    var timer = Stopwatch.StartNew();
    while (!pump())
    {
        if (timer.Elapsed.TotalSeconds > seconds) throw new TimeoutException(description);
        Thread.Sleep(2);
    }
}

static void Exchange()
{
    using var server = TcpTransport.Listen(0, 1);
    using var client = TcpTransport.Connect("localhost", server.Port);
    List<NetworkEvent> host = [], guest = [];
    void Tick() { server.Poll(host.Add); client.Poll(guest.Add); }
    Until(() => { Tick(); return host.Count > 0 && guest.Count > 0; }, "connect");
    var id = host.Single().Peer;
    Check(server.IsServer && !client.IsServer && id != 0 && host.Single().Kind == Connected &&
        guest.Single().Kind == Connected && guest.Single().Peer == 0, "peer IDs");
    using var extra = TcpTransport.Connect("127.0.0.1", server.Port);
    bool rejected = false;
    Until(() =>
    {
        Tick();
        extra.Poll(e => rejected |= e.Kind is Disconnected or Error);
        return rejected;
    }, "full listener");
    Check(host.Count == 1 && guest.Count == 1, "existing connection survives overcapacity");

    foreach (int size in new[] { 0, NetworkLimits.MaxPacketSize + 1 })
    {
        try { client.Send(0, new byte[size]); throw new Exception("Invalid send accepted"); }
        catch (ArgumentOutOfRangeException) { }
    }
    var packet = new byte[NetworkLimits.MaxPacketSize];
    new Random(21).NextBytes(packet);
    var expected = packet.ToArray();
    client.Send(0, packet);
    Array.Clear(packet);
    for (int i = 0; i < 250; ++i) server.Send(id, BitConverter.GetBytes(i));
    Until(() => { Tick(); return guest.Count >= 251 && host.Count >= 2; }, "ordered packets");
    Check(host[1].Kind == Data && host[1].Peer == id && host[1].Payload!.SequenceEqual(expected), "64 KiB delivery");
    Check(guest.Skip(1).Select((p, i) => p.Kind == Data && p.Peer == 0 && BitConverter.ToInt32(p.Payload!) == i)
        .All(ok => ok), "packet order across polls");
    server.Disconnect(id);
    server.Disconnect(id);
    Until(() => { Tick(); return host[^1].Kind == Disconnected && guest[^1].Kind == Disconnected; }, "disconnect");
    Tick();
    Check(host.Count == 3 && guest.Count == 252, "single disconnect");
    using var replacement = TcpTransport.Connect("127.0.0.1", server.Port);
    Until(() => { Tick(); return host.Count == 4; }, "rejoin");
    Check(host[^1].Peer != id && host[^1].Kind == Connected, "fresh peer on reconnect");
    Console.WriteLine("PASS  TCP bidirectional / IDs / capacity / 64 KiB / ordering / rejoin");
}

static void Framing()
{
    using var server = TcpTransport.Listen(0);
    List<NetworkEvent> received = [];
    void Tick() => server.Poll(received.Add);
    foreach (int invalid in new[] { -1, 0, NetworkLimits.MaxPacketSize + 1 })
    {
        received.Clear();
        using var raw = new TcpClient { NoDelay = true };
        raw.Connect(IPAddress.Loopback, server.Port);
        var stream = raw.GetStream();
        stream.Write(new byte[] { 0, 0 });
        Until(() => { Tick(); return received.Count > 0; }, "connect raw");
        stream.Write(new byte[] { 0, 3, 1, 2 });
        Tick();
        Check(received.Single().Kind == Connected, "partial packet withheld");
        stream.WriteByte(3);
        var bad = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(bad, invalid);
        stream.Write(bad);
        Until(() => { Tick(); return received.Count >= 3; }, "bad length");
        Check(received.Count == 3 && received[1].Kind == Data && received[1].Payload!.SequenceEqual(new byte[] { 1, 2, 3 })
            && received[2].Kind == Disconnected, "complete frame before bad length");
    }
    received.Clear();
    using var client = TcpTransport.Connect("127.0.0.1", server.Port);
    Until(() =>
    {
        client.Poll(e => { if (e.Kind == Connected) { client.Send(0, [1]); client.Send(0, [2]); } });
        server.Poll(e =>
        {
            if (e.Kind == Data) server.Disconnect(e.Peer);
            received.Add(e);
        });
        return received.LastOrDefault().Kind == Disconnected;
    }, "disconnect inside callback");
    Check(received.Count == 3 && received[1].Kind == Data, "no queued data after disconnect");
    Console.WriteLine("PASS  fragmented header and payload / invalid lengths / callback disconnect");
}

static void Shutdown()
{
    using var server = TcpTransport.Listen(0);
    using var client = TcpTransport.Connect("127.0.0.1", server.Port);
    int calls = 0;
    bool closed = false;
    Until(() =>
    {
        server.Poll(e => { calls++; server.Dispose(); });
        client.Poll(e => closed |= e.Kind == Disconnected);
        return closed;
    }, "dispose from callback");
    Check(calls == 1, "dispose stops poll");
    using var refused = TcpTransport.Connect("127.0.0.1", server.Port);
    List<NetworkEvent> errors = [];
    Until(() => { refused.Poll(errors.Add); return errors.Count > 0; }, "refused connection", 12);
    refused.Poll(errors.Add);
    Check(errors.Single().Kind == Error && !string.IsNullOrWhiteSpace(errors[0].Reason), "connection error");
    Console.WriteLine("PASS  callback shutdown / connection refused");
}

static void SlowPeer()
{
    using var server = TcpTransport.Listen(0, 2);
    using var slow = new TcpClient { ReceiveBufferSize = 1024 };
    slow.Connect(IPAddress.Loopback, server.Port);
    List<NetworkEvent> events = [];
    Until(() => { server.Poll(events.Add); return events.Count > 0; }, "slow connection");
    using var healthy = TcpTransport.Connect("127.0.0.1", server.Port);
    Until(() => { server.Poll(events.Add); return events.Count >= 2; }, "healthy connection");
    var packet = new byte[NetworkLimits.MaxPacketSize];
    for (int i = 0; i < 1024; ++i) server.Send(events[0].Peer, packet);
    server.Poll(events.Add);
    Check(events.Count == 3 && events[^1].Kind == Disconnected && events[^1].Peer == events[0].Peer, "bounded send queue");
    server.Send(events[1].Peer, [5]);
    bool delivered = false;
    Until(() =>
    {
        server.Poll(events.Add);
        healthy.Poll(e => delivered |= e.Kind == Data && e.Payload![0] == 5);
        return delivered;
    }, "healthy peer after queue overflow");
    Console.WriteLine("PASS  stalled receiver isolated / bounded backlog");
}

static void IdleTimeout()
{
    using var server = TcpTransport.Listen(0);
    using var raw = new TcpClient();
    raw.Connect(IPAddress.Loopback, server.Port);
    raw.GetStream().WriteByte(0);
    List<NetworkEvent> events = [];
    var timer = Stopwatch.StartNew();
    Until(() => { server.Poll(events.Add); return events.Count >= 2; }, "incomplete frame timeout", 33);
    Check(events[1].Kind == Disconnected && timer.Elapsed.TotalSeconds >= 29, "idle timeout");
    Console.WriteLine("PASS  incomplete packet timeout");
}

if (args is ["--join", var protocol, var port])
{
    try { Join(protocol, int.Parse(port)); }
    catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
    return;
}

Exchange();
Framing();
SlowPeer();
Shutdown();
KcpExchange();
KcpLoss();
WebSocketExchange();
WebSocketInterop();
WebSocketLobby();
Room("TCP");
Room("KCP");
Room("WebSocket");
if (args.Contains("--timeout")) IdleTimeout();

static void KcpExchange()
{
    using var server = KcpTransport.Listen(0, 1);
    using var client = KcpTransport.Connect("localhost", server.Port);
    List<NetworkEvent> host = [], guest = [];
    void Tick() { server.Poll(host.Add); client.Poll(guest.Add); }
    Until(() => { Tick(); return host.Count > 0 && guest.Count > 0; }, "KCP connection");
    var id = host.Single().Peer;
    Check(server.IsServer && !client.IsServer && id != 0 && host.Single().Kind == Connected &&
        guest.Single().Kind == Connected && guest.Single().Peer == 0, "KCP peer IDs");
    using var extra = KcpTransport.Connect("127.0.0.1", server.Port);
    bool rejected = false;
    Until(() => { Tick(); extra.Poll(e => rejected |= e.Kind == Error); return rejected; }, "KCP full");
    Check(host.Count == 1 && guest.Count == 1, "KCP full room leaves peers connected");
    server.Send(id, [9]);
    client.Send(0, [10]);
    Until(() => { Tick(); return host.Count == 2 && guest.Count == 2; }, "KCP bidirectional");
    Check(host[1].Payload![0] == 10 && guest[1].Payload![0] == 9, "KCP delivery");
    try { server.Send(id, new byte[NetworkLimits.MaxPacketSize + 1]); throw new Exception("KCP oversize accepted"); }
    catch (ArgumentOutOfRangeException) { }
    var packet = new byte[NetworkLimits.MaxPacketSize];
    for (int i = 0; i < 24; ++i) server.Send(id, packet);
    Until(() => { Tick(); return host.Count == 3 && guest.Count == 3; }, "KCP queue limit");
    Check(guest[^1].Kind == Disconnected && host[^1].Kind == Disconnected, "KCP close");
    using var replacement = KcpTransport.Connect("127.0.0.1", server.Port);
    Until(() =>
    {
        server.Poll(host.Add);
        replacement.Poll(e => { if (e.Kind == Connected) replacement.Dispose(); });
        return host.Count >= 5;
    }, "KCP replacement disconnect");
    Check(host[3].Kind == Connected && host[3].Peer != id && host[4].Kind == Disconnected, "KCP rejoin");
    Console.WriteLine("PASS  KCP bidirectional / capacity / backlog bound / rejoin / callback shutdown");
}

static void KcpLoss()
{
    // A loopback UDP relay drops one request, one acceptance and one data segment.
    // The next two data segments are delivered out of order with one duplicate.
    using var server = KcpTransport.Listen(0);
    using var relay = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    relay.ReceiveBufferSize = 1024 * 1024;
    relay.Bind(new IPEndPoint(IPAddress.Loopback, 0));
    using var client = KcpTransport.Connect("127.0.0.1", ((IPEndPoint)relay.LocalEndPoint!).Port);
    var destination = new IPEndPoint(IPAddress.Loopback, server.Port);
    EndPoint? sender = null;
    int hellos = 0, accepts = 0, packets = 0;
    byte[]? held = null;
    byte[] buffer = new byte[1500];
    void Relay()
    {
        while (relay.Poll(0, SelectMode.SelectRead))
        {
            EndPoint source = new IPEndPoint(IPAddress.Any, 0);
            int length = relay.ReceiveFrom(buffer, ref source);
            bool response = destination.Equals(source);
            if (!response) sender = source;
            if (length == 17)
            {
                if (buffer[4] == 1 && ++hellos == 1 || buffer[4] == 4 && ++accepts == 1) continue;
            }
            else if (!response)
            {
                packets++;
                if (packets == 1) continue;
                if (packets == 2) { held = buffer[..length]; continue; }
            }
            relay.SendTo(buffer.AsSpan(0, length), SocketFlags.None, response ? sender! : destination);
            if (!response && held != null)
            {
                relay.SendTo(held, destination);
                relay.SendTo(held, destination);
                held = null;
            }
        }
    }
    List<NetworkEvent> host = [], guest = [];
    void Tick() { Relay(); server.Poll(host.Add); client.Poll(guest.Add); }
    Until(() => { Tick(); return host.Count > 0 && guest.Count > 0; }, "KCP retry");
    Check(hellos >= 2 && accepts >= 2 && host.Single().Kind == Connected && guest.Single().Kind == Connected,
        "KCP idempotent handshake");
    var payload = new byte[NetworkLimits.MaxPacketSize];
    new Random(17).NextBytes(payload);
    client.Send(0, payload);
    for (int i = 0; i < 100; ++i) client.Send(0, BitConverter.GetBytes(i));
    Until(() => { Tick(); return host.Count >= 102; }, "KCP reliable ordered delivery", 10);
    Check(packets > 3 && held == null && host[1].Payload!.SequenceEqual(payload) && host.Count == 102 &&
        host.Skip(2).Select((e, i) => e.Kind == Data && BitConverter.ToInt32(e.Payload!) == i).All(x => x),
        "KCP exactly ordered");
    Console.WriteLine("PASS  KCP 64 KiB fragmentation / handshake and data loss / reordered + duplicated datagrams");
}

static void RejectOrigin(WebSocketTransport server, string path, string origin)
{
    using var socket = new ClientWebSocket();
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    socket.Options.Proxy = null;
    socket.Options.CollectHttpResponseDetails = true;
    socket.Options.SetRequestHeader("Origin", origin);
    var handshake = socket.ConnectAsync(new Uri($"ws://127.0.0.1:{server.Port}{path}"), deadline.Token);
    try { handshake.GetAwaiter().GetResult(); throw new Exception("Invalid origin accepted"); }
    catch (WebSocketException) { }
    Check(socket.HttpStatusCode == HttpStatusCode.Forbidden, "WebSocket origin rejected before upgrade");
    server.Poll(e => throw new Exception($"Unexpected event for rejected origin: {e.Kind}"));
}

static void WebSocketExchange()
{
    const string path = "/rooms/test";
    using var server = WebSocketTransport.Listen(0, 1, path: path);
    RejectOrigin(server, path, "https://ui.example");
    RejectOrigin(server, path, "");
    List<NetworkEvent> host = [], guest = [];
    foreach (var target in new[] { $"ws://127.0.0.1:{server.Port}/wrong", $"wss://127.0.0.1:{server.Port}{path}" })
    {
        using var wrong = WebSocketTransport.Connect(target);
        Until(() =>
        {
            server.Poll(host.Add);
            wrong.Poll(guest.Add);
            return guest.Count > 0;
        }, "WebSocket wrong path or TLS mismatch", 12);
        Check(host.Count == 0 && guest.Single().Kind == Error && !string.IsNullOrEmpty(guest[0].Reason),
            "wrong path or TLS mismatch must not establish a peer");
        guest.Clear();
    }
    using var client = WebSocketTransport.Connect($"ws://127.0.0.1:{server.Port}{path}");
    void Tick() { server.Poll(host.Add); client.Poll(guest.Add); }
    Until(() => { Tick(); return host.Count > 0 && guest.Count > 0; }, "WebSocket connection by URL");
    var id = host.Single().Peer;
    Check(server.IsServer && !client.IsServer && client.Port == server.Port && id != 0 && host[0].Kind == Connected &&
        guest.Single().Kind == Connected && guest[0].Peer == 0, "WebSocket peer IDs and port");
    using var extra = WebSocketTransport.Connect("localhost", server.Port, path);
    bool rejected = false;
    Until(() =>
    {
        Tick();
        extra.Poll(e => rejected |= e.Kind is Error or Disconnected);
        return rejected;
    }, "WebSocket full");
    Check(host.Count == 1 && guest.Count == 1, "WebSocket full room leaves peers connected");
    foreach (int length in new[] { 0, NetworkLimits.MaxPacketSize + 1 })
    {
        try { server.Send(id, new byte[length]); throw new Exception("WebSocket invalid size accepted"); }
        catch (ArgumentOutOfRangeException) { }
    }
    client.Send(0, [8, 6, 4]);
    for (int i = 0; i < 32; ++i) server.Send(id, BitConverter.GetBytes(i));
    Until(() => { Tick(); return host.Count >= 2 && guest.Count >= 33; }, "WebSocket bidirectional");
    Check(host[1].Kind == Data && host[1].Peer == id && host[1].Payload is [8, 6, 4] &&
        guest.Skip(1).Select((e, i) => e.Kind == Data && e.Peer == 0 && BitConverter.ToInt32(e.Payload!) == i)
            .All(ok => ok), "WebSocket ordered messages");
    server.Disconnect(id);
    server.Disconnect(id);
    Until(() => { Tick(); return host[^1].Kind == Disconnected && guest[^1].Kind == Disconnected; }, "WebSocket disconnect");
    Tick();
    Check(host.Count == 3 && guest.Count == 34, "WebSocket single disconnect");
    using var replacement = WebSocketTransport.Connect("127.0.0.1", server.Port, path);
    Until(() =>
    {
        server.Poll(host.Add);
        replacement.Poll(e => { if (e.Kind == Connected) replacement.Dispose(); });
        return host.Count >= 5;
    }, "WebSocket rejoin and shutdown");
    Check(host[3].Kind == Connected && host[3].Peer != id && host[4].Kind == Disconnected, "WebSocket fresh peer");
    Console.WriteLine("PASS  WebSocket URL / custom path / capacity / ordered messages / rejoin / callback shutdown");
}

static void WebSocketInterop()
{
    const string origin = "https://ui.example";
    using var server = WebSocketTransport.Listen(0, 2, "127.0.0.1", "/game", origin);
    var address = new Uri($"ws://127.0.0.1:{server.Port}/game");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var token = timeout.Token;
    List<NetworkEvent> host = [];
    void PumpUntil(Func<bool> done, string name) => Until(() => { server.Poll(host.Add); return done(); }, name);
    ulong Connect(ClientWebSocket socket)
    {
        int index = host.Count;
        socket.Options.Proxy = null;
        socket.Options.SetRequestHeader("Origin", origin);
        var handshake = socket.ConnectAsync(address, token);
        PumpUntil(() => handshake.IsCompleted && (host.Count > index || !handshake.IsCompletedSuccessfully), ".NET handshake");
        handshake.GetAwaiter().GetResult();
        Check(host[index].Kind == Connected && host[index].Peer != 0, ".NET peer connected");
        return host[index].Peer;
    }
    void Send(ClientWebSocket socket, ReadOnlyMemory<byte> bytes, WebSocketMessageType type, bool end)
    {
        var sent = socket.SendAsync(bytes, type, end, token).AsTask();
        PumpUntil(() => sent.IsCompleted, ".NET WebSocket send");
        sent.GetAwaiter().GetResult();
    }
    void ExpectClose(ClientWebSocket socket, WebSocketCloseStatus status)
    {
        var result = socket.ReceiveAsync(new ArraySegment<byte>(new byte[1]), token).GetAwaiter().GetResult();
        Check(result.MessageType == WebSocketMessageType.Close && result.CloseStatus == status, $"WebSocket close code {status}");
    }
    RejectOrigin(server, "/game", origin + ".unrelated.example");
    using var good = new ClientWebSocket();
    var id = Connect(good);
    var packet = new byte[NetworkLimits.MaxPacketSize];
    new Random(12).NextBytes(packet);
    Send(good, packet.AsMemory(0, 11), WebSocketMessageType.Binary, false);
    Send(good, packet.AsMemory(11), WebSocketMessageType.Binary, false);
    Send(good, ReadOnlyMemory<byte>.Empty, WebSocketMessageType.Binary, true);
    PumpUntil(() => host.Count >= 2, ".NET fragmented binary");
    Check(host.Count == 2 && host[1].Kind == Data && host[1].Peer == id && host[1].Payload!.SequenceEqual(packet),
        "WebSocket binary fragments produce exactly one packet");

    foreach (var (type, length, reason) in new[]
    {
        (WebSocketMessageType.Text, 1, WebSocketCloseStatus.InvalidMessageType),
        (WebSocketMessageType.Binary, 0, WebSocketCloseStatus.InvalidPayloadData),
        (WebSocketMessageType.Binary, NetworkLimits.MaxPacketSize + 1, WebSocketCloseStatus.MessageTooBig)
    })
    {
        using var other = new ClientWebSocket();
        ulong bad = Connect(other);
        int index = host.Count;
        int split = length / 2;
        if (split > 0) Send(other, packet.AsMemory(0, split), type, false);
        Send(other, new byte[length - split], type, true);
        PumpUntil(() => host.Count > index, $"WebSocket reject {type} length {length}");
        Check(host.Count == index + 1 && host[index].Kind == Disconnected && host[index].Peer == bad,
            "WebSocket invalid message only disconnects its sender");
        ExpectClose(other, reason);
    }
    server.Send(id, packet);
    var reply = new byte[packet.Length + 1];
    int offset = 0;
    while (true)
    {
        var receive = good.ReceiveAsync(reply.AsMemory(offset), token).AsTask();
        PumpUntil(() => receive.IsCompleted, "WebSocket server reply");
        var frame = receive.GetAwaiter().GetResult();
        Check(frame.MessageType == WebSocketMessageType.Binary && offset + frame.Count <= packet.Length,
            "WebSocket reply type and length");
        offset += frame.Count;
        if (frame.EndOfMessage) break;
    }
    Check(reply.AsSpan(0, offset).SequenceEqual(packet), "WebSocket binary has no extra framing");
    good.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", token).GetAwaiter().GetResult();
    PumpUntil(() => host[^1].Peer == id && host[^1].Kind == Disconnected, "WebSocket close from independent client");
    ExpectClose(good, WebSocketCloseStatus.NormalClosure);
    Console.WriteLine("PASS  .NET ClientWebSocket / origin / fragmented 64 KiB / empty, text and oversized rejection / isolated close");
}

static void WebSocketLobby()
{
    using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
    using var probe = WebSocketTransport.Listen(0);
    var port = probe.Port;
    var url = $"http://127.0.0.1:{port}";
    try { probe.ServeLocalLobby("test"); throw new Exception("lobby allowed without same origin"); }
    catch (InvalidOperationException) { }
    probe.Dispose();
    using var server = WebSocketTransport.Listen(port, allowedOrigin: url);
    HttpStatusCode Get(string path, string? host = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url + path);
        request.Headers.Host = host;
        using var response = http.Send(request);
        return response.StatusCode;
    }
    Check(Get("/") == HttpStatusCode.NotFound, "No HTTP lobby by default");
    server.ServeLocalLobby("<title>联机房间</title>");
    Check(http.GetStringAsync(url + "/?same-origin").GetAwaiter().GetResult() == "<title>联机房间</title>", "local lobby");
    Check(Get("/Game.cgs") == HttpStatusCode.NotFound && Get("/", "example.org") == HttpStatusCode.NotFound &&
        Get("/game") == HttpStatusCode.BadRequest, "lobby exposes one page for loopback only");
    RejectOrigin(server, "/game", "http://localhost:" + port);
    Console.WriteLine("PASS  opt-in HTTP lobby / host, path and origin isolation");
}

static PlaySession Game()
{
    var game = new PlaySession(World.Create(false));
    game.Start();
    game.Network.RegisterPrefab("player", () =>
    {
        var obj = new GameObject("player");
        obj.Add(new NetworkTransform());
        return obj;
    });
    return game;
}

static void Join(string protocol, int port)
{
    using var game = Game();
    var net = game.Network;
    net.StartClient(protocol switch
    {
        "TCP" => TcpTransport.Connect("127.0.0.1", port),
        "KCP" => KcpTransport.Connect("127.0.0.1", port),
        "WebSocket" => WebSocketTransport.Connect("127.0.0.1", port),
        _ => throw new ArgumentException(protocol)
    });
    bool ready = false;
    Until(() =>
    {
        game.Step(.016f);
        Check(net.Active, net.LastError ?? "disconnected");
        if (!ready && net.Room.Players.Count == 2 && net.Objects.Count == 2 && net.LocalPlayer != null)
        {
            net.Room.SetReady(true);
            ready = true;
        }
        return net.Room.Started && net.LocalPlayer?.Actor.Position.X == 3;
    }, "client start and server transform", 10);
}

static void Room(string protocol)
{
    using var game = Game();
    var net = game.Network;
    INetworkTransport transport = protocol switch
    {
        "TCP" => TcpTransport.Listen(0),
        "KCP" => KcpTransport.Listen(0),
        "WebSocket" => WebSocketTransport.Listen(0),
        _ => throw new ArgumentException(protocol)
    };
    int port = transport switch
    {
        TcpTransport tcp => tcp.Port,
        KcpTransport kcp => kcp.Port,
        WebSocketTransport ws => ws.Port,
        _ => throw new ArgumentException(protocol)
    };
    net.StartHost(transport, "player", 2);
    net.Room.SetReady(true);
    var launch = new ProcessStartInfo(Environment.ProcessPath!)
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true
    };
    if (Path.GetFileNameWithoutExtension(launch.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        launch.ArgumentList.Add(typeof(Program).Assembly.Location);
    launch.ArgumentList.Add("--join");
    launch.ArgumentList.Add(protocol);
    launch.ArgumentList.Add(port.ToString());
    using var child = Process.Start(launch)!;
    var errors = child.StandardError.ReadToEndAsync();
    Until(() =>
    {
        game.Step(.016f);
        if (!net.Room.Started && net.Room.Players.Count == 2 && net.Room.AllReady)
        {
            Check(net.Room.StartGame(), "start with two ready players");
            net.Objects.Values.Single(o => !o.IsOwned).Actor.Position = new(3, 0, 0);
        }
        if (!child.HasExited) return false;
        Check(child.ExitCode == 0, errors.GetAwaiter().GetResult());
        return net.Room.Players.Count == 1 && net.Objects.Count == 1;
    }, protocol + " two-process room", 15);
    Console.WriteLine($"PASS  {protocol} two processes / PlaySession / player spawn / ready / server transform / leave");
}

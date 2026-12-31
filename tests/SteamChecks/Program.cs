using CuiGuang.Core;
using CuiGuang.Networking;

// No Steam login, messages or network access. Only the SDK boundary is replaced.
const ulong Lobby = 109775241090123456;
const ulong Host = 101, Guest = 202, Other = 303;

static void Check(bool ok, string description)
{
    if (!ok) throw new InvalidOperationException(description);
}

static void Throws<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new InvalidOperationException($"Expected {typeof(T).Name}");
}

static List<NetworkEvent> Read(SteamTransport transport)
{
    var events = new List<NetworkEvent>();
    transport.Poll(events.Add);
    return events;
}

Check(SteamTransport.ParseLaunchLobby(["game.exe"]) == 0, "No launch invitation");
Check(SteamTransport.ParseLaunchLobby(["game.exe", "+connect_lobby", Lobby.ToString()]) == Lobby, "Launch invitation");
Throws<ArgumentException>(() => SteamTransport.ParseLaunchLobby(["+connect_lobby"]));
Throws<ArgumentException>(() => SteamTransport.ParseLaunchLobby(["+connect_lobby", "abc"]));
Throws<ArgumentException>(() => SteamTransport.Join(1, 42));
Throws<ArgumentOutOfRangeException>(() => SteamTransport.Host(0));
Throws<ArgumentOutOfRangeException>(() => SteamTransport.Host(1, NetworkLimits.MaxPlayers + 1));
if (OperatingSystem.IsWindows() && System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture ==
    System.Runtime.InteropServices.Architecture.X64 && !File.Exists(Path.Combine(AppContext.BaseDirectory, "steam_api64.dll")))
    Throws<FileNotFoundException>(() => SteamTransport.Host(1));
Console.WriteLine("PASS  Steam startup arguments, App ID, capacity, missing SDK checks");

var a = new FakeSteam(Host);
var b = new FakeSteam(Guest);
a.Target = b;
b.Target = a;
using var server = new SteamTransport(a, 1, 2, 0);
using var client = new SteamTransport(b, 1, 0, 0);
Check(a.Capacity == 2 && b.Requested == 0 && server.IsServer && !client.IsServer, "Host and wait");
Throws<InvalidOperationException>(server.InviteFriends);
server.LobbyChanged(Lobby, Host, [Host]);
Check(server.LobbyId == Lobby && !server.Accepts(Guest) && a.Invites == 0, "Non-member rejected");
server.InviteFriends();
Check(a.Invites == 1, "Explicit invite");
client.Invited(Lobby);
client.Invited(Lobby + 1);
Check(b.Requested == Lobby && b.Joins == 1, "No second in-flight join");
server.LobbyChanged(Lobby, Host, [Host, Guest]);
client.LobbyChanged(Lobby, Host, [Host, Guest, Other]);
Check(!client.Accepts(Other) && client.Accepts(Host) && !server.Accepts(Host), "Only owner ↔ member");
Throws<InvalidOperationException>(client.InviteFriends);
byte[] hello = a.Inbox.Peek().Packet;
byte[] stale = hello.ToArray();
stale[0] ^= 1;
server.Received(Other, hello);
server.Received(Guest, stale);
Check(b.Inbox.Count == 0, "Outsider and wrong lobby ignored");
Check(Read(server).Single() == new NetworkEvent(NetworkEventKind.Connected, Guest), "Host peer uses Steam ID");
Check(Read(client).Single() == new NetworkEvent(NetworkEventKind.Connected, 0), "Client peer is zero");
client.Invited(Lobby + 1);
Check(b.Joins == 1, "Active game stays in place");

byte[] full = new byte[NetworkLimits.MaxPacketSize];
full[^1] = 87;
Check(a.LastMode == DeliveryMode.Reliable && b.LastMode == DeliveryMode.Reliable, "Reliable handshake");
server.Send(Guest, [10], DeliveryMode.Unreliable);
Check(a.LastMode == DeliveryMode.Unreliable, "Pose delivery mode reaches Steam");
a.DropUnreliable = true;
server.Send(Guest, [11], DeliveryMode.Unreliable);
Check(server.Accepts(Guest), "Dropped pose does not disconnect the Steam peer");
server.Send(Guest, full);
Check(a.LastMode == DeliveryMode.Reliable, "Reliable delivery remains the default");
client.Send(Other, [1]);
client.Send(0, [20, 21]);
var received = Read(client);
Check(received.Count == 2 && received[0] is { Kind: NetworkEventKind.Data, Peer: 0, Payload: [10] } &&
    received[1].Payload!.SequenceEqual(full), "Ordered transfer and full packet");
Check(Read(server).Single() is { Kind: NetworkEventKind.Data, Peer: Guest, Payload: [20, 21] }, "Return data");
Throws<ArgumentOutOfRangeException>(() => client.Send(0, new byte[NetworkLimits.MaxPacketSize + 1]));
Throws<ArgumentOutOfRangeException>(() => client.Send(0, []));
Console.WriteLine("PASS  Steam invite, lobby and peer admission, handshake, ordered data, size bounds (offline)");

server.Disconnect(Guest);
Check(Read(server).Single().Kind == NetworkEventKind.Disconnected && !server.Accepts(Guest), "Block until leave");
Check(Read(client).Single().Kind == NetworkEventKind.Disconnected && b.Disposed, "Close message and client cleanup");
server.LobbyChanged(Lobby, Host, [Host]);
server.LobbyChanged(Lobby, Host, [Host, Guest]);
server.Received(Guest, hello);
Check(Read(server).Single().Kind == NetworkEventKind.Connected, "Rejoin allowed after leave");
server.Received(Guest, [1]);
Check(Read(server).Single().Kind == NetworkEventKind.Disconnected && a.Closed.Contains(Guest), "Invalid packet isolated");
server.LobbyChanged(Lobby, Host, [Host]);
server.LobbyChanged(Lobby, Host, [Host, Guest]);
server.Received(Guest, hello);
Check(Read(server).Single().Kind == NetworkEventKind.Connected, "Second join");
server.LobbyChanged(Lobby, Host, [Host]);
Check(Read(server).Single().Kind == NetworkEventKind.Disconnected, "Member departure");
server.LobbyChanged(Lobby, Other, [Host, Other]);
Check(Read(server).Single().Kind == NetworkEventKind.Error && a.Disposed && server.LobbyId == 0, "No host migration");
Check(Read(server).Count == 0, "Idempotent cleanup");

var c = new FakeSteam(Guest);
using var invalid = new SteamTransport(c, 1, 0, Lobby);
Check(c.Requested == Lobby, "Direct lobby join");
invalid.LobbyChanged(Lobby, Guest, [Guest]);
Check(Read(invalid).Single().Kind == NetworkEventKind.Error && c.Disposed, "Client cannot become host");
Console.WriteLine("PASS  Steam departure, malformed input, rejoin, owner change, cleanup (offline)");

var hostApi = new FakeSteam(Host);
var guestApi = new FakeSteam(Guest);
hostApi.Target = guestApi;
guestApi.Target = hostApi;
using var hostGame = new PlaySession(World.Create(false));
using var guestGame = new PlaySession(World.Create(false));
hostGame.Start();
guestGame.Start();
var hosting = new SteamTransport(hostApi, 1, 2, 0);
var joining = new SteamTransport(guestApi, 1, 0, Lobby);
var hostNetwork = hostGame.Network;
var guestNetwork = guestGame.Network;
hostNetwork.RegisterPrefab("hero", () => new GameObject("Hero"));
guestNetwork.RegisterPrefab("hero", () => new GameObject("Hero"));
hostNetwork.StartHost(hosting, "hero", 2);
guestNetwork.StartClient(joining);
hosting.LobbyChanged(Lobby, Host, [Host, Guest]);
joining.LobbyChanged(Lobby, Host, [Host, Guest]);
for (int i = 0; i < 4; ++i) { hostGame.Step(.05f); guestGame.Step(.05f); }
Check(hostNetwork.Room.Players.Count == 2 && guestNetwork.Objects.Count == 2 &&
    guestNetwork.LocalPlayer != null && hostNetwork.LocalPlayerId != guestNetwork.LocalPlayerId, "Player replication");
hostNetwork.Room.SetReady(true);
guestNetwork.Room.SetReady(true);
hostGame.Step(.05f);
Check(hostNetwork.Room.StartGame(), "Server starts when all peers are ready");
guestGame.Step(.05f);
Check(guestNetwork.Room.Started, "Ready state replicated");
guestNetwork.Stop();
hosting.LobbyChanged(Lobby, Host, [Host]);
hostGame.Step(.05f);
Check(hostNetwork.Objects.Count == 1 && hostNetwork.Room.Players.Count == 1, "Dropped player's objects removed");
hostNetwork.Stop();
Check(hostApi.Disposed && guestApi.Disposed, "Steam shutdown on NetworkManager.Stop");
Console.WriteLine("PASS  PlaySession host + client, players, start game, exit through Steam transport (offline)");

sealed class FakeSteam(ulong id) : ISteamApi
{
    SteamTransport session = null!;
    public ulong UserId => id;
    public int Capacity, Invites, Joins;
    public ulong Requested;
    public bool Disposed;
    public FakeSteam Target = null!;
    public readonly Queue<(ulong Peer, byte[] Packet)> Inbox = [];
    public readonly HashSet<ulong> Closed = [];
    public void Initialize(SteamTransport transport, uint appId) => session = transport;
    public ulong LaunchLobby() => 0;
    public void CreateLobby(int capacity) => Capacity = capacity;
    public void JoinLobby(ulong lobbyId) { Requested = lobbyId; Joins++; }
    public void Invite() => Invites++;
    public void Poll()
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        while (Inbox.TryDequeue(out var item)) session.Received(item.Peer, item.Packet);
    }
    public DeliveryMode? LastMode;
    public bool DropUnreliable;
    public bool Send(ulong remote, byte[] packet, DeliveryMode mode)
    {
        LastMode = mode;
        if (DropUnreliable && mode == DeliveryMode.Unreliable) return false;
        if (remote != Target.UserId) throw new InvalidOperationException("Unexpected target");
        Target.Inbox.Enqueue((id, packet));
        return true;
    }
    public void Close(ulong remote) => Closed.Add(remote);
    public void Dispose() => Disposed = true;
}

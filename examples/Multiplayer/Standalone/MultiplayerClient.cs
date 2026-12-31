using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Numerics;
using CuiGuang.Core;
using static CuiGuang.Runtime.MultiplayerProtocol;

namespace CuiGuang.Runtime;

/// <summary>One TCP participant. Networking never accesses the live scene on a background thread.</summary>
public sealed class MultiplayerClient : IAsyncDisposable
{
    readonly object sync = new();
    readonly TcpClient socket;
    readonly NetworkStream stream;
    readonly CancellationTokenSource stop = new();
    readonly byte[] incoming = new byte[MaxFrame];
    Dictionary<int, PlayerState> players = [];
    PlayerState outgoing;
    Task? shutdown;
    bool connected;
    public int Id { get; }
    public bool Connected { get { lock (sync) return connected; } }
    public Task Completion { get; private set; } = Task.CompletedTask;
    public PlayerState[] Players { get { lock (sync) return players.Values.ToArray(); } }

    MultiplayerClient(TcpClient connection, int assignedId)
    {
        socket = connection;
        stream = connection.GetStream();
        Id = assignedId;
        outgoing = new(Id, default, default);
    }

    /// <summary>Returns after the server assigns an ID and sends the first complete roster.</summary>
    public static async Task<MultiplayerClient> ConnectAsync(int port, string host = "127.0.0.1",
        CancellationToken cancellationToken = default)
    {
        using var handshake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        handshake.CancelAfter(Handshake);
        var socket = new TcpClient { NoDelay = true };
        MultiplayerClient? client = null;
        try
        {
            await socket.ConnectAsync(host, port, handshake.Token).ConfigureAwait(false);
            var stream = socket.GetStream();
            await stream.WriteAsync(Greeting(), handshake.Token).ConfigureAwait(false);
            byte[] welcome = new byte[8];
            await ReadFrame(stream, welcome, 8, 8, handshake.Token).ConfigureAwait(false);
            int id = BinaryPrimitives.ReadInt32BigEndian(welcome.AsSpan(4));
            if (id <= 0 || !welcome.AsSpan(0, 4).SequenceEqual(Hello))
                throw new InvalidDataException("Invalid multiplayer welcome.");
            client = new(socket, id);
            await client.ReadSnapshotAsync(handshake.Token).ConfigureAwait(false);
            client.connected = true;
            client.Completion = client.RunAsync(client.stop.Token);
            return client;
        }
        catch
        {
            socket.Dispose();
            client?.stop.Dispose();
            throw;
        }
    }

    public bool TryGetPlayer(int id, out PlayerState state)
    {
        lock (sync) return players.TryGetValue(id, out state);
    }

    /// <summary>Replace the next outgoing pose. Repeated calls within a tick never queue stale states.</summary>
    public bool TryPublish(Vector3 position, Vector3 rotation)
    {
        if (!PlayerState.InRange(position) || !PlayerState.InRange(rotation)) return false;
        lock (sync)
        {
            if (!connected) return false;
            outgoing = new(Id, position, rotation);
            return true;
        }
    }

    public bool TryPublish(GameObject actor) => actor.Parent == null && TryPublish(actor.Position, actor.Rotation);

    async Task ReadSnapshotAsync(CancellationToken token)
    {
        int length = await ReadFrame(stream, incoming, RecordSize, MaxFrame, token).ConfigureAwait(false);
        var snapshot = new Dictionary<int, PlayerState>(length / RecordSize);
        for (int offset = 0; offset < length; offset += RecordSize)
        {
            int id = BinaryPrimitives.ReadInt32BigEndian(incoming.AsSpan(offset));
            if (id <= 0 || !snapshot.TryAdd(id, ReadPose(incoming.AsSpan(offset + 4), id)))
                throw new InvalidDataException("Invalid or duplicate player ID.");
        }
        if (!snapshot.ContainsKey(Id)) throw new InvalidDataException("Own player missing from snapshot.");
        lock (sync) players = snapshot;
    }

    async Task ReceiveAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        while (!token.IsCancellationRequested)
        {
            deadline.CancelAfter(MultiplayerProtocol.Timeout);
            await ReadSnapshotAsync(deadline.Token).ConfigureAwait(false);
        }
    }

    async Task SendAsync(CancellationToken token)
    {
        using var timer = new PeriodicTimer(Interval);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        byte[] frame = Frame(PoseSize);
        while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
        {
            lock (sync) WritePose(frame.AsSpan(4), outgoing);
            deadline.CancelAfter(MultiplayerProtocol.Timeout);
            await stream.WriteAsync(frame, deadline.Token).ConfigureAwait(false);
        }
    }

    async Task RunAsync(CancellationToken token)
    {
        try { await Duplex(socket, token, ReceiveAsync, SendAsync).ConfigureAwait(false); }
        finally
        {
            socket.Dispose();
            lock (sync)
            {
                connected = false;
                players.Clear();
            }
        }
    }

    async Task ShutdownAsync()
    {
        stop.Cancel();
        try { await Completion.ConfigureAwait(false); }
        finally { stop.Dispose(); }
    }

    public ValueTask DisposeAsync()
    {
        lock (sync) return new(shutdown ??= ShutdownAsync());
    }
}

/// <summary>Projects remote players into one scene. Call Sync and Dispose on the game thread, outside scene iteration.</summary>
public sealed class MultiplayerReplicas : IDisposable
{
    readonly Scene scene;
    readonly MultiplayerClient client;
    readonly Func<int, GameObject> factory;
    readonly Dictionary<int, GameObject> actors = [];
    readonly HashSet<int> seen = [];
    bool disposed;

    public MultiplayerReplicas(Scene scene, MultiplayerClient client, Func<int, GameObject> factory)
    {
        this.scene = scene;
        this.client = client;
        this.factory = factory;
    }

    public GameObject? Find(int playerId) => actors.GetValueOrDefault(playerId);

    public void Sync()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        seen.Clear();
        foreach (var player in client.Players)
        {
            if (player.Id == client.Id) continue;
            seen.Add(player.Id);
            if (!actors.TryGetValue(player.Id, out var actor))
            {
                actor = factory(player.Id);
                if (actor == null || actor.Parent != null || actor.Source is World.Camera or World.Light || scene.Objects.Contains(actor))
                    throw new InvalidOperationException("The replica factory must return a new, unparented game object.");
                actors.Add(player.Id, actor);
                scene.Objects.Add(actor);
            }
            player.TryApply(actor);
        }
        foreach (int id in actors.Keys.Where(id => !seen.Contains(id)).ToArray())
        {
            scene.RemoveTree(actors[id]);
            actors.Remove(id);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var actor in actors.Values) scene.RemoveTree(actor);
        actors.Clear();
    }
}

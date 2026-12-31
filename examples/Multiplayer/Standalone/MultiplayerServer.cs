using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using static CuiGuang.Runtime.MultiplayerProtocol;

namespace CuiGuang.Runtime;

/// <summary>Small trusted-LAN relay. Binds to loopback unless the caller explicitly selects another interface.</summary>
public sealed class MultiplayerServer : IAsyncDisposable
{
    sealed class Peer(TcpClient socket)
    {
        public readonly TcpClient Socket = socket;
        public Task Work = Task.CompletedTask;
        public PlayerState State;
    }

    readonly object sync = new();
    readonly HashSet<Peer> peers = [];
    readonly CancellationTokenSource stop = new();
    readonly TcpListener listener;
    readonly Task accepting;
    int lastId;
    int connected;
    Task? shutdown;
    public int Port { get; }
    public int Capacity { get; }
    public int PlayerCount { get { lock (sync) return connected; } }

    public MultiplayerServer(int port = 0, int capacity = 16, string bindAddress = "127.0.0.1")
    {
        if (capacity is < 1 or > MaxPlayers) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
        listener = new TcpListener(IPAddress.Parse(bindAddress), port);
        listener.Start(capacity);
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        accepting = AcceptAsync(stop.Token);
    }

    async Task AcceptAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var socket = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
                var peer = new Peer(socket);
                lock (sync)
                {
                    // Count incomplete handshakes too. They expire after five seconds.
                    if (peers.Count >= Capacity || token.IsCancellationRequested)
                    {
                        socket.Dispose();
                        continue;
                    }
                    peers.Add(peer);
                }
                peer.Work = ServeAsync(peer, token);
            }
        }
        catch (Exception e) when (token.IsCancellationRequested && Closed(e)) { }
    }

    async Task ServeAsync(Peer peer, CancellationToken token)
    {
        try
        {
            peer.Socket.NoDelay = true;
            var stream = peer.Socket.GetStream();
            using (var handshake = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                handshake.CancelAfter(Handshake);
                byte[] hello = new byte[4];
                await ReadFrame(stream, hello, 4, 4, handshake.Token).ConfigureAwait(false);
                if (!hello.AsSpan().SequenceEqual(Hello)) return;
                lock (sync)
                {
                    if (lastId == int.MaxValue) return;
                    peer.State = new(++lastId, default, default);
                    connected++;
                }
                await stream.WriteAsync(Greeting(peer.State.Id), handshake.Token).ConfigureAwait(false);
            }
            await Duplex(peer.Socket, token, ct => ReceiveAsync(peer, stream, ct),
                ct => SendAsync(stream, ct)).ConfigureAwait(false);
        }
        catch (Exception e) when (Closed(e)) { }
        finally
        {
            lock (sync)
            {
                peers.Remove(peer);
                if (peer.State.Id != 0) connected--;
            }
            peer.Socket.Dispose();
        }
    }

    async Task ReceiveAsync(Peer peer, NetworkStream stream, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        byte[] buffer = new byte[PoseSize];
        while (!token.IsCancellationRequested)
        {
            deadline.CancelAfter(MultiplayerProtocol.Timeout);
            await ReadFrame(stream, buffer, PoseSize, PoseSize, deadline.Token).ConfigureAwait(false);
            var pose = ReadPose(buffer, peer.State.Id);
            lock (sync) peer.State = pose;
        }
    }

    int WriteSnapshot(byte[] buffer)
    {
        lock (sync)
        {
            int length = connected * RecordSize;
            BinaryPrimitives.WriteInt32BigEndian(buffer, length);
            int offset = 4;
            foreach (var peer in peers)
            {
                if (peer.State.Id == 0) continue;
                BinaryPrimitives.WriteInt32BigEndian(buffer.AsSpan(offset), peer.State.Id);
                WritePose(buffer.AsSpan(offset + 4), peer.State);
                offset += RecordSize;
            }
            return offset;
        }
    }

    async Task SendAsync(NetworkStream stream, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var timer = new PeriodicTimer(Interval);
        byte[] frame = new byte[4 + MaxFrame];
        do
        {
            int count = WriteSnapshot(frame);
            deadline.CancelAfter(MultiplayerProtocol.Timeout);
            await stream.WriteAsync(frame.AsMemory(0, count), deadline.Token).ConfigureAwait(false);
        } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
    }

    async Task ShutdownAsync()
    {
        stop.Cancel();
        listener.Stop();
        try { await accepting.ConfigureAwait(false); }
        finally
        {
            Task[] workers;
            lock (sync) workers = peers.Select(peer => peer.Work).ToArray();
            try { await Task.WhenAll(workers).ConfigureAwait(false); }
            finally { stop.Dispose(); }
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (sync) return new(shutdown ??= ShutdownAsync());
    }
}

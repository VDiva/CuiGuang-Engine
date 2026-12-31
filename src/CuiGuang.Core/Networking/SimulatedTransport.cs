namespace CuiGuang.Networking;

/// <summary>
/// Game-thread test adapter. Wrap both endpoints with 50 ms outbound latency to model 100 ms RTT.
/// Only unreliable datagrams can be dropped. Connect and disconnect events are immediate.
/// Poll advances the send queue, with no background timers or sleeps.
/// </summary>
public sealed class SimulatedTransport : INetworkTransport
{
    const int MaxQueuedPackets = 8192, MaxQueuedBytes = 8 * 1024 * 1024;
    readonly record struct Pending(long Time, ulong Peer, byte[] Data, DeliveryMode Mode);
    readonly Queue<Pending> queue = [];
    readonly INetworkTransport inner;
    readonly TimeProvider clock;
    readonly TimeSpan latency;
    readonly double loss;
    readonly Random random;
    int queuedBytes;
    bool disposed;

    public SimulatedTransport(INetworkTransport transport, int oneWayLatencyMs = 50,
        double unreliableLossRate = .02, int? seed = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        if (oneWayLatencyMs < 0) throw new ArgumentOutOfRangeException(nameof(oneWayLatencyMs));
        if (unreliableLossRate is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(unreliableLossRate));
        inner = transport;
        clock = timeProvider ?? TimeProvider.System;
        latency = TimeSpan.FromMilliseconds(oneWayLatencyMs);
        loss = unreliableLossRate;
        random = seed.HasValue ? new Random(seed.Value) : Random.Shared;
    }

    public bool IsServer => inner.IsServer;
    public int PendingPackets => queue.Count;
    public long DroppedPackets { get; private set; }

    public void Send(ulong peer, byte[] payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        Send(peer, payload.AsSpan());
    }

    public void Send(ulong peer, ReadOnlySpan<byte> payload, DeliveryMode mode = DeliveryMode.Reliable)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (payload.Length is < 1 or > NetworkLimits.MaxPacketSize) throw new ArgumentOutOfRangeException(nameof(payload));
        bool full = queue.Count >= MaxQueuedPackets || queuedBytes + payload.Length > MaxQueuedBytes;
        if (mode == DeliveryMode.Unreliable && (full || random.NextDouble() < loss))
        {
            DroppedPackets++;
            return;
        }
        if (full) throw new InvalidOperationException("弱网模拟发送队列已满。");
        if (latency == TimeSpan.Zero) { inner.Send(peer, payload, mode); return; }
        queue.Enqueue(new(clock.GetTimestamp(), peer, payload.ToArray(), mode));
        queuedBytes += payload.Length;
    }

    public void Poll(Action<NetworkEvent> dispatch)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        inner.Poll(e =>
        {
            if (e.Kind == NetworkEventKind.Disconnected) Discard(e.Peer);
            dispatch(e);
        });
        long now = clock.GetTimestamp();
        while (!disposed && queue.TryPeek(out var next) && clock.GetElapsedTime(next.Time, now) >= latency)
        {
            queue.Dequeue();
            queuedBytes -= next.Data.Length;
            inner.Send(next.Peer, next.Data, next.Mode);
        }
    }

    void Discard(ulong peer)
    {
        // Prevent an old session's queued data from reaching a reconnect with the same transport ID.
        int count = queue.Count;
        while (count-- > 0)
        {
            var item = queue.Dequeue();
            if (item.Peer == peer) queuedBytes -= item.Data.Length;
            else queue.Enqueue(item);
        }
    }

    public void Disconnect(ulong peer)
    {
        Discard(peer);
        inner.Disconnect(peer);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        queue.Clear();
        queuedBytes = 0;
        inner.Dispose();
    }
}

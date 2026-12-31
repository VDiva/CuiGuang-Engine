namespace CuiGuang.Networking;

/// <summary>One fixed-step input. ServerTick is the last server snapshot the owner has seen.</summary>
public readonly record struct PredictedInput<TInput>(ulong Sequence, ulong ServerTick, TInput Value)
    where TInput : unmanaged;

/// <summary>
/// Per-spawn owner prediction. Use a deterministic, side-effect-free fixed-step function.
/// Send each accepted command over the existing ordered Command channel. Keep the predicted
/// transform separate from NetworkTransform interpolation on the owning client.
/// </summary>
public sealed class ClientPrediction<TState, TInput>
    where TState : unmanaged where TInput : unmanaged
{
    readonly Func<TState, TInput, TState> simulate;
    readonly Queue<PredictedInput<TInput>> pending = [];
    readonly int capacity;
    ulong issued;

    public ClientPrediction(TState initialState, Func<TState, TInput, TState> simulate, int capacity = 128)
    {
        ArgumentNullException.ThrowIfNull(simulate);
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        State = initialState;
        this.simulate = simulate;
        this.capacity = capacity;
    }

    public TState State { get; private set; }
    public ulong ServerTick { get; private set; }
    public ulong Acknowledged { get; private set; }
    public int PendingCount => pending.Count;

    /// <summary>Apply immediately. When the history is full, pause prediction until the next acknowledgement.</summary>
    public bool TryPredict(TInput input, out PredictedInput<TInput> command)
    {
        command = default;
        if (pending.Count >= capacity) return false;
        var next = checked(issued + 1);
        var state = simulate(State, input);
        command = new(next, ServerTick, input);
        pending.Enqueue(command);
        issued = next;
        State = state;
        return true;
    }

    /// <summary>Accept a newer authoritative snapshot. Replay only inputs after its cumulative acknowledgement.</summary>
    public bool Reconcile(ulong serverTick, ulong acknowledged, TState authoritativeState)
    {
        if (serverTick <= ServerTick || acknowledged < Acknowledged || acknowledged > issued) return false;
        var state = authoritativeState;
        foreach (var item in pending)
            if (item.Sequence > acknowledged) state = simulate(state, item.Value);
        while (pending.TryPeek(out var item) && item.Sequence <= acknowledged) pending.Dequeue();
        ServerTick = serverTick;
        Acknowledged = acknowledged;
        State = state;
        return true;
    }
}

/// <summary>
/// One server-side queue per spawned owner. Only enqueue from an ownership-checked Command handler.
/// Advance once per fixed tick, even while idle. Publish Tick, Acknowledged and the resulting state
/// together. The game validates input values and computes movement, never trusting a client pose or dt.
/// </summary>
public sealed class ServerInputQueue<TInput> where TInput : unmanaged
{
    readonly Queue<PredictedInput<TInput>> queue = [];
    readonly ulong maxAgeTicks;
    readonly int capacity;
    ulong received;

    public ServerInputQueue(ulong maxAgeTicks = 60, int capacity = 128)
    {
        if (maxAgeTicks == 0) throw new ArgumentOutOfRangeException(nameof(maxAgeTicks));
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        this.maxAgeTicks = maxAgeTicks;
        this.capacity = capacity;
    }

    public ulong Tick { get; private set; }
    public ulong Acknowledged { get; private set; }
    public int Count => queue.Count;
    public ulong ExpiredCount { get; private set; }

    public bool TryEnqueue(PredictedInput<TInput> command)
    {
        if (command.Sequence <= received || command.ServerTick > Tick || queue.Count >= capacity) return false;
        queue.Enqueue(command);
        received = command.Sequence;
        return true;
    }

    /// <summary>Consume at most one movement step. Expired inputs are acknowledged without being applied.</summary>
    public bool Advance(out TInput input)
    {
        Tick = checked(Tick + 1);
        while (queue.TryDequeue(out var command))
        {
            Acknowledged = command.Sequence;
            if (Tick - command.ServerTick <= maxAgeTicks)
            {
                input = command.Value;
                return true;
            }
            ExpiredCount++;
        }
        input = default;
        return false;
    }
}

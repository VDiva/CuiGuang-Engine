using System.Collections.Concurrent;

namespace FrameWork;

// Scoped to explicit framework jobs. Never replace the host's dispatcher
// outside a continuation, including when a callback fails.
internal sealed class GameContext : SynchronizationContext
{
    readonly ConcurrentQueue<(SendOrPostCallback Callback,object? State)> pending = new();
    readonly int threadId = Environment.CurrentManagedThreadId;
    volatile bool stopped;
    public override void Post(SendOrPostCallback callback,object? state)
    {
        if (!stopped) pending.Enqueue((callback,state));
    }
    public void Run(Func<Task> start)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (Environment.CurrentManagedThreadId == threadId) Dispatch(_ => Observe(start),null);
        else Post(_ => Observe(start),null);
    }
    static async void Observe(Func<Task> start)
    {
        try { await start(); }
        catch (Exception ex) { CuiGuang.Debug.Log(ex.GetBaseException().Message); }
    }
    void Dispatch(SendOrPostCallback callback,object? state)
    {
        var previous = Current;
        try { SetSynchronizationContext(this); callback(state); }
        catch (Exception ex) { CuiGuang.Debug.Log(ex.GetBaseException().Message); }
        finally { SetSynchronizationContext(previous); }
    }
    internal void Pump()
    {
        if (pending.IsEmpty) return;
        for (int i = pending.Count; i > 0 && pending.TryDequeue(out var next); --i)
            Dispatch(next.Callback,next.State);
    }
    internal void Stop() { stopped = true; pending.Clear(); }
}

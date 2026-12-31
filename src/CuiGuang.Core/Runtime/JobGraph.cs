namespace CuiGuang.Runtime;

/// <summary>Each job waits only for its declared predecessors. Dependencies name earlier jobs.</summary>
public sealed class JobGraph
{
    readonly Dictionary<string,(Func<CancellationToken,Task> work, string[] dependencies)> jobs = new();
    public void Add(string name, Func<CancellationToken,Task> work, params string[] after)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(work);
        foreach (var key in after)
            if (!jobs.ContainsKey(key)) throw new ArgumentException("未定义的前置任务 " + key);
        jobs.Add(name, (work, after.ToArray()));
    }

    public async Task RunAsync(int workers, CancellationToken token = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
        using var slots = new SemaphoreSlim(workers);
        var pending = new Dictionary<string,Task>();
        foreach (var (name,job) in jobs)
        {
            var required = Task.WhenAll(job.dependencies.Select(key => pending[key]));
            pending.Add(name, Execute(job.work, required));
        }
        await Task.WhenAll(pending.Values).ConfigureAwait(false);
        async Task Execute(Func<CancellationToken,Task> work, Task required)
        {
            await required.ConfigureAwait(false);
            await slots.WaitAsync(token).ConfigureAwait(false);
            try { await Task.Run(() => work(token), token).ConfigureAwait(false); }
            finally { slots.Release(); }
        }
    }
}

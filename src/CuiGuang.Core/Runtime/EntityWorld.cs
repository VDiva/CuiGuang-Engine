namespace CuiGuang.Runtime;

/// <summary>Entity IDs are local to one world. A generation prevents use after removal.</summary>
public readonly record struct Entity(int Index, long Generation);
public delegate void EntityStep<T>(Entity entity, ref T value) where T : struct;
public delegate void EntityStep<T,U>(Entity entity, ref T value, ref U other) where T : struct where U : struct;

/// <summary>Dense component arrays. Structural changes must be made outside a query.</summary>
public sealed class EntityWorld
{
    interface IStore { void Remove(int id); }
    sealed class Store<T> : IStore where T : struct
    {
        public readonly Dictionary<int,int> Slots = [];
        public int[] Ids = new int[16];
        public T[] Values = new T[16];

        public void Put(int id, T value)
        {
            if (!Slots.TryGetValue(id, out int slot))
            {
                slot = Slots.Count;
                if (slot == Ids.Length)
                {
                    Array.Resize(ref Ids, checked(slot * 2));
                    Array.Resize(ref Values, Ids.Length);
                }
                Slots.Add(id, slot);
                Ids[slot] = id;
            }
            Values[slot] = value;
        }
        public void Remove(int id)
        {
            if (!Slots.Remove(id, out int slot)) return;
            int last = Slots.Count;
            if (slot != last)
            {
                Ids[slot] = Ids[last];
                Slots[Ids[slot]] = slot;
                Values[slot] = Values[last];
            }
            Values[last] = default;
        }
    }

    readonly Dictionary<Type,IStore> stores = [];
    readonly List<long> generations = [];
    readonly Stack<int> free = [];
    long serial;
    bool iterating;
    public int Count => generations.Count - free.Count;
    public bool Alive(Entity id) => (uint)id.Index < generations.Count && id.Generation > 0 && generations[id.Index] == id.Generation;
    void Check(Entity id)
    {
        if (!Alive(id)) throw new InvalidOperationException("实体已失效");
    }
    void CheckStructural()
    {
        if (iterating) throw new InvalidOperationException("请在查询结束后增删实体或组件");
    }
    public Entity Create()
    {
        CheckStructural();
        if (!free.TryPop(out int i)) { i = generations.Count; generations.Add(0); }
        return new(i, generations[i] = checked(++serial));
    }
    public void Destroy(Entity id)
    {
        CheckStructural(); Check(id);
        foreach (var store in stores.Values) store.Remove(id.Index);
        generations[id.Index] = 0;
        free.Push(id.Index);
    }
    Store<T> Table<T>() where T : struct
    {
        if (!stores.TryGetValue(typeof(T), out var store))
            stores.Add(typeof(T), store = new Store<T>());
        return (Store<T>)store;
    }
    public void Set<T>(Entity id, T value) where T : struct
    {
        CheckStructural(); Check(id); Table<T>().Put(id.Index, value);
    }
    public void Remove<T>(Entity id) where T : struct
    {
        CheckStructural(); Check(id); Table<T>().Remove(id.Index);
    }
    public bool TryGet<T>(Entity id, out T result) where T : struct
    {
        if (Alive(id) && stores.TryGetValue(typeof(T), out var data) && data is Store<T> table
            && table.Slots.TryGetValue(id.Index, out var slot))
        { result = table.Values[slot]; return true; }
        result = default;
        return false;
    }
    public void Each<T>(EntityStep<T> step, int workers = 1) where T : struct
    {
        CheckStructural();
        var table = Table<T>();
        Visit(table.Slots.Count, workers, i =>
        {
            var key = table.Ids[i];
            step(new(key, generations[key]), ref table.Values[i]);
        });
    }
    public void Each<T,U>(EntityStep<T,U> step, int workers = 1) where T : struct where U : struct
    {
        CheckStructural();
        if (typeof(T) == typeof(U)) throw new ArgumentException("需要两种不同的组件类型");
        var a = Table<T>(); var b = Table<U>();
        Visit(a.Slots.Count, workers, i =>
        {
            var key = a.Ids[i];
            if (b.Slots.TryGetValue(key, out var j))
                step(new(key, generations[key]), ref a.Values[i], ref b.Values[j]);
        });
    }
    void Visit(int count, int workers, Action<int> action)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(workers, 1);
        iterating = true;
        try
        {
            if (workers == 1) { for (int i = 0; i < count; i++) action(i); }
            else Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = workers }, action);
        }
        finally { iterating = false; }
    }
}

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

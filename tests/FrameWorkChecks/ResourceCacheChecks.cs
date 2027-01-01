using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Runtime;

internal sealed class CacheNode : DataAsset
{
    public CacheNode? other = null;
    public int Thread { get; private set; }
    public static int Enables;
    void OnEnable() { Thread = Environment.CurrentManagedThreadId; Enables++; }
}

static class ResourceCacheChecks
{
    static void Require(bool ok,string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    static T Pump<T>(PlaySession session, Task<T> task)
    {
        long timeout = Environment.TickCount64 + 5000;
        while (!task.IsCompleted)
        {
            if (Environment.TickCount64 >= timeout) throw new TimeoutException("Async resource completion");
            session.Step(.01f);
            Thread.Sleep(1);
        }
        return task.GetAwaiter().GetResult();
    }

    static void Cancelled(Task task)
    {
        try { task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { return; }
        throw new InvalidOperationException("Stale resource task completed successfully.");
    }

    public static void Run(string parent)
    {
        var root = Path.Combine(parent,"AsyncContent");
        var dir = Directory.CreateDirectory(Path.Combine(root,"Assets","Music")).FullName;
        string Track(string name) => Path.Combine(dir,name + ".bytes");
        foreach (var name in new[]{"One","Two","Three"}) File.WriteAllBytes(Track(name), [1,2,3,4]);
        const string id = "941fa51c25094202aaf889e99536b6d4";
        File.WriteAllText(Track("One")+".meta",$$"""{"Guid":"{{id}}"}""");
        File.WriteAllText(Path.Combine(dir,"A.asset"),"""{"type":"CacheNode","fields":{"other":"@a:B"}}""");
        File.WriteAllText(Path.Combine(dir,"B.asset"),"""{"type":"CacheNode","fields":{"other":"@a:A"}}""");
        using var game = new PlaySession(new Scene());
        game.Start(projectRoot:root);
        var concurrent = Task.WhenAll(Enumerable.Range(0,32).Select(i =>
            Task.Run(() => Resources.LoadAsync<byte[]>(i % 2 == 0 ? id : "Music/One"))))
            .WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
        var first = Resources.Load<byte[]>("Assets/Music/One.bytes")!;
        Require(first != null && concurrent.All(v => ReferenceEquals(first,v)) && Resources.CachedBytes == 4,
            "Concurrent address aliases must share a single cache entry.");
        Require(Resources.LoadAllAsync<byte[]>("Assets/Music").GetAwaiter().GetResult().Length == 3, "Bulk async load.");
        Require(Resources.Unload<byte[]>(id) && Resources.CachedCount == 2, "Single GUID eviction.");
        Require(!Resources.UnloadAsset(first!), "Evicted references must not evict replacements.");
        Resources.ClearCache();
        Resources.CacheBudgetBytes = 8;
        var hot = Resources.Load<byte[]>(id);
        var cold = Resources.Load<byte[]>("Two");
        Require(Resources.Load<byte[]>("One") == hot, "Cache hit.");
        Resources.Load<byte[]>("Three");
        Require(Resources.CachedBytes == 8 && Resources.CachedCount == 2 &&
            Resources.Load<byte[]>(id) == hot && Resources.Load<byte[]>("Two") != cold, "LRU access order.");
        Require(Resources.UnloadAsset(hot!) && Resources.CachedBytes == 4, "Release by reference.");
        Resources.CacheBudgetBytes = 2;
        Require(Resources.Load<byte[]>("Three") != null && Resources.CachedCount == 0, "Oversize asset.");
        File.Delete(Track("Two"));
        try { Resources.LoadAsync<byte[]>("Two").GetAwaiter().GetResult(); throw new Exception("Missing asset"); }
        catch (FileNotFoundException) { }
        File.WriteAllBytes(Track("Two"), [2,3]);
        Require(Resources.LoadAsync<byte[]>("Two").GetAwaiter().GetResult()?.Length == 2, "Retry after failure.");
        Console.WriteLine("PASS  asynchronous alias coalescing, bulk load, explicit unload, LRU budget and retry");

        Resources.CacheBudgetBytes = 0;
        var thread = Environment.CurrentManagedThreadId;
        int callbackThread = 0;
        var a = Resources.LoadAsync<CacheNode>("A", value => callbackThread = Environment.CurrentManagedThreadId);
        using var cancellation = new CancellationTokenSource();
        var cancelled = Resources.LoadAsync<CacheNode>("Music/A", cancellation.Token);
        var same = Resources.LoadAsync<CacheNode>("Music/A");
        cancellation.Cancel();
        Cancelled(cancelled);
        var cycle = Pump(game,a)!;
        Require(cycle == cycle.other?.other && cycle == Pump(game,same) && CacheNode.Enables == 2 &&
            cycle.Thread == thread && cycle.other.Thread == thread && callbackThread == thread &&
            Resources.CachedCount == 0, "Data asset cycle, caller cancellation or game-thread dispatch.");
        var pending = Resources.LoadAsync<CacheNode>("A");
        var fromSync = Resources.Load<CacheNode>("A");
        Require(fromSync == Pump(game,pending), "Sync join must not wait on its own game tick.");
        var abandoned = Resources.LoadAsync<CacheNode>("A");
        Require(Resources.Unload("A"), "Unload pending asset.");
        Cancelled(abandoned);
        Resources.CacheBudgetBytes = long.MaxValue;
        Resources.Load<byte[]>("Three");
        Resources.SetCallbackBudget(maxCallbacks:1);
        var completed=new List<int>();
        var batch=Enumerable.Range(0,3).Select(i=>Resources.LoadAsync<byte[]>("Three", _=>completed.Add(i))).ToArray();
        Require(SpinWait.SpinUntil(()=>Resources.PendingCallbacks==3,3000),"Callback queue ready");
        game.Step(.01f);
        Require(completed.SequenceEqual([0]) && Resources.PendingCallbacks==2,"One callback per step");
        Resources.SetCallbackBudget();
        game.Step(.01f);
        Task.WhenAll(batch).WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
        Require(completed.SequenceEqual([0,1,2]) && Resources.PendingCallbacks==0,"Remaining callbacks in FIFO order");
        var previous = Resources.Load<CacheNode>("A");
        bool called = false;
        var stale = Resources.LoadAsync<CacheNode>("A", _ => called = true);
        game.Scripts.Bind(game.Scene,null);
        Cancelled(stale);
        Require(Resources.Load<CacheNode>("A") != previous && !called, "Script reload retained an old callback.");
        var orphan = Resources.LoadAsync<byte[]>("Three", _ => called = true);
        game.Dispose();
        Cancelled(orphan);
        using var other = new PlaySession(new Scene());
        other.Start();
        other.Step(.01f);
        Require(Resources.CachedBytes == 0 && Resources.Load<CacheNode>("A") == null && !called, "New session isolation.");
        Console.WriteLine("PASS  async DataAsset cycles, game-thread completion, cancellation and session isolation");
    }
}

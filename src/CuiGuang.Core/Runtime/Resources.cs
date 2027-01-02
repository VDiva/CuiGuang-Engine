using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Runtime;

/// <summary>Typed project resources scoped to the active play session.</summary>
public static partial class Resources
{
    static Catalog? current;
    static long version;
    static Catalog? Current => Volatile.Read(ref current);
    internal static AssetIndex? CurrentIndex => Current?.Index;
    public static long IndexVersion => Interlocked.Read(ref version);

    internal static void Bind(AssetIndex? index)
    {
        var previous = Interlocked.Exchange(ref current, index == null ? null : new Catalog(index));
        previous?.Invalidate(false);
        Interlocked.Increment(ref version);
    }

    // Drop callbacks as well as old script instances before unloading the assembly.
    internal static void ClearScriptAssets() => Current?.Invalidate(true);

    internal static void Pump(PlaySession session)
    {
        if (PlaySession.Current == session) Current?.Pump();
    }

    /// <summary>Per-session LRU budget. Zero disables retention. Default is unlimited.</summary>
    public static long CacheBudgetBytes
    {
        get => Current?.Budget ?? long.MaxValue;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            (Current ?? throw new InvalidOperationException("请先启动 PlaySession。")).Budget = value;
        }
    }

    /// <summary>Raw bytes, UTF-16 string payloads and source size estimates for parsed assets.</summary>
    public static long CachedBytes => Current?.Bytes ?? 0;
    public static int CachedCount => Current?.Count ?? 0;
    /// <summary>Queued notifications and deferred script initializations, excluding work already claimed.</summary>
    public static int PendingCallbacks => Current?.Backlog ?? 0;
    public static double LongestCallbackMs => Current?.LongestCallbackMs ?? 0;

    /// <summary>Soft limits per simulation step. Zero leaves that limit disabled.
    /// Includes deferred data asset initialization. Canceled queue entries do not consume a slot.
    /// Callbacks already running are never interrupted. New arrivals wait for the next step.</summary>
    public static void SetCallbackBudget(int maxCallbacks = 0, double maxMilliseconds = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxCallbacks);
        if (!double.IsFinite(maxMilliseconds) || maxMilliseconds<0)
            throw new ArgumentOutOfRangeException(nameof(maxMilliseconds));
        var catalog=Current ?? throw new InvalidOperationException("请先启动 PlaySession。");
        Volatile.Write(ref catalog.CallbackLimit,maxCallbacks);
        Volatile.Write(ref catalog.TimeLimitMs,maxMilliseconds);
    }

    public static Stream OpenStream(string path) =>
        (Current ?? throw new InvalidOperationException("请先启动 PlaySession。")).Index.OpenStream(path);
    public static object? Load(string path) => Load<object>(path);

    static DataAsset? Asset(Catalog catalog, AssetIndex.Entry entry, Type expected, JsonElement root, Pending request)
    {
        if (!root.TryGetProperty("type",out var tag) || tag.GetString() is not {} typeName) return null;
        var type = PlaySession.Current?.Scripts.AssetType(typeName);
        if (type == null && expected.FullName == typeName && typeof(DataAsset).IsAssignableFrom(expected)) type = expected;
        if (type == null || !expected.IsAssignableFrom(type)) return null;
        var result = DataAsset.Construct(type);
        result.name = Path.GetFileNameWithoutExtension(entry.FullName);
        result.ResourcePath = entry.Id.Length != 0 && catalog.Index.Find(type, entry.Id) == entry
            ? entry.Id : entry.Relative;
        // Only the game thread may observe this provisional object. Recursive
        // references can resolve it even if the cache budget is zero.
        request.Provisional = result;
        StructuredFields.Read(type, root.GetProperty("fields"), Resolve, existing:result);
        result.Enable();
        return result;
    }

    internal static object? Resolve(string raw,Type expected)
    {
        if (Current is not {} catalog || !raw.StartsWith("@a:",StringComparison.Ordinal)) return null;
        var entry = catalog.Index.Find(expected,raw[3..]);
        if (entry?.ScriptType == null) return null;
        var result = catalog.Read(entry,expected,false).GetAwaiter().GetResult();
        return expected.IsInstanceOfType(result) ? result : null;
    }

    public static T? Load<T>(string path) where T:class
    {
        if (Current is not {} catalog || catalog.Index.Find(typeof(T),path) is not {} entry) return null;
        return catalog.Read(entry,typeof(T),false).GetAwaiter().GetResult() as T;
    }

    public static T[] LoadAll<T>(string path) where T:class => Current is {} catalog
        ? catalog.Index.FindAll(typeof(T),path).Select(entry => catalog.Read(entry,typeof(T),false).GetAwaiter().GetResult())
            .OfType<T>().ToArray() : [];
    public static object[] LoadAll(string path) => LoadAll<object>(path);

    public static Task<object?> LoadAsync(string path, CancellationToken cancellationToken = default) =>
        LoadAsync<object>(path,cancellationToken);

    /// <summary>Shares a read across aliases. Cancelling one waiter leaves other consumers unaffected.
    /// Script assets finish during PlaySession.Step, so do not block the game thread waiting for them.</summary>
    public static Task<T?> LoadAsync<T>(string path, CancellationToken cancellationToken = default) where T:class =>
        LoadOne<T>(Current,path,cancellationToken);

    static async Task<T?> LoadOne<T>(Catalog? catalog, string path, CancellationToken token) where T:class
    {
        token.ThrowIfCancellationRequested();
        if (catalog == null || catalog.Index.Find(typeof(T),path) is not {} entry) return null;
        return await catalog.Read(entry,typeof(T),true).AsTask().WaitAsync(token).ConfigureAwait(false) as T;
    }

    /// <summary>Delivers the result (including a missing address) on a game tick.
    /// A stopped session or script reload cancels queued callbacks.</summary>
    public static async Task<T?> LoadAsync<T>(string path, Action<T?> completed,
        CancellationToken cancellationToken = default) where T:class
    {
        ArgumentNullException.ThrowIfNull(completed);
        cancellationToken.ThrowIfCancellationRequested();
        if (Current is not {} catalog) return null;
        var epoch = catalog.Epoch;
        var value = await LoadOne<T>(catalog,path,cancellationToken).ConfigureAwait(false);
        await catalog.Dispatch(epoch, () =>
        {
            if (completed.Target is not Behaviour { Destroyed:true }) completed(value);
        }, cancellationToken).ConfigureAwait(false);
        return value;
    }

    public static Task<object[]> LoadAllAsync(string path, CancellationToken cancellationToken = default) =>
        LoadAllAsync<object>(path,cancellationToken);

    public static async Task<T[]> LoadAllAsync<T>(string path, CancellationToken cancellationToken = default) where T:class
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Current is not {} catalog) return [];
        var reads = catalog.Index.FindAll(typeof(T),path)
            .Select(entry => catalog.Read(entry,typeof(T),true).AsTask());
        var values = await Task.WhenAll(reads).WaitAsync(cancellationToken).ConfigureAwait(false);
        return values.OfType<T>().ToArray();
    }

    /// <summary>Release one cache entry by a unique address. Existing references remain valid.</summary>
    public static bool Unload(string path) => Unload<object>(path);
    public static bool Unload<T>(string path) where T:class => Current is {} catalog &&
        catalog.Index.Find(typeof(T),path) is {} entry && catalog.Remove(entry);
    public static bool UnloadAsset(object asset) => Current?.RemoveInstance(asset) == true;
    public static void ClearCache() => Current?.Invalidate(false);
}

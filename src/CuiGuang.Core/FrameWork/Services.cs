namespace FrameWork;

/// <summary>Subscription-time snapshot. Mutating listeners during dispatch affects only later events.</summary>
public static class EventMrg
{
    static readonly Dictionary<(int Group,int Id), Delegate[]> subscriptions = [];

    static (int,int) Key(object type, object id) => (Convert.ToInt32(type), Convert.ToInt32(id));

    static void Add((int,int) key, Delegate callback)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var listeners = subscriptions.GetValueOrDefault(key) ?? [];
        if (listeners.Length != 0 && listeners[0].GetType() != callback.GetType())
            throw new ArgumentException($"事件 {key} 的参数类型不匹配。");
        subscriptions[key] = [..listeners, callback];
    }

    static void Remove((int,int) key, Delegate callback)
    {
        if (!subscriptions.TryGetValue(key,out var listeners)) return;
        int index = Array.LastIndexOf(listeners,callback);
        if (index < 0) return;
        if (listeners.Length == 1) subscriptions.Remove(key);
        else subscriptions[key] = [..listeners[..index], ..listeners[(index+1)..]];
    }

    public static void Subscribe(object type, object eventId, Action callback) => Add(Key(type,eventId),callback);
    public static void Subscribe<T>(object type, object eventId, Action<T> callback) => Add(Key(type,eventId),callback);
    public static void Unsubscribe(object type, object eventId, Action callback) => Remove(Key(type,eventId),callback);
    public static void Unsubscribe<T>(object type, object eventId, Action<T> callback) => Remove(Key(type,eventId),callback);

    public static void Trigger(object type, object eventId) => Trigger(Convert.ToInt32(type),Convert.ToInt32(eventId));
    public static void Trigger<T>(object type, object eventId, T data) => Trigger(Convert.ToInt32(type),Convert.ToInt32(eventId),data);
    public static void Trigger(int type, int eventId)
    {
        if (subscriptions.TryGetValue((type,eventId), out var listeners))
            foreach (var listener in listeners)
                try { ((Action)listener)(); } catch (Exception e) { CuiGuang.Debug.Log(e.Message); }
    }
    public static void Trigger<T>(int type, int eventId, T data)
    {
        if (subscriptions.TryGetValue((type,eventId), out var listeners))
            foreach (var listener in listeners)
                try { ((Action<T>)listener)(data); } catch (Exception e) { CuiGuang.Debug.Log(e.Message); }
    }
    public static void Clear() => subscriptions.Clear();
}

/// <summary>FIFO pool with reference identity, bounded async creation and no duplicate returns.</summary>
public sealed class ObjectPool<T> where T : class, new()
{
    readonly Func<Task<T>>? factory;
    readonly Queue<T> idle = [];
    readonly HashSet<T> stored = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<T> created = new(ReferenceEqualityComparer.Instance);
    readonly int capacity;
    int pending;
    public ObjectPool(int num = -1)
    {
        if (num < -1) throw new ArgumentOutOfRangeException(nameof(num));
        capacity = num;
    }
    public ObjectPool(Func<Task<T>> func, int num = -1) : this(num) =>
        factory = func ?? throw new ArgumentNullException(nameof(func));
    public int GetSize() { lock (idle) return idle.Count; }
    public bool EnQueue(T item)
    {
        lock (idle)
        {
            if (item == null || stored.Contains(item)) return false;
            if (!created.Contains(item) && capacity >= 0 && created.Count + pending >= capacity) return false;
            created.Add(item);
            stored.Add(item);
            idle.Enqueue(item);
            return true;
        }
    }
    public void EnQueue(List<T> items) { foreach (var item in items) EnQueue(item); }

    public async Task<T?> DeQueue()
    {
        lock (idle)
        {
            if (idle.TryDequeue(out var value))
            {
                stored.Remove(value);
                return value;
            }
            if (capacity >= 0 && created.Count + pending >= capacity) return null;
            pending++;
        }
        try
        {
            var item = factory == null ? new T() : await factory();
            if (item == null) return null;
            lock (idle)
                if (!created.Add(item)) throw new InvalidOperationException("对象池工厂返回了重复实例。");
            return item;
        }
        finally { lock (idle) pending--; }
    }
}

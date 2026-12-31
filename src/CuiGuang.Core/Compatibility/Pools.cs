namespace UnityEngine.Pool;

public interface IObjectPool<T> where T:class
{
    int CountInactive {get;}
    T Get();
    PooledObject<T> Get(out T value);
    void Release(T element);
    void Clear();
}
public readonly struct PooledObject<T>(T value,IObjectPool<T> pool) : IDisposable where T:class
{
    public void Dispose()=>pool.Release(value);
}

public class ObjectPool<T> : IObjectPool<T>,IDisposable where T:class
{
    readonly Stack<T> items;
    readonly HashSet<T>? idle;
    readonly Func<T> create;
    readonly Action<T>? acquire,release,destroy;
    readonly int limit;
    public int CountAll {get;private set;}
    public int CountInactive=>items.Count;
    public int CountActive=>CountAll-CountInactive;
    public ObjectPool(Func<T> createFunc,Action<T>? actionOnGet=null,Action<T>? actionOnRelease=null,
        Action<T>? actionOnDestroy=null,bool collectionCheck=true,int defaultCapacity=10,int maxSize=10000)
    {
        if(maxSize<=0) throw new ArgumentOutOfRangeException(nameof(maxSize));
        create=createFunc??throw new ArgumentNullException(nameof(createFunc));
        acquire=actionOnGet;release=actionOnRelease;destroy=actionOnDestroy;limit=maxSize;
        items=new(defaultCapacity);
        if(collectionCheck) idle=new(ReferenceEqualityComparer.Instance);
    }
    public T Get()
    {
        if(!items.TryPop(out var value))
        {
            value=create()??throw new InvalidOperationException("对象池工厂返回了空对象。");
            CountAll++;
        }
        else idle?.Remove(value);
        acquire?.Invoke(value);
        return value;
    }
    public PooledObject<T> Get(out T value){value=Get();return new(value,this);}
    public void Release(T element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if(idle?.Contains(element)==true)throw new InvalidOperationException("不能重复归还同一对象。");
        release?.Invoke(element);
        if(items.Count>=limit){CountAll--;destroy?.Invoke(element);return;}
        items.Push(element);
        idle?.Add(element);
    }
    public void Clear()
    {
        while(items.TryPop(out var value))
        {
            idle?.Remove(value);
            CountAll--;
            destroy?.Invoke(value);
        }
    }
    public void Dispose()=>Clear();
}

public class CollectionPool<TCollection,TItem> where TCollection:class,ICollection<TItem>,new()
{
    static readonly ObjectPool<TCollection> pool = new(()=>new(),actionOnRelease:items=>items.Clear());
    public static TCollection Get()=>pool.Get();
    public static PooledObject<TCollection> Get(out TCollection value)=>pool.Get(out value);
    public static void Release(TCollection value)=>pool.Release(value);
}
public class ListPool<T> : CollectionPool<List<T>,T>;
public class HashSetPool<T> : CollectionPool<HashSet<T>,T>;
public class DictionaryPool<TKey,TValue> : CollectionPool<Dictionary<TKey,TValue>,KeyValuePair<TKey,TValue>> where TKey:notnull;

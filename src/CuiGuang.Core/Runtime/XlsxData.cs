using CuiGuang.Core;

namespace CuiGuang.Runtime;

/// <summary>Field selectors in generated queries avoid reflective row access. Duplicate keys keep sheet order.</summary>
public sealed class XlsxData<TKey,TRow> where TKey : notnull
{
    public readonly Dictionary<TKey,List<TRow>> _dicData;
    public XlsxData(Func<TRow,TKey> keySelector, IList<TRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(keySelector);
        _dicData = new(rows.Count);
        foreach (var row in rows)
        {
            ArgumentNullException.ThrowIfNull(row);
            var key = keySelector(row);
            if (!_dicData.TryGetValue(key,out var group)) _dicData.Add(key, group = new(1));
            group.Add(row);
        }
    }
    public TRow? ByKeyGetValue(TKey key) =>
        _dicData.TryGetValue(key,out var rows) && rows.Count > 0 ? rows[0] : default;
    public List<TRow>? ByKeyGetValues(TKey key) => _dicData.GetValueOrDefault(key);
}

public sealed class XlsxData<TKey,TSecond,TRow> where TKey : notnull where TSecond : notnull
{
    public readonly Dictionary<TKey,Dictionary<TSecond,TRow>> _dicData = [];
    public XlsxData(Func<TRow,TKey> key1Selector, Func<TRow,TSecond> key2Selector, IList<TRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(key1Selector);
        ArgumentNullException.ThrowIfNull(key2Selector);
        foreach (var row in rows)
        {
            ArgumentNullException.ThrowIfNull(row);
            var first = key1Selector(row);
            var second = key2Selector(row);
            if (!_dicData.TryGetValue(first,out var group)) _dicData.Add(first, group = []);
            if (!group.TryAdd(second,row)) throw new ArgumentException($"重复的配置表联合主键  ·  {first}, {second}");
        }
    }
    public TRow? ByKeyGetValue(TKey key, TSecond key2) =>
        _dicData.TryGetValue(key,out var group) && group.TryGetValue(key2,out var row) ? row : default;
}

public interface IXlsxAsset
{
    void Read(TableAsset table);
}

public static class Tool
{
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TableAsset,
        System.Runtime.CompilerServices.ConditionalWeakTable<Type,object>> views = new();

    public static T LoadXlsxAsset<T>(string address) where T : class
    {
        if (!typeof(IXlsxAsset).IsAssignableFrom(typeof(T)))
            return Resources.Load<T>(address) ?? throw new FileNotFoundException("找不到配置表。",address);

        // Generated queries use a short name. Older exports still store their data under Tables.
        TableAsset? source = null;
        if (Path.GetFileName(address) == address)
            source = Resources.Load<TableAsset>($"Assets/{ProjectDatabase.AutoXlsxFolder}/{address}")
                ?? Resources.Load<TableAsset>("Assets/Tables/" + address);
        source ??= Resources.Load<TableAsset>(address) ?? throw new FileNotFoundException("找不到配置表。",address);
        return (T)views.GetOrCreateValue(source).GetValue(typeof(T), type =>
        {
            var asset = (IXlsxAsset)Activator.CreateInstance(type)!;
            asset.Read(source);
            return asset;
        });
    }
}

using CuiGuang.Core;

namespace FrameWork;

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
    public static readonly HashSet<string> DeferredXlsxAssets = new(StringComparer.OrdinalIgnoreCase);
    public static Task LoadAllXlsx() => Preload(false);
    public static Task LoadDeferredXlsxAsync() => Preload(true);

    static async Task Preload(bool deferred)
    {
        await ABMrg.Init();
        var scene = FrameworkLauncher.Scene;
        foreach (var entry in ABMrg.Addresses)
        {
            if (!FrameworkLauncher.IsRunning || FrameworkLauncher.Scene != scene)
                throw new OperationCanceledException("配置表所属的场景已停止。");
            bool lazy = DeferredXlsxAssets.Contains(Path.GetFileNameWithoutExtension(entry.Path)) ||
                        DeferredXlsxAssets.Contains(entry.Path);
            if (lazy != deferred) continue;
            if (entry.Type == nameof(TableAsset))
                await EnsureXlsxAssetLoadedAsync(entry.Path);
            else if (entry.Type == nameof(String) &&
                (entry.Path.StartsWith(AssetIndex.LegacyPrefix + "Xlsx/", StringComparison.OrdinalIgnoreCase) ||
                 entry.Path.StartsWith(AssetIndex.Prefix + "Xlsx/", StringComparison.OrdinalIgnoreCase)) &&
                !ABMrg.TryGetLoaded<string>(entry.Path,out _))
                await ABMrg.LoadAsync<string>(entry.Path);
        }
    }

    public static async Task EnsureXlsxAssetLoadedAsync(string address)
    {
        if (!ABMrg.TryGetLoaded<TableAsset>(address,out _)) await ABMrg.LoadAsync<TableAsset>(address);
    }

    // Generated static initializers can be the first reader in a desktop game.
    // Rebuilding a query from a cached sheet never takes an additional reference.
    public static T LoadXlsxAsset<T>(string address) where T : class
    {
        if (!typeof(IXlsxAsset).IsAssignableFrom(typeof(T)))
            return ABMrg.TryGetLoaded<T>(address,out var table) ? table : ABMrg.Load<T>(address);
        // Generated queries use the bare class name. A same-named project table must not shadow their data.
        var generated = AssetIndex.LegacyPrefix + "Xlsx/" + address + ".cgtable";
        var source = LoadXlsxAsset<TableAsset>(Path.GetFileName(address)==address && ABMrg.HasAsset<TableAsset>(generated)
            ? generated : address);
        return (T)views.GetOrCreateValue(source).GetValue(typeof(T), type =>
        {
            var asset = (IXlsxAsset)UnityEngine.ScriptableObject.CreateInstance(type);
            asset.Read(source);
            return asset;
        });
    }
    public static string LoadXlsx(string key) => LoadXlsxAsset<string>(key);
}

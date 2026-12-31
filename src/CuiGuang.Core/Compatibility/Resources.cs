using System.Text;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.Runtime;
using FrameWork;

namespace UnityEngine;

public sealed class TextAsset : Object
{
    readonly byte[] content;
    public string name { get; }
    public string text { get; }
    public byte[] bytes => (byte[])content.Clone();
    public TextAsset(string text) : this("",Encoding.UTF8.GetBytes(text)) { }
    internal TextAsset(string name,byte[] data)
    {
        this.name=name;
        content=data;
        using var reader = new StreamReader(new MemoryStream(data),Encoding.UTF8,true);
        text=reader.ReadToEnd();
    }
    public override string ToString() => text;
}

/// <summary>Session-local views of the same project index used by ABMrg.</summary>
public static class Resources
{
    sealed class Catalog(AssetIndex index)
    {
        public readonly AssetIndex Index = index;
        public readonly Dictionary<(string Path,Type Type),object> Cache = [];
    }

    static Catalog? current;
    internal static void Bind(AssetIndex? index) => current = index == null ? null : new(index);
    public static Object? Load(string path) => Load<Object>(path);

    static T? Read<T>(Catalog catalog,AssetIndex.Entry entry) where T:class
    {
        if (entry.ScriptType != null) return Asset(catalog,entry,typeof(T)) as T;
        var type = typeof(T) == typeof(Object) ? entry.UnityType! : typeof(T);
        var key = (entry.FullName,type);
        if (catalog.Cache.TryGetValue(key,out var loaded)) return (T)loaded;
        if (type == typeof(GameObject))
        {
            var prefab = Read<PrefabAsset>(catalog,entry)!;
            var template = GameObject.Wrap(prefab.Root);
            template.Template = prefab;
            loaded = template;
        }
        else loaded = entry.Read(type);
        catalog.Cache.Add(key,loaded);
        return (T)loaded;
    }

    internal static ScriptableObject? ReadScriptAsset(AssetIndex.Entry entry,Type expected) =>
        current is { } catalog ? Asset(catalog,entry,expected) : null;

    static ScriptableObject? Asset(Catalog catalog,AssetIndex.Entry entry,Type expected)
    {
        var key=(entry.FullName,typeof(ScriptableObject));
        if (catalog.Cache.TryGetValue(key,out var cached))
            return expected.IsInstanceOfType(cached) ? (ScriptableObject)cached : null;
        using var doc=JsonDocument.Parse(File.ReadAllBytes(entry.FullName));
        if (!doc.RootElement.TryGetProperty("type",out var tag) || tag.GetString() is not {} typeName) return null;
        var type=PlaySession.Current?.Scripts.AssetType(typeName);
        if (type==null && expected.FullName==typeName && typeof(ScriptableObject).IsAssignableFrom(expected)) type=expected;
        if (type==null || !expected.IsAssignableFrom(type)) return null;
        var result=ScriptableObject.Construct(type);
        result.name=Path.GetFileNameWithoutExtension(entry.FullName);
        var legacy=RuntimeAssets.ResourceName(entry.Relative);
        result.ResourcePath=legacy != null && catalog.Index.Find(type,legacy)==entry ? legacy : entry.Relative;
        catalog.Cache.Add(key,result);
        try
        {
            StructuredFields.Read(type,doc.RootElement.GetProperty("fields"),Resolve,existing:result);
            result.Enable();
            return result;
        }
        catch {catalog.Cache.Remove(key);throw;}
    }

    internal static object? Resolve(string raw,Type expected)
    {
        if (current is not {} catalog || !raw.StartsWith("@a:",StringComparison.Ordinal)) return null;
        var entry=catalog.Index.Find(expected,raw[3..]);
        return entry?.ScriptType != null ? Asset(catalog,entry,expected) : null;
    }

    public static T? Load<T>(string path) where T:class
    {
        if (current is not { } catalog || string.IsNullOrWhiteSpace(path)) return null;
        return catalog.Index.Find(typeof(T),path) is { } entry ? Read<T>(catalog,entry) : null;
    }

    public static T[] LoadAll<T>(string path) where T:class => current is { } catalog
        ? catalog.Index.FindAll(typeof(T),path).Select(entry => Read<T>(catalog,entry)).OfType<T>().ToArray() : [];
    public static Object[] LoadAll(string path) => LoadAll<Object>(path);
}

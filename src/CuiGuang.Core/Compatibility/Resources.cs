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

/// <summary>Session-local lookup by path beneath an Assets/**/Resources folder.</summary>
public static class Resources
{
    sealed class Catalog(string root)
    {
        public readonly Dictionary<(string Path,Type Type),object> Cache = [];
        public readonly Lazy<(string Name,AssetIndex.Entry Entry)[]> Entries = new(() =>
            RuntimeAssets.Enumerate(root)
                .Select(file => (Name:RuntimeAssets.ResourceName(file.Relative),Entry:file))
                .Where(x => x.Name != null).Select(x => (Name:x.Name!,x.Entry))
                .OrderBy(x => x.Name,StringComparer.OrdinalIgnoreCase).ToArray());
    }

    static Catalog? current;
    internal static void Bind(string? root) => current = string.IsNullOrWhiteSpace(root) ? null : new(Path.GetFullPath(root));
    public static Object? Load(string path) => Load<Object>(path);

    static bool Supports(Type requested,Type actual)
    {
        if (actual == typeof(ScriptableObject)) return requested==typeof(Object) || typeof(ScriptableObject).IsAssignableFrom(requested);
        if (requested == typeof(Object)) return actual == typeof(PrefabAsset) || actual == typeof(string);
        if (requested == typeof(GameObject)) return actual == typeof(PrefabAsset);
        if (requested == typeof(TextAsset)) return actual == typeof(string);
        return requested.IsAssignableFrom(actual);
    }

    static T Read<T>(Catalog catalog,AssetIndex.Entry entry) where T:class
    {
        if (entry.Kind==typeof(ScriptableObject)) return (T)(object)Asset(catalog,entry,typeof(T))!;
        var type = typeof(T) != typeof(Object) ? typeof(T) :
            entry.Kind == typeof(PrefabAsset) ? typeof(GameObject) : typeof(TextAsset);
        var key = (entry.FullName,type);
        if (catalog.Cache.TryGetValue(key,out var loaded)) return (T)loaded;
        if (type == typeof(GameObject))
        {
            var prefab = Read<PrefabAsset>(catalog,entry);
            var template = GameObject.Wrap(prefab.Root);
            template.Template = prefab;
            loaded = template;
        }
        else if (type == typeof(TextAsset))
            loaded = new TextAsset(Path.GetFileNameWithoutExtension(entry.FullName),File.ReadAllBytes(entry.FullName));
        else loaded = entry.Read();
        catalog.Cache.Add(key,loaded);
        return (T)loaded;
    }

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
        result.ResourcePath=RuntimeAssets.ResourceName(entry.Relative);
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
        var matches=Match<ScriptableObject>(catalog,raw[3..],false).Take(2).ToArray();
        return matches.Length==1 ? Asset(catalog,matches[0],expected) : null;
    }

    static IEnumerable<AssetIndex.Entry> Match<T>(Catalog catalog,string path,bool folder)
    {
        var key = path.Replace('\\','/').TrimEnd('/');
        if (path.StartsWith('/') || key.Contains(':') || key.Split('/').Any(p => p is "." or "..")) yield break;
        foreach (var (name,entry) in catalog.Entries.Value)
        {
            if (!Supports(typeof(T),entry.Kind)) continue;
            if (name.Equals(key,StringComparison.OrdinalIgnoreCase) ||
                Path.ChangeExtension(name,null).Equals(key,StringComparison.OrdinalIgnoreCase) ||
                (folder && (key == "" || name.StartsWith(key+"/",StringComparison.OrdinalIgnoreCase))))
                yield return entry;
        }
    }

    public static T? Load<T>(string path) where T:class
    {
        if (current is not { } catalog || string.IsNullOrWhiteSpace(path)) return null;
        var matches = Match<T>(catalog,path,false).Take(2).ToArray();
        if (matches.Length > 1) Debug.LogWarning($"多个 Resources 资源共用路径 {path}，请区分名称。");
        return matches.Length == 1 ? Read<T>(catalog,matches[0]) : null;
    }

    public static T[] LoadAll<T>(string path) where T:class => current is { } catalog
        ? Match<T>(catalog,path,true).Select(entry => Read<T>(catalog,entry)).OfType<T>().ToArray() : [];
    public static Object[] LoadAll(string path) => LoadAll<Object>(path);
}

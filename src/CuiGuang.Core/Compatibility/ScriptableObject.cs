using System.Reflection;
using System.Text.Json;
using CuiGuang.Core;

namespace UnityEngine;

[AttributeUsage(AttributeTargets.Class, Inherited=false)]
public sealed class CreateAssetMenuAttribute : Attribute
{
    public string fileName { get; set; } = "";
    public string menuName { get; set; } = "";
    public int order { get; set; }
}

public class ScriptableObject : Object
{
    public string name { get; set; } = "";
    internal string? ResourcePath;
    public static T CreateInstance<T>() where T:ScriptableObject => (T)CreateInstance(typeof(T));
    public static ScriptableObject CreateInstance(Type type)
    {
        var result=Construct(type);
        result.Enable();
        return result;
    }
    internal static ScriptableObject Construct(Type type)
    {
        if (!typeof(ScriptableObject).IsAssignableFrom(type) || type.IsAbstract || type.ContainsGenericParameters)
            throw new ArgumentException("需要可实例化的 ScriptableObject 类型。",nameof(type));
        return (ScriptableObject)Activator.CreateInstance(type,true)!;
    }
    internal void Enable() => GetType().GetMethod("OnEnable",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public,
        null, Type.EmptyTypes,null)?.Invoke(this,null);
}

public static class JsonUtility
{
    public static string ToJson(object obj,bool prettyPrint=false) =>
        StructuredFields.Write(obj,root:true)?.ToJsonString(new JsonSerializerOptions{WriteIndented=prettyPrint}) ?? "null";
    public static T FromJson<T>(string json) => (T)FromJson(json,typeof(T))!;
    public static object? FromJson(string json,Type type)
    {
        if (!StructuredFields.Supported(type) || typeof(Object).IsAssignableFrom(type))
            throw new ArgumentException("请为普通可序列化数据指定类型。",nameof(type));
        using var doc=JsonDocument.Parse(json);
        return StructuredFields.Read(type,doc.RootElement);
    }
    public static void FromJsonOverwrite(string json,object objectToOverwrite)
    {
        ArgumentNullException.ThrowIfNull(objectToOverwrite);
        using var doc=JsonDocument.Parse(json);
        StructuredFields.Read(objectToOverwrite.GetType(),doc.RootElement,existing:objectToOverwrite);
    }
}

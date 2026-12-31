namespace UnityEngine.Serialization;

[AttributeUsage(AttributeTargets.Field, AllowMultiple = true)]
public sealed class FormerlySerializedAsAttribute(string oldName) : Attribute
{
    public string oldName { get; } = oldName;
}

namespace CuiGuang;

[AttributeUsage(AttributeTargets.Field)] public sealed class SerializeAttribute : Attribute;
[AttributeUsage(AttributeTargets.Field)] public sealed class HideInInspector : Attribute;
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class DisallowMultipleComponent : Attribute;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class RequireComponent : Attribute
{
    public IReadOnlyList<Type> Types { get; }
    public RequireComponent(Type first) => Types = [first];
    public RequireComponent(Type first, Type second) => Types = [first, second];
    public RequireComponent(Type first, Type second, Type third) => Types = [first, second, third];
}
[AttributeUsage(AttributeTargets.Class, Inherited=false)]
public sealed class AddComponentMenu(string menuName, int order = 0) : Attribute
{
    public string componentMenu { get; } = menuName;
    public int componentOrder { get; } = order;
}
[AttributeUsage(AttributeTargets.Field)] public sealed class HeaderAttribute(string header) : Attribute { public string header { get; } = header; }
[AttributeUsage(AttributeTargets.Field)] public sealed class TooltipAttribute(string tooltip) : Attribute { public string tooltip { get; } = tooltip; }
[AttributeUsage(AttributeTargets.Field)] public sealed class RangeAttribute(float min,float max) : Attribute
{
    public float min { get; } = min;
    public float max { get; } = max;
}
public enum RuntimeInitializeLoadType { SubsystemRegistration, AfterAssembliesLoaded, BeforeSplashScreen, BeforeSceneLoad, AfterSceneLoad }
[AttributeUsage(AttributeTargets.Method)] public sealed class RuntimeInitializeOnLoadMethodAttribute(
    RuntimeInitializeLoadType loadType = RuntimeInitializeLoadType.AfterSceneLoad) : Attribute
{
    public RuntimeInitializeLoadType loadType { get; } = loadType;
}

using CuiGuang;
using CuiGuang.Core;

[AddComponentMenu("示例/伴星开关", 11), DisallowMultipleComponent]
[RequireComponent(typeof(HudComponent))]
public sealed class OrbitSwitch : Behaviour
{
    [Header("显示与隐藏"), Tooltip("选择场景中的伴星对象")]
    [Serialize] GameObject star;

    void OnEnable()
    {
        GetComponent<HudComponent>()!.Clicked += Toggle;
        Debug.Log(star != null ? "OrbitSwitch ready" : "请为开关指定伴星。");
    }

    void OnDisable() => GetComponent<HudComponent>()!.Clicked -= Toggle;

    void Toggle()
    {
        if (star != null) star.Enabled = !star.Enabled;
    }
}

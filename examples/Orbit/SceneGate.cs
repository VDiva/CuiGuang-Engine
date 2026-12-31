using System.Collections.Generic;
using CuiGuang;
using CuiGuang.Core;

[AddComponentMenu("示例/关卡传送门", 12)]
[DisallowMultipleComponent, RequireComponent(typeof(HudComponent))]
public sealed class SceneGate : Behaviour
{
    [Header("场景路线"), Serialize] TravelPlan route;
    [Serialize] List<string> tips = new List<string> { "按空格跳跃", "点击伴星开关" };
    void OnEnable() => GetComponent<HudComponent>()!.Clicked += Travel;
    void OnDisable() => GetComponent<HudComponent>()!.Clicked -= Travel;
    void Start()
    {
        Debug.Log(route == null ? "请指定 Travel 配置。" : "SceneGate ready");
        if (tips.Count>0) Debug.Log(tips[0]);
    }
    void Travel()
    {
        if (route == null) return;
        var button=GetComponent<HudComponent>()!;
        string destination=SceneManager.GetActiveScene().name==route.second ? route.first : route.second;
        var request=SceneManager.LoadSceneAsync(destination);
        button.Interactable=false;
        request.completed+=_=>{ button.Interactable=true; };
    }
}

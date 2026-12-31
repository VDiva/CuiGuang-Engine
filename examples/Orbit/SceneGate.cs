using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

[AddComponentMenu("示例/关卡传送门", 12)]
[DisallowMultipleComponent, RequireComponent(typeof(Button))]
public sealed class SceneGate : MonoBehaviour
{
    [Header("场景路线"), SerializeField] TravelPlan route;
    [SerializeField] List<string> tips = new List<string> { "按空格跳跃", "点击伴星开关" };
    void OnEnable() => GetComponent<Button>().onClick.AddListener(Travel);
    void OnDisable() => GetComponent<Button>().onClick.RemoveListener(Travel);
    void Start()
    {
        Debug.Log(route == null ? "请指定 Travel 配置。" : "SceneGate ready");
        if (tips.Count>0) Debug.Log(tips[0]);
    }
    void Travel()
    {
        if (route == null) return;
        var button=GetComponent<Button>();
        string destination=SceneManager.GetActiveScene().name==route.second ? route.first : route.second;
        var request=SceneManager.LoadSceneAsync(destination);
        button.interactable=false;
        request.completed+=_=>{ if (button) button.interactable=true; };
    }
}

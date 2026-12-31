using UnityEngine;
using UnityEngine.UI;

[AddComponentMenu("示例/伴星开关", 11), DisallowMultipleComponent]
[RequireComponent(typeof(Button))]
public sealed class OrbitSwitch : MonoBehaviour
{
    [Header("显示与隐藏"), Tooltip("选择场景中的伴星对象")]
    [SerializeField] GameObject star;

    void OnEnable()
    {
        GetComponent<Button>().onClick.AddListener(Toggle);
        Debug.Log(star != null ? "OrbitSwitch ready" : "请为开关指定伴星。");
    }

    void OnDisable() => GetComponent<Button>().onClick.RemoveListener(Toggle);

    void Toggle()
    {
        if (star != null) star.SetActive(!star.activeSelf);
    }
}

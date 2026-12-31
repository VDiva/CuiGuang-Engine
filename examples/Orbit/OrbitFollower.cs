using UnityEngine;

// 将 Target 指向玩家，调整转速、半径和悬浮高度。
[AddComponentMenu("示例/伴星跟随", 10), DisallowMultipleComponent]
public sealed class OrbitFollower : MonoBehaviour
{
    [Header("跟随目标"), Tooltip("选择玩家的 Transform")]
    [SerializeField] Transform Target;
    [Header("轨道"), Tooltip("伴星与玩家的水平距离")]
    [SerializeField, Range(0.3f, 3f)] float Radius = 0.95f;
    [SerializeField, Range(0f, 3f)] float Height = 0.82f;
    [Tooltip("弧度每秒。设为负数可反向旋转")]
    [SerializeField, Range(-6f, 6f)] float Speed = 1.8f;
    [SerializeField] bool Bob = true;
    float angle;

    void Start()
    {
        if (Target != null) Debug.Log("OrbitFollower ready");
        else Debug.Log("请为伴星指定 Target。");
    }

    void Update()
    {
        if (Target == null) return;
        angle += Time.deltaTime * Speed;
        var y = Height + (Bob ? Mathf.Sin(angle * 2f) * 0.12f : 0f);
        transform.position = Target.position + new Vector3(
            Radius * Mathf.Cos(angle), y, Radius * Mathf.Sin(angle));
    }
}

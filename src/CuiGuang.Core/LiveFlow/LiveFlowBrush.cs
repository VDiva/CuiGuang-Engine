using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang;

// Source 继承物体的世界速度并注入密度，Disc 和 Box 作为移动障碍。
[DisallowMultipleComponent]
[AddComponentMenu("渲染/自然/LiveFlow/流体笔刷")]
public sealed class LiveFlowBrush : Behaviour
{
    public int Channel;
    public FluidBrush Brush = FluidBrush.Source;
    public float Radius = .35f;
    public float RadiusY = .35f;
    public Vector3 Velocity;
    public float Motion = 1;
    public float Density = 3;
    public float Force = 8;
    public float Swirl;

    FluidEmitterComponent? emitter;

    void OnEnable()
    {
        if (GetComponent<FluidEmitterComponent>() != null)
        {
            Debug.Log("LiveFlowBrush 已跳过，物体上已有流体交互组件。");
            return;
        }
        emitter = gameObject.Add(new FluidEmitterComponent
        {
            Channel = Channel, Brush = Brush, Radius = Radius, RadiusY = RadiusY,
            Velocity = Velocity, Motion = Motion, Density = Density, Force = Force, Swirl = Swirl
        });
        scene.NotifyStructureChanged();
    }

    void OnDisable()
    {
        if (emitter != null && gameObject.Components.Remove(emitter)) scene.NotifyStructureChanged();
        emitter = null;
    }

    void OnDestroy() => OnDisable();
}

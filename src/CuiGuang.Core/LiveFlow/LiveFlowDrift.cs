using System;
using CuiGuang.Core;

namespace CuiGuang;

// 将 FieldOwner 指向开启 Readback 的流场物体。等待 GPU 样本期间保持原位。
[DisallowMultipleComponent]
[AddComponentMenu("渲染/自然/LiveFlow/随流漂移")]
public sealed class LiveFlowDrift : Behaviour
{
    public GameObject? FieldOwner;
    public float Speed = 1;

    void Update()
    {
        if (FieldOwner == null || !FieldOwner.ActiveInHierarchy || FieldOwner == gameObject) return;
        var field = FieldOwner.Get<FluidFieldComponent>();
        var position = gameObject.WorldPosition;
        if (field == null || !field.Readback || !field.TrySample(position, out var sample) || sample.Solid) return;
        var target = position + sample.Velocity * (Speed * Math.Min(Time.deltaTime, .05f));
        if (field.TrySample(target, out var next) && !next.Solid)
            gameObject.TrySetWorldPosition(target);
    }
}

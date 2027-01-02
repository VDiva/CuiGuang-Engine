using System;
using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang;

// 挂在空物体上。水面和轨迹沿 XZ 展开，其他预设沿 XY 展开。
[DisallowMultipleComponent]
[AddComponentMenu("渲染/自然/LiveFlow/流体预设")]
public sealed class LiveFlowPreset : Behaviour
{
    public FluidDisplay Preset = FluidDisplay.Dye;
    public int Channel;
    public float Size = 8;
    public int Resolution = 128;
    public int UpdateRate = 30;
    public bool Readback;
    public bool DemoBrushes = true;
    public bool Obstacle = true;
    public float Speed = 1;

    FluidFieldComponent? field;
    readonly GameObject[] sources = new GameObject[3];
    GameObject? blocker;
    float phase;

    void OnEnable()
    {
        if (GetComponent<FluidFieldComponent>() != null)
        {
            Debug.Log("LiveFlowPreset 已跳过，请将预设添加到没有流场组件的物体上。");
            return;
        }

        field = gameObject.Add(new FluidFieldComponent
        {
            Display = Preset, Channel = Channel, Size = Math.Max(.5f, Size),
            Resolution = Resolution, UpdateRate = UpdateRate, Readback = Readback,
            Vertical = Preset is not (FluidDisplay.Water or FluidDisplay.Tracks),
            TrailsOnly = Preset == FluidDisplay.Tracks
        });
        scene.NotifyStructureChanged();
        float size = field.Size;
        switch (Preset)
        {
            case FluidDisplay.Water:
                field.Current = new Vector3(.16f * size, 0, 0);
                field.Color = new Vector3(.012f, .095f, .17f);
                field.Accent = new Vector3(.72f, .96f, 1);
                break;
            case FluidDisplay.Fire:
                field.Color = new Vector3(1, .065f, .005f);
                field.Accent = new Vector3(1, .8f, .25f);
                field.Lift = .65f * size;
                field.DensityDecay = 1.75f;
                break;
            case FluidDisplay.Smoke:
                field.Color = new Vector3(.12f, .15f, .21f);
                field.Accent = new Vector3(.78f, .84f, .92f);
                field.Lift = .32f * size;
                field.DensityDecay = .62f;
                break;
            case FluidDisplay.Tracks:
                field.DensityDecay = .35f;
                break;
        }

        phase = 0;
        if (!DemoBrushes) return;
        for (int i = 0; i < sources.Length; i++)
        {
            float side = i - 1;
            sources[i] = Spawn("流场 · 射流 " + (i + 1), new FluidEmitterComponent
            {
                Channel = Channel, Radius = size * .045f, Density = 6,
                Velocity = Plane(-side * .16f, .39f) * size,
                Motion = .55f, Swirl = -side * 3
            });
        }
        if (Obstacle && !field.TrailsOnly)
            blocker = Spawn("流场 · 障碍", new FluidEmitterComponent
            {
                Channel = Channel, Brush = FluidBrush.Disc, Radius = .09f * size
            });
        PositionBrushes();
    }

    GameObject Spawn(string name, FluidEmitterComponent brush)
    {
        var node = new GameObject(name);
        node.Add(brush);
        scene.AddObject(node);
        scene.Reparent(node, gameObject, keepWorld: false);
        return node;
    }

    Vector3 Plane(float x, float y) => field!.Vertical ? new(x, y, 0) : new(x, 0, y);

    void Update()
    {
        if (field == null || sources[0] == null) return;
        phase += Time.deltaTime * Speed;
        PositionBrushes();
    }

    void PositionBrushes()
    {
        var center = gameObject.WorldPosition;
        float size = field!.Size;
        for (int i = 0; i < sources.Length; i++)
        {
            float t = phase + i * 2.0944f;
            float x = (i - 1) * .21f + .09f * MathF.Sin(t);
            float y = field.TrailsOnly ? .36f * MathF.Sin(t * .85f) : -.32f + .045f * MathF.Cos(t);
            sources[i].TrySetWorldPosition(center + size * Plane(x, y));
        }
        blocker?.TrySetWorldPosition(center + size * Plane(.12f * MathF.Sin(phase * .65f), .025f));
    }

    // 热重载时场景可以继续存在，不能依赖延迟到帧尾的销毁队列。
    void OnDisable()
    {
        if (field == null) return;
        foreach (var source in sources)
            if (source != null) scene.RemoveObject(source);
        Array.Clear(sources);
        if (blocker != null) scene.RemoveObject(blocker);
        blocker = null;
        if (gameObject.Components.Remove(field)) scene.NotifyStructureChanged();
        field = null;
    }

    void OnDestroy() => OnDisable();
}

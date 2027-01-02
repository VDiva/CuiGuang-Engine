using System.Numerics;

namespace CuiGuang.Core;

/// <summary>流场的可视化方式。Hidden 只模拟，不绘制表面。</summary>
public enum FluidDisplay
{
    Water = 0, Dye = 1, Smoke = 2, Fire = 3, Tracks = 4, Velocity = 5, Density = 6, Hidden = 7
}

/// <summary>注入源、圆盘障碍或矩形障碍。</summary>
public enum FluidBrush { Source = 0, Disc = 1, Box = 2 }

/// <summary>由 GPU 模拟的正方形二维流场，接收同一通道内的流体交互。</summary>
public sealed partial class FluidFieldComponent : VisualComponent
{
    public int Channel { get; set; }
    /// <summary>流场边长，单位为米。</summary>
    public float Size { get; set; } = 12;
    /// <summary>沿平面法线接收交互的总厚度，单位为米。</summary>
    public float Thickness { get; set; } = 2;
    /// <summary>每边的网格数，取最接近的 64、128 或 256。</summary>
    public int Resolution { get; set; } = 128;
    /// <summary>每秒模拟步数，范围 15 到 60。</summary>
    public int UpdateRate { get; set; } = 30;
    /// <summary>每步压力投影迭代次数，范围 2 到 20。</summary>
    public int PressureIterations { get; set; } = 8;
    /// <summary>默认沿世界 XZ 平面模拟，开启后沿 XY 平面模拟。</summary>
    public bool Vertical { get; set; }
    public bool FollowCamera { get; set; }
    public bool TrailsOnly { get; set; }
    /// <summary>开启后允许脚本异步读取流场，增加 GPU 数据传输。</summary>
    public bool Readback { get; set; }
    public float VelocityDecay { get; set; } = .65f;
    public float DensityDecay { get; set; } = .9f;
    public float Vorticity { get; set; } = 1.25f;
    public float Lift { get; set; }
    public float Drive { get; set; } = 1;
    public float FoamDecay { get; set; } = 1.8f;
    /// <summary>基础流速，世界坐标，米/秒。</summary>
    public Vector3 Current { get; set; }
    public FluidDisplay Display { get; set; } = FluidDisplay.Dye;
    /// <summary>主色，线性 RGB。</summary>
    public Vector3 Color { get; set; } = new(.035f, .35f, .54f);
    /// <summary>强调色，线性 RGB。</summary>
    public Vector3 Accent { get; set; } = new(.37f, 1, .85f);
    public float Opacity { get; set; } = 1;
    public float Displacement { get; set; } = .1f;

    // 仅渲染快照与源组件共享读回数据。复制对象和重新开始运行时应使用独立的交换区。
    internal FluidExchange Exchange = new();
    public override void ResetRuntimeState() => Exchange = new();
    internal override VisualComponent RenderCopy() => (FluidFieldComponent)MemberwiseClone();
}

/// <summary>在物体的世界位置向同通道的流场注入流体，或作为障碍影响流动。</summary>
public sealed class FluidEmitterComponent : VisualComponent
{
    public int Channel { get; set; }
    public FluidBrush Brush { get; set; } = FluidBrush.Source;
    /// <summary>交互半径或矩形半宽，单位为米。</summary>
    public float Radius { get; set; } = .45f;
    /// <summary>矩形沿流场第二轴的半高，单位为米。</summary>
    public float RadiusY { get; set; } = .45f;
    /// <summary>注入速度，世界坐标，米/秒。</summary>
    public Vector3 Velocity { get; set; } = new(1, 0, 0);
    /// <summary>继承物体运动速度的比例。</summary>
    public float Motion { get; set; } = 1;
    /// <summary>密度注入率，范围 0 到 30。</summary>
    public float Density { get; set; } = 2;
    /// <summary>速度作用强度，范围 0 到 80。</summary>
    public float Force { get; set; } = 8;
    /// <summary>旋转强度，范围 -20 到 20，正负表示相反方向。</summary>
    public float Swirl { get; set; }
}

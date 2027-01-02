# 淬光 · 内置交互流场 LiveFlow

LiveFlow 随淬光编辑器与 Windows 播放器发布。三个行为编入引擎核心，D3D11 渲染器负责求解、显示和异步读回。新建项目、已有项目和没有项目脚本的场景都可以直接使用，不需要安装插件、复制文件或编译项目脚本。

## 第一次运行

1. 在新版编辑器里选中一个空物体，打开「添加组件 → 渲染 → 自然 → LiveFlow」。Studio 中也可以按 **Ctrl+Shift+A** 搜索 `LiveFlow`。
2. 添加「流体预设」(`LiveFlowPreset`)。同一菜单还有「流体笔刷」(`LiveFlowBrush`) 和「随流漂移」(`LiveFlowDrift`)。
3. 默认 `Dye` 是以物体为中心、边长 8 米的竖直平面。让相机沿 Z 轴看向物体，退到能看全平面的位置。运行后可见三股移动的染料射流和一个圆形障碍。水面与轨迹请改为从上方观察。

预设只在运行时启用后创建组件和演示子物体，停用、销毁或脚本重载时释放。不要将自己的物体或组件放到临时射流节点上。修改预设参数后可重新启用行为或重新运行。

旧版单独安装的项目脚本可以继续使用。场景中未带命名空间的旧类名优先匹配项目脚本。新菜单使用 `CuiGuang.LiveFlowPreset`、`CuiGuang.LiveFlowBrush` 和 `CuiGuang.LiveFlowDrift`。引擎不会自动向已有场景添加组件，也不会删除旧脚本。

## 选择预设

| `LiveFlowPreset.Preset` | 平面 | 效果 |
|---|---|---|
| `Dye` | XY | 观察染料被流速输运、绕障碍扩散 |
| `Smoke`、`Fire` | XY | 上升的烟和火，使用不同浮升力、密度衰减与配色 |
| `Water` | XZ | 横向水流、波面位移、高光和泡沫 |
| `Tracks` | XZ | 只记录和衰减笔迹，跳过平流与压力求解 |
| `Velocity`、`Density` | XY | 用方向色和亮度检查速度，或用灰度查看密度 |
| `Hidden` | XY | 保留模拟，隐藏表面，适合脚本采样 |

`Speed` 调整演示笔刷移动速度，设为 0 后射流仍会持续注入。`Obstacle` 控制演示障碍，轨迹模式不生成障碍。要接入自己的交互，将 `DemoBrushes` 关闭，在其他物体上挂笔刷。只有笔刷没有流场时不会显示效果。

## 让物体影响流场

给一个移动物体挂 `LiveFlowBrush`，将 `Channel` 设为与场相同的值，默认为 0。把它移入流场范围。默认总厚度为 2 米，竖直场要求笔刷中心与场中心的 Z 坐标之差不超过 1 米，水平场则检查 Y。

- **注入或推动**　`Brush = Source`。将 `Velocity` 设为世界坐标速度，单位为米/秒。`Motion` 控制继承物体运动的比例，`Force` 控制推力，`Swirl` 的符号控制旋转方向。要只推开液体，设 `Density = 0`。静止喷口可设 `Motion = 0` 并指定非零速度。
- **阻挡**　`Disc` 使用 `Radius` 作为半径。`Box` 使用 `Radius` 和 `RadiusY` 作为两条平面轴的半宽和半高。障碍形状独立于网格和物理碰撞体。笔刷单次平面位移超过半个场宽时按传送处理，避免跨场拉出长线。
- **通道**　范围为 0 至 255。所有与笔刷相交且通道相同的场均可接收它。相邻或重叠的场需要独立交互时，请分配不同通道。

## 让物体随流移动

在场上打开 `Readback`。给另一个位于场内的物体挂 `LiveFlowDrift`，将**流场物体**拖进 `FieldOwner`，用 `Speed` 缩放漂移速度。它直接修改物体位置，建议用于没有其他位置控制器的装饰物。采样尚未就绪、当前位置或目标点在障碍内或场外时会保持原位。

自定义脚本可通过同一接口读取最近完成的 GPU 样本。以下方法可放入引入 `CuiGuang.Core` 和 `System.Numerics` 的行为脚本。

```csharp
public GameObject FieldOwner;

bool TryReadFlow(Vector3 position, out Vector3 velocity)
{
    velocity = Vector3.Zero;
    var field = FieldOwner?.Get<FluidFieldComponent>();
    if (field == null || !field.TrySample(position, out var sample) || sample.Solid)
        return false;
    velocity = sample.Velocity;
    return true;
}
```

`HasSamples` 表示已有可用数据。`TrySample` 接收世界坐标，返回世界速度、0 至 1 的 `Density` 与 `Foam` 以及 `Solid` 标记。读回是异步的，可能落后若干帧。无渲染帧时不会产生新样本。

## 原生组件与调优

需要直接调参时，可单独挂「二维流场」(`FluidFieldComponent`) 或「流体交互」(`FluidEmitterComponent`)。同一物体上若已有对应原生组件，即使它已停用，预设或笔刷脚本也会跳过创建，原值保持不变。每个物体只使用一个场和一个交互组件。

- 场为世界轴对齐的二维正方形。`Vertical` 选择 XY 或 XZ，物体旋转和缩放不改变平面。用 `Size` 与 `Thickness` 设置米制范围。`FollowCamera` 只沿平面跟随相机，按整格平移历史数据。烟火沿平面表现，水面不模拟三维液体体积。
- `Current` 和 `Drive` 设定背景流速及驱动力，`Lift` 沿平面第二轴作用，`Vorticity` 调整涡旋，`VelocityDecay`、`DensityDecay`、`FoamDecay` 控制衰减。`Color` 和 `Accent` 使用线性 RGB。`Display` 选择显示方式，原生轨迹场需另开 `TrailsOnly` 才能省去压力求解。
- 每帧最多处理 4 个场，每场最多 32 个有效交互，演示笔刷也占名额。超限时按场景对象顺序选取。先试 128²、30 次/秒、8 次压力迭代。成本偏高时关闭无用的读回，减少场和交互数量，再降低分辨率或迭代次数。
- `Resolution` 支持 64、128、256。边长网格数翻倍后，单次求解的网格数量增至四倍。`UpdateRate` 为每秒 15 至 60 步，`PressureIterations` 为每步 2 至 20 次。`Hidden` 仍执行求解，完全停用时请关闭场组件。

## 在自定义渲染通道中使用

原生 D3D11 渲染扩展可以在 `RenderPass` 内调用 `context.TryGetFluid(channel, out var fluid)`，直接采样 `fluid.State`。它返回该通道首个活动场的 RGBA16F 视图，隐藏表面时仍然有效，无需开启 `Readback`。视图只在当前通道内借用，不要释放或跨帧缓存。请在使用后解除绑定。

以 `fluid.Center` 为中心，将世界位置减去中心，按 `fluid.Vertical` 选 XY 或 XZ 分量，再除以 `fluid.Size` 加 0.5 得到 UV。RG 为平面速度（米每秒），B 为密度，A 为泡沫。A 小于零表示障碍，检测实体边界时建议用点采样。网格边长为 `fluid.Resolution`。内置烟火和水面会额外平流两组材质坐标来保持细节，这些坐标不参与速度和密度读回。

仓库根目录运行 `dotnet run -c Release --project tests/LiveFlowChecks` 可验证插件与硬件、WARP 渲染路径。追加 `-- --bench` 可在 Windows 显卡上执行 1080p 独立场景计时。

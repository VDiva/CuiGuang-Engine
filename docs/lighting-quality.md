# 桌面光照与探针

## 布置一个室内场景

1. 在主平行光的环境组件里选择全景天空。内置和 HDRP 预设会为全景生成漫反射球谐系数、GGX 预滤波贴图和 BRDF 查找表。首次使用会在 CPU 上计算，后续帧复用缓存。URP 和 Toon 继续使用较轻的天空采样。
2. 在房间中央添加**反射探针**。用 `Size` 设置盒子的完整长宽高，单位为米，按世界 XYZ 轴排列。开启 `BoxProjection` 可根据墙面距离修正反射方向。让盒子边界在门口重叠，`BlendDistance` 控制边界向内的过渡宽度。建议小于最短边的一半。
3. 给角色活动区域加**光照探针体积**。用 `Grid` 设置每轴采样数，默认 3，共 27 个探针。尽量让采样点位于房间内，避开墙体、地板和天花板。多层建筑可按楼层分开布置。
4. 保留启用的主平行光和静态不透明网格，再执行光照烘焙。未指定全景的反射探针会记录所在位置的 HDR 环境。光照体积会记录各个采样点的方向性间接光。动态物体在光照体积内按像素插值，已烘焙的静态表面优先使用光照贴图。
5. 保存场景。改变静态几何、灯光或探针位置后重新烘焙。清除烘焙数据会保留组件设置、指定的贴图和资源路径。

反射探针的 `PanoramaPath` 可以填项目相对路径，例如 `Assets/Skies/Room.hdr`。有外部全景图时可直接预览，无需烘焙。路径优先于脚本设置的 `Panorama`。烘焙数据仅在探针位置匹配时有效，光照体积还会检查尺寸和采样数。两个组件的 `Strength` 从 0 到 1，`Priority` 越大优先级越高。同优先级的重叠区域按权重混合，剩余权重留给低优先级区域。

## 烘焙多次漫反射

在**项目设置 → 光照烘焙 → 漫反射反弹**选择次数。建议先用预览质量和 2 次反弹检查效果。将红色发光面放在白墙附近，观察白墙和背光处是否出现红色反射光。在两者之间加入不透明的静态遮挡物后重新烘焙，反射色应减弱。

| 次数 | 适用场景 |
| --- | --- |
| 1 次 | 默认值。保留原来的单次采样和固定补光，适合复现已有场景 |
| 2 次 | 房间和走廊。开始追踪表面之间的间接光，能反映墙面颜色与物体遮挡 |
| 3 至 4 次 | 较深的室内空间。光可以经过更多表面进入转角，耗时相应增加 |

多次反弹会关闭旧版固定补光。封闭且没有光源的房间可能变暗。每次命中都根据表面法线选择下一个方向，检查场景中的静态几何，并按底色、非金属比例、材质遮蔽与 0.64 的反射系数衰减。纯金属不会继续传递漫反射。关闭直接阴影仍会保留间接光的几何遮挡。结果写入静态光照贴图、烘焙反射探针和光照探针体积，运行时无需逐帧追踪反弹路径。

反弹次数只控制当次烘焙。每条路径每次最多延伸一段，剩余能量低于 1/1024 时提前结束。反射探针的每个像素在预览、标准、精细质量下分别平均 2、4、8 条续射路径。若出现采样噪点，优先提高烘焙质量。面板中的**最长秒数**默认为 120 秒，允许 1 至 3600 秒。取消或超时时会保留原有结果。完成后点**应用结果**，再点设置窗口底部的**保存**。

## 矩形灯和聚光投影

- 矩形灯沿物体本地 −Z 方向照明。`Width`、`Height` 是以米为单位的发光面宽高，改变面积可以调整高光形状。颜色、强度、距离和阴影开关与点光源共用。
- 在聚光灯或类型为 Spot 的通用灯上设置 `CookiePath`，例如 `Assets/Lights/Window.png`。贴图的 RGB 与透明度共同调制光束。物体绕局部 Z 轴旋转时图案跟着转动。
- 路径可使用 PNG、JPEG、BMP 或 Radiance RGBE 格式。全景采用经纬展开，推荐宽高比 2∶1。项目中的单个贴图文件上限 32 MiB，HDR 最大 4096 × 2048。自定义宿主需将项目根目录传给 `RenderFrame.AssetRoot`，或者直接提供 `TextureMap`。

## C# 示例

```csharp
using CuiGuang.Core;
using System.Numerics;

var scene = World.Create();
var room = new GameObject("客厅探针") { Position = new(0, 1.6f, 0) };
room.Add(new ReflectionProbeComponent {
    Size = new(8, 3.2f, 6), BoxProjection = true, BlendDistance = .45f
});
room.Add(new LightProbeVolumeComponent {
    Size = new(7, 2.8f, 5), Grid = 3, BlendDistance = .35f
});
scene.AddObject(room);

var panel = new GameObject("顶灯") { Position = new(0, 3, 0), Rotation = new(-90, 0, 0) };
panel.Add(new RectLightComponent {
    Width = 2, Height = .7f, Color = Vector3.One, Intensity = 18, CastShadows = true
});
scene.AddObject(panel);

var projector = new GameObject("窗影") { Position = new(0, 2, 3) };
projector.Add(new SpotLightComponent { CookiePath = "Assets/Lights/Window.png" });
scene.AddObject(projector);

var draft = scene.Clone();
var settings = new BakeSettings(BakeQuality.Standard, ProbeGrid: 0) { DiffuseBounces = 2 };
var stats = LightBaker.Bake(draft, settings);
LightBaker.Apply(scene, draft);
```

示例关闭了自动生成的水平探针网格，保留手动布置的反射探针和体积。`stats.SecondaryRays` 返回实际追踪的续射光线数量，不含初始采样和直接阴影检测。项目里没有投影贴图时，聚光灯仍可作为普通灯使用。

## 预算与限制

| 功能 | 每个视图的上限与处理方式 |
| --- | --- |
| 局部光源 | 64 盏，结合距离、影响半径和强度分配，上一帧投影的光源在切换边界有优先权 |
| 局部阴影 | 共 12 个 512 × 512 深度面，点灯占 6 面，矩形灯或聚光灯占 1 面 |
| 聚光投影 | 最多 4 张，超出时其余灯保持普通照明 |
| 手动反射探针 | 8 个，按优先级分配，另支持最多 16 个自动烘焙的探针 |
| 光照探针体积 | 4 个，每轴 2 至 5 个采样点，使用一阶球谐和三线性插值 |
| 环境光 | 天空漫反射使用二阶球谐，镜面预滤波采用 128 × 64 起始分辨率和 6 级粗糙度，低粗糙度天空反射保留原图细节 |

体积采用世界轴对齐盒，不随对象旋转或缩放。移动或调整大小请直接编辑位置和 `Size`。桌面常规 PBR 前向、延迟路径共享环境光照。专用摄影风格、卡通着色和便携播放器有独立的光照处理。

矩形灯用四个采样点近似面积积分，投影使用中心视角，HDRP 的近场平行光按遮挡物距离调整滤波宽度。烘焙能按材质通道使用两套 UV，独立采样线性自发光、法线、遮蔽及金属粗糙度。视角相关的高光只写入反射探针。烘焙时局部灯按中心光源估算，投影图案仅在实时照明中生效。静态贴图继续使用六向投影，复杂的多层重叠网格可拆分为若干独立对象。

运行 `dotnet run --project tests/RenderBench -- --light-quality` 可检查烘焙、场景保存、前向和延迟光照、矩形灯与聚光投影。

运行 `dotnet run --project tests/SceneChecks -- --bake-timeout` 可检查多次漫反射、遮挡、能量衰减、取消和超时后保留旧结果。

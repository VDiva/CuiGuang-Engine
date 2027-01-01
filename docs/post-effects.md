# 后处理体积与调色

Windows 版 Studio 和 Windows 播放器共用这套 D3D11 后处理。Web 播放器采用独立的简化渲染器。先在「项目设置 → 渲染管线」开启「后处理」，再切到受光视图。线框、基础色和世界法线视图会跳过体积效果。关闭项目后处理时，仍保留原场景环境的曝光、色调映射和编辑器选中描边。

## 从室外走进室内

1. 创建一个空对象，添加「渲染 → 后处理体积」。保持 `IsGlobal` 开启，`Priority` 设为 0，作为室外基调。没有全局体积时，渲染器沿用主方向光上的「环境与天空」或管线默认参数。
2. 在房间中心创建第二个空对象，添加同一组件，关闭 `IsGlobal`，把 `Size` 设为房间的完整长、宽、高，`Priority` 设为 10，`BlendDistance` 设为 2。体积随对象和父级的位置、旋转、缩放变化，尺寸和过渡距离均使用对象局部单位。
3. 室内可先试 `Exposure = 0.6`、`Temperature = 0.15`、`Bloom = 0.35`。让摄像机穿过门口检查过渡。判定依据是当前观察摄像机的位置，第三人称角色进入房间时摄像机可能还在室外。编辑器自由视角和游戏摄像机可以看到不同结果。
4. 体积内部使用完整权重，超出边界后在过渡距离内平滑衰减。距离为零时在边界直接切换。全局和局部体积统一按优先级从低到高叠加，同级按场景对象和组件顺序处理。禁用组件、隐藏对象或从摄像机的可见层中移除该对象即可跳过它。

每个体积提供一整套配置。权重 `Weight` 为 1 时会覆盖低优先级配置中的所有对应参数，包括默认关闭的 SSR 和景深。希望只改少量参数时，可以先复制原有配置，再修改需要的值。体积不会更改原始环境组件。

## 共享配置和调色表

在 Studio 项目面板右键选择「界面与特效 → 后处理配置」，创建 `.cgvolume` 文件。选中场景对象，右键资源选择「应用到选中对象」，也可以把资源拖到层级中的对象上。应用时会保留已有体积的位置、尺寸、权重和优先级。双击配置文件可以用记事本编辑 JSON。通过「应用」建立关联后，保存文件会更新关联对象。暂停自动同步时，可右键资源手动更新。

也可在体积的 `ProfilePath` 字段直接填写 `Assets/Looks/Interior.cgvolume`。手填路径在录入和重开场景时读取。单独修改某个体积的效果参数会把它转为本地副本，不会修改其他体积和共享文件。场景内保存一份最近解析的配置和调色表，源文件失联时可以继续使用该副本，资源审查会提示失联。

下面是一份可以保存为 `.cgvolume` 的简短配置。省略的字段沿用后处理配置的默认值。

```json
{
  "Exposure": 0.25,
  "AutoExposure": true,
  "MinExposure": -1.5,
  "MaxExposure": 1.2,
  "AdaptationSpeed": 2,
  "ColorFilter": { "X": 1.0, "Y": 0.96, "Z": 0.9 },
  "Bloom": 0.55,
  "BloomThreshold": 1.1,
  "BloomScatter": 0.65,
  "AmbientOcclusion": 0.9,
  "Reflections": 0.25,
  "TemporalAA": true,
  "ShadowsTint": { "X": 0.94, "Y": 0.98, "Z": 1.04 },
  "HighlightsTint": { "X": 1.02, "Y": 0.98, "Z": 0.94 },
  "Sharpen": 0.15
}
```

将三维 `.cube` 文件放在项目的 Assets 目录，在配置里加上 `"LutPath": "Assets/Looks/Film.cube"` 和 `"LutStrength": 0.6` 即可使用。支持 2–64 阶、0–1 输入范围的三维 RGB 表。按红色最快、蓝色最慢的顺序读取，转换为 8 位三通道采样数据。调色表在色调映射之后生效，强度范围为 0–1。两个重叠体积的调色表可以交叉渐变。超过两个时，保留最高优先级的有效调色表和下层贡献较大的一个。单独修改 `.cube` 后，重新应用关联配置或重开场景。

## 参数与取舍

| 参数 | 用法 |
| --- | --- |
| `Exposure`、`AutoExposure` | 手动补偿单位为 EV，+1 使线性曝光翻倍。自动曝光通过 16 × 16 个采样点估算画面亮度，叠加到手动补偿上。 |
| `MinExposure`、`MaxExposure`、`AdaptationSpeed` | 限定自动补偿范围。速度越大，明暗切换越快。适应随渲染帧时间推进，暂停时间时不会继续适应。 |
| `ColorFilter`、`Temperature`、`Saturation`、`Contrast`、`Vignette` | 在线性空间乘以 RGB 滤色，色温在 −1 到 1 间调节冷暖。饱和度与对比度的中性值为 1，暗角设为 0 即可关闭。 |
| `Bloom`、`BloomThreshold`、`BloomScatter`、`BloomTint` | 泛光最多使用五层降采样与逐级上采样。阈值作用于曝光后的线性高光，降低阈值会让更多区域发光。散布值 0–1，越高光晕越宽。白色染色保留光源颜色。 |
| `AmbientOcclusion`、`Reflections` | 环境遮蔽用深度和表面方向滤波，再合成屏幕空间反射。SSR 会细化交点，画面外及被遮挡的物体仍需环境光或探针提供倒影。 |
| `FogDensity`、`FogTint` | 按摄像机位置调节现有场景雾。需要从远处看见一团局部雾时，使用局部雾组件。 |
| `FocusDistance`、`Aperture` | 设置对焦距离和屏幕模糊半径。半径 0 表示关闭，最高 16 像素。 |
| `Fxaa`、`Sharpen` | FXAA 对最终画面进行空间抗锯齿，锐化范围 0–1。建议先从 0.1–0.2 开始，检查文字、细线和高对比边缘。 |
| `TemporalAA` | 启用亚像素投影抖动、运动重投影、深度拒绝与 3 × 3 邻域裁剪。通过连续渲染积累历史。切换场景或摄像机、调整分辨率、时间跳变或摄像机大幅移动时重置。透明背景不启用 TAA。 |
| `MotionBlur` | 根据物体与摄像机在连续两帧之间的屏幕位移模拟快门。0–1 控制参与模糊的位移比例，最多跨越 24 像素。静止时、切镜后的第一帧和仅发生 TAA 抖动时不模糊。可从 0.2 开始试。 |
| `FilmGrain` | 0–1 控制单色胶片颗粒强度，中间调更明显。随机图案随渲染时间变化，时间暂停时保持一致。 |
| `ChromaticAberration` | 0–1 控制红蓝通道径向分离，画面中心无偏移，越靠近边角越明显。 |
| `ShadowsTint`、`MidtonesTint`、`HighlightsTint` | 分别对暗部、中间调和亮部进行 RGB 乘色，默认均为 (1, 1, 1)。亮度区间之间平滑过渡，在调色表之后生效。 |

渲染器支持硬件 4× MSAA 和单采样。FXAA、TAA 为可选后处理，可以叠加。建议单独打开其中一项进行比较。需要清晰卡通线条、静态截图或透明背景时可关闭 TAA。F8 面板的后处理耗时和渲染目标显存可用于比较不同配置。

## 逐物体运动矢量

在前向或延迟路径启用 `TemporalAA` 或将 `MotionBlur` 设为正数即可。可以固定相机，让带网格纹理的立方体左右移动，确认物体表面在移动时模糊、停止时恢复清晰。放一个静止的立方体在它前方，遮挡处应保持清晰。

普通不透明 3D 网格使用对象和子网格的上一帧世界变换，能区分共享网格的不同实例，也会跟随父级变换。渲染器用现有场景深度测试遮挡。TAA 根据速度定位上一帧像素，再按预计的上一帧深度检查历史。新出现的物体和单帧位移超过半个屏宽或屏高的像素会跳过历史。运动模糊会去除投影抖动。

静止表面使用相机矩阵和深度重投影。蒙皮、逐顶点形变、动态网格、独立集群绘制、自定义材质图、水面、半透明物体和 2D 图形暂时不输出独立速度，快速变化时仍可能拖影。

仅在需要写入物体速度或标记无效历史时才增加绘制。首次使用会分配一张与场景同尺寸和采样数的 RGBA16F 纹理，占用宽 × 高 × 采样数 × 8 字节，复用到调整尺寸或释放渲染器时。`Renderer.MotionVectorInstances` 统计深度测试前的移动实例数，`Renderer.MotionVectorDrawCalls` 统计额外绘制次数，后者包含标记无效历史的绘制。静止场景稳定后两者均为零。

## C# 调用

```csharp
using CuiGuang.Core;
using System.Numerics;

var room = new GameObject("阅览室") { Position = new Vector3(0, 2, 0) };
var volume = new PostProcessVolumeComponent
{
    IsGlobal = false,
    Size = new Vector3(8, 4, 6),
    BlendDistance = 1.5f,
    Priority = 10,
    ProfilePath = "Assets/Looks/Interior.cgvolume"
};
volume.RefreshProfile(projectRoot);
room.Add(volume);
scene.Objects.Add(room);
```

`PostProcessProfile.Load(path)` 和 `profile.Save(path)` 可直接读写配置。`volume.RefreshProfile(projectRoot)` 同时解析外部配置和调色表，路径限定在当前项目的运行资源内。加载错误会抛出异常，先前解析出的配置保持有效。只想调整当前体积时，可直接写 `volume.Exposure = 0.25f`。

可通过 `dotnet run --project tests/RenderBench -- --post-quality` 检查资源往返、场景快照、体积优先级、LUT、自动曝光、后处理旁路、时域历史、运动模糊、颗粒、色差、分区调色和尺寸切换。测试先运行 WARP，再在可用时运行硬件 D3D11。

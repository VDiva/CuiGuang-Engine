using System.IO;
using CuiGuang.Core;
using CuiGuang.Runtime;

namespace CuiGuang;

/// <summary>Only these native strings refer to project files. Other strings (including script fields) stay editable.</summary>
internal readonly record struct SceneAssetField(string Name, string Caption, string Kind, IReadOnlyList<string> Extensions)
{
    internal const string Missing = "引用已丢失";
    static readonly IReadOnlyList<string> Textures = [".png", ".jpg", ".jpeg", ".bmp", ".hdr", ".gif", ".tif", ".tiff"];
    static readonly IReadOnlyList<string> Profiles = [".cgvolume"], Luts = [".cube"], Stages = [".cg2d"], Rigs = [".cgrig2d"];
    static readonly HashSet<string> AliasExtensions = new([.. Textures, .. Stages, .. Rigs],StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> PickerExtensions = new(
        [.. AliasExtensions, .. Profiles, .. Luts, ".ies", .. RuntimeAssets.AudioExtensions, .. RuntimeAssets.VideoExtensions],
        StringComparer.OrdinalIgnoreCase);

    internal static bool AliasTarget(string path) =>
        AliasExtensions.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Path.GetExtension(path.AsSpan()));

    internal static string[] PickerPaths(string root,bool aliases,out string[]? otherBytes) =>
        RuntimeAssets.PickerPaths(root,PickerExtensions,aliases,out otherBytes);

    public static SceneAssetField? Describe(Component component, string name) => (component, name) switch
    {
        (AudioSourceComponent, "File") => new(name, "音频剪辑", "AudioClip", RuntimeAssets.AudioExtensions),
        (VideoPlayerComponent, "File") => new(name, "视频剪辑", "VideoClip", RuntimeAssets.VideoExtensions),
        (SpotLightComponent or LightComponent, "CookiePath") => new(name, "灯光投影贴图", "Texture", Textures),
        (LocalLightComponent, "IesPath") => new(name, "IES 配光文件", "LightProfile", [".ies"]),
        (Graphic2DComponent, "Texture") => new(name, "图集", "Texture", Textures),
        (VisualComponent, "Texture") => new(name, "贴图", "Texture", Textures),
        (Graphic2DComponent or VisualComponent, "NormalTexture") => new(name, "法线贴图", "Texture", Textures),
        (VisualComponent or LayeredMaterialComponent, "HeightMap") => new(name, "高度图", "Texture", Textures),
        (LayeredMaterialComponent, "DetailNormalMap") => new(name, "细节法线贴图", "Texture", Textures),
        (LayeredMaterialComponent, "CoatNormalMap") => new(name, "清漆法线贴图", "Texture", Textures),
        (LayeredMaterialComponent, "CoatMaskMap") => new(name, "清漆磨损蒙版", "Texture", Textures),
        (ReflectionProbeComponent, "PanoramaPath") => new(name, "全景贴图", "Panorama", Textures),
        (PostProcessVolumeComponent, "ProfilePath") => new(name, "后处理配置", "VolumeProfile", Profiles),
        (PostProcessVolumeComponent, "LutPath") => new(name, "调色 LUT", "ColorLut", Luts),
        (Stage2DComponent, "Asset") => new(name, "2D 场景", "Stage2D", Stages),
        (Skeleton2DComponent, "Asset") => new(name, "2D 骨骼角色", "Skeleton2D", Rigs),
        _ => null
    };

    public bool Accepts(string path) => Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    // A legacy name must resolve to the same file in the inspector and at runtime.
    public string Resolve(string value, string root, Lazy<AssetIndex> index,
        IReadOnlyDictionary<string,string?>? mediaNames = null)
    {
        string path = value.Replace('\\','/');
        if (path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) return path;
        if (Kind is "VolumeProfile" or "ColorLut" or "LightProfile") return "Assets/" + path;
        bool isId = Guid.TryParse(path, out var guid);
        try
        {
            if (!isId && Kind is "AudioClip" or "VideoClip")
            {
                string? file = RuntimeAssets.Media(root,path,Kind == "VideoClip",mediaNames);
                return file == null ? path : Path.GetRelativePath(root,file).Replace('\\','/');
            }
            if (index.Value.Find(typeof(byte[]),isId ? guid.ToString("N") : path) is { } entry &&
                Accepts(entry.Relative)) return entry.Relative;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return isId ? Missing : path;
    }

    public string ImportMedia(ProjectDatabase db, string path)
    {
        if (Kind is not ("AudioClip" or "VideoClip") || !Accepts(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("请拖入与此字段匹配的本地音频或视频文件。");
        path = Path.GetFullPath(path);
        if (!RuntimeAssets.LocalRoot(path) || !File.Exists(path))
            throw new InvalidDataException("只能导入本地媒体文件。");
        if (path.StartsWith(db.AssetRoot + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) return path;
        if (!RuntimeAssets.IsRuntimePath("Assets/" + Path.GetFileName(path)))
            throw new InvalidDataException("请使用有效的媒体文件名。");
        return db.Import(path,db.Folder(Kind == "AudioClip" ? "Audio" : "Video")).Path;
    }

    // A just-imported file may not have appeared in the last snapshot. Validate the actual file
    // under the runtime's project rules before changing the scene or recording an undo step.
    string ProjectPath(string root, string value)
    {
        string path = Path.IsPathFullyQualified(value) ? Path.GetRelativePath(root, value) : value;
        path = path.Replace('\\','/');
        if (Kind is "AudioClip" or "VideoClip")
        {
            string? file = Kind == "AudioClip" ? RuntimeAssets.AudioPath(root,path) : RuntimeAssets.VideoPath(root,path);
            if (file == null) throw new InvalidDataException($"请选择项目内可用的{Caption}。");
            return Path.GetRelativePath(root,file).Replace('\\','/');
        }
        if (!path.StartsWith("Assets/",StringComparison.Ordinal))
        {
            path = Kind is "VolumeProfile" or "ColorLut" ? "Assets/" + path :
                new AssetIndex(root).Find(typeof(byte[]),path)?.Relative ?? path;
        }
        if (!Accepts(path) || !RuntimeAssets.IsRuntimePath(path))
            throw new InvalidDataException($"请选择项目内的{Caption}（{string.Join("、", Extensions)}）。");
        return path;
    }

    public Action Prepare(Component component, GameObject? owner, string? root, string value,
        Func<ProjectDatabase>? database = null)
    {
        bool clear = string.IsNullOrWhiteSpace(value) || value == "无";
        if (!clear && string.IsNullOrEmpty(root)) throw new InvalidDataException("请先打开资源所在项目。");
        string path = clear ? "" : ProjectPath(root!, value);
        var property = component.GetType().GetProperty(Name)!;
        if (component is PostProcessVolumeComponent volume)
        {
            var candidate = (PostProcessVolumeComponent)volume.Clone();
            property.SetValue(candidate,path);
            if (!clear || Name == "LutPath") candidate.RefreshProfile(root);
            return () => { volume.CopyLook(candidate); owner?.AssetLinks.Remove(".cgvolume"); };
        }
        if (component is Stage2DComponent or Skeleton2DComponent)
        {
            string extension = Extensions[0], id = "";
            Rig2D? rig = null;
            if (!clear)
            {
                using var input = RuntimeAssets.OpenStream(root!,path);
                if (component is Skeleton2DComponent) rig = Rig2D.Read(input);
                else _ = Studio2D.Stage.Read(input);
                var db = database?.Invoke() ?? ProjectDatabase.Open(root!);
                id = db.RefreshFile(Path.Combine(root!,path))?.Id ?? throw new InvalidDataException("无法索引 2D 资源。");
            }
            return () =>
            {
                if (component is Skeleton2DComponent skeleton)
                {
                    if (skeleton.Asset != id || rig?.Clips.Exists(c => c.Name == skeleton.Clip) != true) skeleton.Clip = "";
                    skeleton.Asset = id;
                    if (rig != null) skeleton.Bind(rig);
                }
                else ((Stage2DComponent)component).Asset = id;
                if (owner == null) return;
                if (clear) owner.AssetLinks.Remove(extension);
                else owner.AssetLinks[extension] = id;
            };
        }
        if (!clear && Kind=="LightProfile") _=IesDistribution.Load(root!,path);
        if (!clear && Kind is "Texture" or "Panorama")
        {
            using var input = RuntimeAssets.OpenStream(root!,path);
            if (input.Length is <= 0 or > 32 * 1024 * 1024) throw new InvalidDataException("贴图必须为非空且不超过 32 MiB 的文件。");
        }
        return () => property.SetValue(component,path);
    }
}

/// <summary>Captions and validation shared by the WPF and Rust inspectors.</summary>
internal readonly record struct SceneComponentField(string Caption, string? Hint = null, (float Min, float Max)? Range = null, string? Header = null)
{
    public static string? WeatherConflict(Scene scene, ClimateComponent controller)
    {
        var other = scene.Objects.FirstOrDefault(o => o.Get<ClimateComponent>() is { } current && current != controller);
        return other == null ? null : $"「{other.Name}」已有天气控制器。请先关闭或移除它。";
    }

    public static string? AirConflict(Scene scene, AirFlowComponent volume)
    {
        var other = scene.Objects.FirstOrDefault(o => o.Get<AirFlowComponent>() is { } current && current != volume);
        return other == null ? null : $"「{other.Name}」已有三维气流域。请先关闭或移除它。";
    }

    public static SceneComponentField? DescribeWidget(string name) => name switch
    {
        "RenderTexture" => new("渲染纹理", "填写视频播放器的「目标渲染纹理」名称，区分大小写。没有视频帧时显示上方的图像。"),
        "PreserveAspect" => new("保持比例"),
        _ => null
    };

    public static SceneComponentField? Describe(Component component, string name) => (component, name) switch
    {
        (LocalLightComponent,"IntensityUnit") => new("光强单位","流明按发光立体角换算。配光和遮扉会额外衰减出光。"),
        (LocalLightComponent,"TemperatureKelvin") => new("灯光色温 (K)","0 关闭，其余按 1667 至 25000 K 计算，并与灯光颜色相乘。", Range:(0,25000)),
        (LocalLightComponent,"SourceRadius") => new("灯泡半径 (m)","点光和聚光灯的反射和半影宽度。矩形灯使用面光源实际尺寸。", Range:(0,100)),
        (LocalLightComponent,"ShadowPriority") => new("阴影优先级","优先分配给数值较高的灯。点光占六面，聚光和矩形灯占一面。", Range:(-100,100)),
        (LocalLightComponent,"LightGroup") => new("灯组"),
        (MeshRendererComponent or LocalLightComponent or LightComponent,"LightingChannels") =>
            new("局部灯光通道","将 1、2、4 相加可选择多个通道。灯与物体至少共享一个通道才会产生直接照明。",Range:(0,7)),
        (LocalLightComponent or LightComponent,"AffectTranslucent") => new("照亮透明材质"),
        (LocalLightComponent or LightComponent,"VolumetricScattering") =>
            new("体积雾散射强度","设为 0 可关闭这盏灯的雾散射。",Range:(0,32)),
        (LocalLightComponent or LightComponent,"CastVolumetricShadow") =>
            new("雾中投影","需同时打开投射阴影，并分配到局部阴影贴图。"),
        (SpotLightComponent or LightComponent,"CookieRotationSpeed") => new("投影转速 (°/秒)",Range:(-3600,3600)),
        (SpotLightComponent or LightComponent,"CookieScale") => new("投影缩放",Range:(.01f,64)),
        (LightVolumeComponent,"DynamicRaysPerFrame") =>
            new("动态探针每帧射线数","0 使用烘焙结果。开启后分帧采样刚体几何，多个探针共享视图预算。",Range:(0,2048)),
        (LightVolumeComponent,"DynamicRange") => new("动态采样距离 (m)",Range:(.1f,1000)),
        (LayeredMaterialComponent,"CoatNormalStrength") => new("清漆法线强度",Range:(0,8)),
        (LayeredMaterialComponent,"CoatMaskStrength") => new("磨损蒙版强度","取线性红色通道，白色保留清漆，黑色露出底材。",Range:(0,1)),
        (LocalLightComponent,"BakeMode") => new("烘焙参与","固定灯只烘焙间接光，可移动灯排除在烘焙之外。"),
        (MeshRendererComponent,"BakeMode") => new("烘焙参与","固定物体参与遮挡和反射但不接收光照贴图，可移动物体不参与烘焙。"),
        (RectLightComponent,"BarnDoorAngle") => new("遮扉半角 (°)","设为 0 关闭遮扉。",Range:(0,89)),
        (RectLightComponent,"BarnDoorLength") => new("遮扉长度 (m)","越长，四周漏出的光越少。设为 0 关闭。",Range:(0,100)),
        (LightProbeVolumeComponent,"VisibilityBias") => new("遮挡过渡 (m)","设为正数再烘焙，用六个方向的遮挡距离减少穿墙漏光。0 关闭。",Range:(0,2)),
        (VideoPlayerComponent, "TargetTexture") => new("目标渲染纹理", "留空时直接显示在游戏画面上。填写名称后，在原始图像的「渲染纹理」或渲染纹理显示的「纹理通道名称」中填入同名值，区分大小写。"),
        (VideoPlayerComponent, "MaxTextureSize") => new("纹理最长边（像素）", "0 保留原分辨率。小屏幕可设为 960 或 1280，等比缩小视频输出，减少帧缓冲和上传开销。下次播放生效。"),
        (VideoPlayerComponent, "X") => new("左边距 %"),
        (VideoPlayerComponent, "Y") => new("上边距 %"),
        (VideoPlayerComponent, "WidthPercent") => new("宽度 %"),
        (VideoPlayerComponent, "HeightPercent") => new("高度 %"),
        (CaptureDisplayComponent, "Channel") => new("纹理通道名称", "填写场景捕获的通道名称或视频播放器的「目标渲染纹理」名称，区分大小写。"),
        (LayeredMaterialComponent, "Backlight") => new("背光透射率", "与散射颜色、厚度和吸收系数共同决定薄材质透光量。", Range: (0f, 1f)),
        (LayeredMaterialComponent, "RainFilm") => new("玻璃雨膜", "混合材质的厚度大于零时，雨滴沿纹理 V 轴正方向汇流。", Range: (0f, 1f)),
        (FabricComponent, "MeshIndex") => new("网格槽"),
        (FabricComponent, "FollowMeshes") => new("跟随网格槽", "用英文逗号分隔，适合缝合到布边的流苏。"),
        (FabricComponent, "Gravity") => new("重力加速度"),
        (FabricComponent, "Damping") => new("阻尼", Range: (0f, 30f)),
        (FabricComponent, "WindInfluence") => new("风场影响", Range: (0f, 20f)),
        (FabricComponent, "WaterInfluence") => new("水流影响", Range: (0f, 4f)),
        (FabricComponent, "StretchStiffness") => new("抗拉刚度", Range: (0f, 1f)),
        (FabricComponent, "BendStiffness") => new("弯曲刚度", Range: (0f, 1f)),
        (FabricComponent, "Iterations") => new("每步迭代次数"),
        (FabricComponent, "Collision") => new("场景碰撞"),
        (FabricComponent, "SweepBoxes") => new("薄板连续碰撞", "检测控制点在子步内是否穿过盒形碰撞体。适合薄玻璃和窗框。"),
        (FabricComponent, "SelfCollision") => new("自碰撞"),
        (FabricComponent, "Thickness") => new("碰撞厚度 (m)", Range: (0.001f, 1f)),
        (FabricComponent, "Columns") => new("控制网格列数"),
        (FabricComponent, "Rows") => new("控制网格行数"),
        (FabricComponent, "PinTop") => new("固定顶边"),
        (FabricComponent, "ShearStiffness") => new("剪切刚度", Range: (0f, 1f)),
        (ClothComponent, "AerodynamicResponse") => new("迎风面压力", "0 沿用原有风阻，1 按三角形朝向和相对风速计算双面风压。", Range: (0f, 1f)),
        (ClothComponent, "TangentialDrag") => new("沿面风阻", "气流平行布面时的拖曳比例。", Range: (0f, 1f)),
        (ClothComponent, "DihedralStiffness") => new("折角刚度", "恢复相邻三角形之间的初始折角。薄纱可以从 0.05 开始。", Range: (0f, 1f)),
        (WindZoneComponent, "Crosswind") => new("侧向阵风", "相对平均风速的横向和垂直扰动幅度。", Range: (0f, 2f)),
        (WindZoneComponent, "Opening") => new("风口开度", "0 表示关闭，1 表示完全打开。关闭后域内已有气流会逐渐消散。", Range: (0f, 1f)),
        (WindZoneComponent, "AirOnly") => new("仅向气流域送风", "开启后只驱动三维气流域，域外物体不再直接受此风场影响。"),
        (CineCameraComponent, "SensorHeight") => new("感光面高度 (mm)", Range: (1f, 100f)),
        (CineCameraComponent, "FocalLength") => new("镜头焦距 (mm)", Range: (1f, 2000f)),
        (CineCameraComponent, "FStop") => new("光圈 f 值", Range: (0.5f, 64f)),
        (CineCameraComponent, "FocusDistance") => new("对焦距离 (m)", Range: (0.05f, 10000f)),
        (CineCameraComponent, "FocusTarget") => new("跟焦对象", "填写唯一对象名，找不到、重名或目标位于镜头后方时用对焦距离。"),
        (CineCameraComponent, "FocusOffset") => new("焦点偏移 (m)", Range: (-1000f, 1000f)),
        (CineCameraComponent, "FocusResponse") => new("跟焦响应", Range: (0f, 100f)),
        (CineCameraComponent, "Iso") => new("ISO 感光度", Range: (6f, 204800f)),
        (CineCameraComponent, "ShutterDenominator") => new("快门速度 (1/s)", Range: (0.01f, 8000f)),
        (CineCameraComponent, "ManualExposure") => new("使用手动曝光", "开启后使用光圈、快门和 ISO，以 EV 8 为基准并关闭自动测光。"),
        (CineCameraComponent, "ExposureCompensation") => new("镜头补偿 (EV)", Range: (-12f, 12f)),
        (CineCameraComponent, "ShowFocusPlane") => new("预览焦平面", "使用场景相机查看。绿色为清晰区域，蓝色为近景，橙色为远景。"),
        (WeatherDirectorComponent, "Storm") => new("天气强度", Range: (0f, 1f)),
        (WeatherDirectorComponent, "GustStrength") => new("周期波动", Range: (0f, 1f)),
        (WeatherDirectorComponent, "CycleSeconds") => new("天气周期 (s)", Range: (0f, 600f)),
        (WeatherDirectorComponent, "Rain") => new("玻璃雨膜倍率", Range: (0f, 2f)),
        (WeatherDirectorComponent, "SurfaceWetness") => new("材质湿润倍率", Range: (0f, 2f)),
        (WeatherDirectorComponent, "FogScale") => new("雾密度倍率", Range: (0f, 4f)),
        (WeatherDirectorComponent, "WindScale") => new("三维气流倍率", Range: (0f, 4f)),
        (WeatherDirectorComponent, "SkyDimming") => new("天空和主光衰减", Range: (0f, 1f)),
        (WeatherDirectorComponent, "FollowClimate") => new("跟随气候组件", "使用活动场景的气候浓度。场景采用首个激活的天气联动组件。"),
        (AirFlowComponent, "Size") => new("气流域尺寸 (m)", "以对象位置为中心，沿世界坐标轴设置各边长度，每边 2 到 250 米。"),
        (AirFlowComponent, "Dissipation") => new("风速衰减", "数值越高，风口关闭后空气越快静止。", Range: (0f, 12f)),
        (AirFlowComponent, "Vorticity") => new("涡量增强", "补偿网格计算中损失的涡旋，0 表示关闭增强。", Range: (0f, 8f)),
        (AirFlowComponent, "FabricFeedback") => new("布料反馈", "调整布料运动对气流的反作用。设为 0 时只保留风对布料的作用。", Range: (0f, 4f)),
        (AirFlowComponent, "Drive") => new("风场驱动力", "数值越高，风口附近的空气越快达到风场设定的速度。", Range: (0f, 32f)),
        (AirFlowComponent, "PressureIterations") => new("压力迭代次数", "较高的迭代次数能减少气流压缩，同时增加显卡开销。", Range: (2f, 20f)),
        (AirFlowComponent, "Collide") => new("障碍物阻风", "让盒形和球形碰撞体阻挡并改变域内气流。"),
        (FluidFieldComponent or FluidEmitterComponent, "Channel") =>
            new("流场通道", "二维流场只接收同通道内的流体交互。", Range: (0, 255)),
        (FluidFieldComponent, "Size") => new("边长 (m)", "正方形模拟区域的边长。边长越小，相同分辨率下细节越丰富。", Range: (.5f, 1024)),
        (FluidFieldComponent, "Thickness") => new("交互厚度 (m)", "沿平面法线方向接收交互的总厚度。", Range: (.01f, 1024)),
        (FluidFieldComponent, "Resolution") => new("网格分辨率", "每边网格数取最接近的 64、128 或 256。每边翻倍时总网格数变为四倍。",
            Range: (64, 256), Header: "模拟质量"),
        (FluidFieldComponent, "UpdateRate") => new("更新频率 (Hz)", "每秒模拟步数。降低此值可减少显卡开销。", Range: (15, 60)),
        (FluidFieldComponent, "PressureIterations") => new("压力迭代次数", "增加次数可减少流体压缩，同时增加显卡开销。", Range: (2, 20)),
        (FluidFieldComponent, "Vertical") => new("竖直平面", "默认在世界 XZ 平面模拟，开启后使用 XY 平面。"),
        (FluidFieldComponent, "FollowCamera") => new("跟随相机", "让模拟区域在平面内跟随相机移动。"),
        (FluidFieldComponent, "TrailsOnly") => new("仅轨迹", "适合只需保留足迹、划痕等痕迹的场景。"),
        (FluidFieldComponent, "Readback") => new("异步读回", "开启后脚本可采样已完成的流场，会增加显存传输。"),
        (FluidFieldComponent, "VelocityDecay") => new("速度衰减", "数值越大，流体越快静止。", Range: (0, 30), Header: "流动"),
        (FluidFieldComponent, "DensityDecay") => new("密度衰减", "数值越大，染料或烟雾越快消散。", Range: (0, 30)),
        (FluidFieldComponent, "Vorticity") => new("涡量增强", "补偿网格计算损失的涡旋，0 表示关闭。", Range: (0, 8)),
        (FluidFieldComponent, "Lift") => new("浮升强度", "沿流场第二轴作用，负值反向。", Range: (-50, 50)),
        (FluidFieldComponent, "Drive") => new("基础流驱动力", "控制流体向基础流速靠近的强度。", Range: (0, 30)),
        (FluidFieldComponent, "FoamDecay") => new("泡沫衰减", "数值越大，泡沫越快消失。", Range: (0, 30)),
        (FluidFieldComponent, "Current") => new("基础流速 (m/s)", "使用世界坐标，取模拟平面内的分量。"),
        (FluidFieldComponent, "Display") => new("显示模式", "可查看速度或密度，也可隐藏表面并继续模拟。", Header: "流场显示"),
        (FluidFieldComponent, "Color") => new("主体颜色", "线性 RGB。"),
        (FluidFieldComponent, "Accent") => new("强调颜色", "线性 RGB。"),
        (FluidFieldComponent, "Opacity") => new("不透明度", Range: (0, 1)),
        (FluidFieldComponent, "Displacement") => new("表面位移 (m)", Range: (0, 2)),
        (FluidEmitterComponent, "Brush") => new("交互方式", "注入源向流场添加密度和速度。障碍物用于阻挡流动。"),
        (FluidEmitterComponent, "Radius") => new("半径 (m)", "使用矩形障碍时表示半宽。", Range: (.005f, 512)),
        (FluidEmitterComponent, "RadiusY") => new("矩形半高 (m)", "沿流场第二轴的半高，水平面用 Z 轴，竖直面用 Y 轴。", Range: (.005f, 512)),
        (FluidEmitterComponent, "Velocity") => new("注入速度 (m/s)", "使用世界坐标，取模拟平面内的分量。"),
        (FluidEmitterComponent, "Motion") => new("继承物体速度", "1 表示继承全部运动速度，0 表示忽略物体运动。", Range: (-4, 4)),
        (FluidEmitterComponent, "Density") => new("密度注入率", "设为 0 可只扰动速度。", Range: (0, 30)),
        (FluidEmitterComponent, "Force") => new("速度作用强度", Range: (0, 80)),
        (FluidEmitterComponent, "Swirl") => new("旋转强度", "正负值产生方向相反的旋转。", Range: (-20, 20)),
        (FabricComponent, "PinStart") => new("固定起点"),
        (FabricComponent, "PinEnd") => new("固定终点"),
        (FabricComponent, "StartAnchor") => new("起点对象名"),
        (FabricComponent, "EndAnchor") => new("终点对象名"),
        (FabricComponent, "StartOffset") => new("起点局部偏移"),
        (FabricComponent, "EndOffset") => new("终点局部偏移"),
        (FabricComponent, "Segments") => new("绳索段数"),
        (SuspendedMotionComponent, "Length") => new("悬挂长度 (m)", Range: (0.1f, 500f)),
        (SuspendedMotionComponent, "Damping") => new("摆动阻尼", Range: (0f, 20f)),
        (SuspendedMotionComponent, "WindInfluence") => new("风场影响", Range: (0f, 20f)),
        (SuspendedMotionComponent, "InitialAngle") => new("初始角度 (°)", Range: (-75f, 75f)),
        (SuspendedMotionComponent, "MaxAngle") => new("摆角上限 (°)", Range: (0f, 75f)),
        (WaterFloatComponent, "HeightOffset") => new("离水高度 (m)", Range: (-100f, 100f)),
        (WaterFloatComponent, "Radius") => new("采样半径 (m)", Range: (0.01f, 50f)),
        (WaterFloatComponent, "Drift") => new("随流漂移", Range: (0f, 2f)),
        (WaterFloatComponent, "Tilt") => new("随波倾斜", Range: (0f, 1f)),
        (WaterFloatComponent, "Response") => new("响应速度", Range: (0.1f, 100f)),
        (WaterFloatComponent, "AnchorRadius") => new("漂移范围 (m)", "设为 0 不限制漂移距离。"),
        (WaterFloatComponent, "Wake") => new("尾迹强度"),
        (WaterReflectionComponent, "Opacity") => new("倒影不透明度", Range: (0f, 1f)),
        (RadianceComponent, "EmissionSlot") => new("发光材质槽", "设为 -1 时，仅对已有点光或聚光灯计算反弹。"),
        (RadianceComponent, "Offset") => new("光心偏移"),
        (RadianceComponent, "Color") => new("辐射颜色"),
        (RadianceComponent, "Flux") => new("自发光照明强度", Range: (0f, 100f)),
        (RadianceComponent, "Range") => new("照亮范围 (m)", Range: (0f, 100f)),
        (RadianceComponent, "BounceStrength") => new("漫反射强度", Range: (0f, 4f)),
        (RadianceComponent, "BounceSamples") => new("反弹采样数", "每盏灯最多 12 条，设为 0 关闭。"),
        (RadianceComponent, "ClipBounce") => new("限制反弹范围","沿命中面法线加测一条遮挡射线，减少隔墙漏光。"),
        (EnvironmentComponent,"BounceRayBudget") => new("间接光射线预算","为全场景局部灯具分配射线。0 使用原有的每灯采样限制。",Range:(0,768)),
        (RadianceComponent, "BounceRadius") => new("反弹照明半径 (m)", Range: (0.05f, 40f)),
        (LocalFogVolumeComponent, "LocalLightScattering") => new("局部光散射", Range: (0f, 8f)),
        (LocalFogVolumeComponent, "Anisotropy") => new("散射方向", Range: (-.8f, .8f)),
        (LocalFogVolumeComponent, "FineLighting") => new("精细光照网格"),
        (LocalFogVolumeComponent, "LightingHistory") => new("雾光历史权重","对缓慢飘移的体积雾按风速重投影。需启用局部光散射，三维烟雾单独模拟。",Range:(0f,.92f)),
        (LocalFogVolumeComponent, "RaySamples") => new("体积光采样（0 自动）", Range: (0f, 32f)),
        (LocalFogVolumeComponent, "SimulateSmoke") => new("模拟三维烟雾"),
        (LocalFogVolumeComponent, "Wind") => new("额外风速 (m/s)"),
        (LocalFogVolumeComponent, "WindInfluence") => new("风场影响", Range: (0f, 8f)),
        (LocalFogVolumeComponent, "Turbulence") => new("湍流"),
        (LocalFogVolumeComponent, "Buoyancy") => new("浮升加速度"),
        (LocalFogVolumeComponent, "Dissipation") => new("密度衰减"),
        (LocalFogVolumeComponent, "SelfShadow") => new("烟雾自阴影", Range: (0f, 1f)),
        (LocalFogVolumeComponent, "SourcePosition") => new("烟源相对位置", "盒中心为零，各轴范围为 -0.5 到 0.5。"),
        (LocalFogVolumeComponent, "SourceRadius") => new("烟源半径比例"),
        (LocalFogVolumeComponent, "EmissionRate") => new("烟雾注入速率"),
        (LocalFogVolumeComponent, "Collide") => new("阻挡烟雾"),
        (MeshRendererComponent, "ReceiveShadows") => new("接收主光阴影"),
        (CameraComponent, "CullingMask") => new("可见层遮罩","按位选择可见层，-1 表示全部。"),
        (Graphic2DComponent, "Unlit") => new("忽略灯光"),
        (VisualComponent or RectLightComponent or ReflectionProbeComponent or LightProbeVolumeComponent or
            PostProcessVolumeComponent or LayeredMaterialComponent or LocalFogVolumeComponent or
            LensFlareComponent or SkyAtmosphereComponent or HighlightComponent or SceneCaptureComponent or
            CaptureDisplayComponent, _) => name switch
            {
                "IsGlobal" => new("全局生效"),
                "Size" => new("影响区域尺寸"),
                "BlendDistance" => new("混合距离"),
                "Strength" => new("强度"),
                "Priority" => new("优先级"),
                "Weight" => new("权重"),
                "LutStrength" => new("LUT 强度"),
                "Exposure" => new("曝光补偿 EV"),
                "AutoExposure" => new("自动曝光"),
                "MinExposure" => new("最低曝光 EV"),
                "MaxExposure" => new("最高曝光 EV"),
                "AdaptationSpeed" => new("提亮速度", "走进暗室后提高曝光的速度。", Range: (.01f,20f)),
                "AdaptationDownSpeed" => new("压暗速度", "走向亮窗后降低曝光的速度。设为 0 时沿用提亮速度。", Range: (0f,20f)),
                "ExposureLowPercent" => new("测光下百分位", "忽略比此百分位更暗的区域。", Range: (0f,99f)),
                "ExposureHighPercent" => new("测光上百分位", "忽略比此百分位更亮的区域。", Range: (1f,100f)),
                "MeterCenterWeight" => new("中央测光权重", "提高画面中央在自动测光时的权重。", Range: (0f,1f)),
                "LocalExposure" => new("局部曝光", "在色调映射之前压低亮区、提亮暗区。0 表示关闭。", Range: (0f,1f)),
                "Saturation" => new("饱和度"),
                "Contrast" => new("对比度"),
                "Temperature" => new("色温偏移"),
                "ColorFilter" => new("调色滤镜"),
                "Vignette" => new("暗角"),
                "Bloom" => new("泛光"),
                "BloomThreshold" => new("泛光阈值"),
                "BloomScatter" => new("泛光扩散"),
                "BloomTint" => new("泛光颜色"),
                "AmbientOcclusion" => new("环境遮蔽"),
                "Reflections" => new("屏幕空间反射"),
                "FogDensity" => new("雾密度"),
                "FogTint" => new("雾颜色"),
                "FocusDistance" => new("对焦距离"),
                "Aperture" => new("模糊半径"),
                "Fxaa" => new("快速近似抗锯齿 FXAA"),
                "Sharpen" => new("锐化"),
                "TemporalAA" => new("时域抗锯齿 TAA"),
                "TemporalHistory" => new("时域历史权重", "调低权重可减少快速水波、泡沫和细小遮挡拖影。1 保留默认累积。", (0, 1)),
                "MotionBlur" => new("相机运动模糊"),
                "FilmGrain" => new("胶片颗粒"),
                "ChromaticAberration" => new("色差"),
                "ShadowsTint" => new("阴影调色"),
                "MidtonesTint" => new("中间调调色"),
                "HighlightsTint" => new("高光调色"),
                "BoxProjection" => new("盒投影校正"),
                "Grid" => new("每轴探针数"),
                "Width" => new("宽度"),
                "Height" => new("高度"),
                "Intensity" => new("强度"),
                "Color" => new("颜色"),
                "Radius" => new("半径"),
                "Range" => new("范围"),
                "Ambient" => new("环境光"),
                "CastShadows" => new("投射阴影"),
                "ReceiveShadows" => new("接收主光阴影"),
                "ChunksX" => new("横向分块数"),
                "ChunksZ" => new("纵向分块数"),
                "ChunkResolution" => new("每块网格分辨率"),
                "LodDistance" => new("细节切换距离"),
                "TextureScale" => new("贴图平铺尺寸"),
                "Tint" => new("着色"),
                "ColorStrength" => new("颜色强度"),
                "NormalStrength" => new("法线强度"),
                "Roughness" => new("粗糙度", "设为 -1 保留接收物体自身的粗糙度。"),
                "EdgeFade" => new("边缘渐变"),
                "MaxAngle" => new("最大接收角"),
                "Points" => new("局部路径点", "局部坐标，例如 -1,0,0;0,1,0;1,0,0"),
                "Loop" => new("闭合"),
                "SortingOrder" => new("排序顺序"),
                "Lifetime" => new("存留时间"),
                "MinDistance" => new("最小间距"),
                "LockY" => new("锁定竖直轴"),
                "Speed" => new("速度"),
                "Turbulence" => new("扰动"),
                "Depth" => new("深度"),
                "BladeWidth" => new("叶片宽度"),
                "BladeHeight" => new("叶片高度"),
                "Count" => new("数量"),
                "Seed" => new("随机种子"),
                "CullDistance" => new("剔除距离"),
                "Opacity" => new("不透明度"),
                "Ellipse" => new("椭圆区域"),
                "Invert" => new("反选"),
                "Feather" => new("羽化"),
                "MinOrder" => new("最小排序值"),
                "MaxOrder" => new("最大排序值"),
                "PixelsPerUnit" => new("每单位像素数"),
                "ReferenceWidth" => new("参考宽度"),
                "ReferenceHeight" => new("参考高度"),
                "SnapCamera" => new("对齐像素网格"),
                "PointFiltering" => new("最近点采样"),
                "Slot" => new("材质槽索引"),
                "ClearCoat" => new("清漆强度"),
                "CoatRoughness" => new("清漆粗糙度"),
                "Sheen" => new("织物光泽"),
                "Anisotropy" => new("各向异性"),
                "Subsurface" => new("透光散射"),
                "ScatterColor" => new("散射颜色"),
                "DetailScale" => new("细节平铺"),
                "DetailNormal" => new("细节法线强度"),
                "HeightScale" => new("视差高度", "高度图留空时可复用 ORM 红色通道。建议从 0.02 开始。"),
                "Snow" => new("积雪"),
                "Wetness" => new("湿润度"),
                "Thickness" => new("玻璃厚度", "需要将对应材质的透明模式设为 Blend。"),
                "RefractiveIndex" => new("折射率"),
                "Absorption" => new("吸收系数"),
                "Density" => new("密度"),
                "Noise" => new("噪声"),
                "LightScattering" => new("主光散射", Range: (0f, 16f)),
                "Haze" => new("大气薄雾", Range: (0, 1)),
                "SunDisk" => new("日轮亮度", Range: (0, 10)),
                "CloudCoverage" => new("云量", "设为 0 关闭体积云。", (0, 1)),
                "CloudDensity" => new("云层密度", Range: (0, 5)),
                "CloudHeight" => new("云底高度 (米)", "云层底部的世界坐标 Y。", (5, 5000)),
                "CloudSpeed" => new("云层速度", "负值反向飘动，设为 0 停止。"),
                "CloudThickness" => new("云层相对厚度", "云层厚度与云底高度的比值。例如云底高 100 米时，0.22 表示厚 22 米。", (.02f, 2)),
                "CloudSelfShadow" => new("云层自阴影", "调节云层内部遮挡阳光的强度。", (0, 1)),
                "CloudGroundShadow" => new("地面云影", "调节云层投在场景表面的阴影强度，设为 0 关闭。", (0, 1)),
                "CloudMultiScattering" => new("多重散射", "调节云层中散射光对暗部的提亮程度。", (0, 1)),
                "SunShafts" => new("云隙光束", "调节阳光穿过云隙后在空气中形成的光束强度，设为 0 关闭。", (0, 3)),
                "CloudSilverLining" => new("云边辉光", "调节逆光下云层边缘的亮度。", (0, 2)),
                "CloudDetail" => new("积云细节", "调节云团表面和边缘的细小起伏。", (0, 1)),
                "OpenHorizon" => new("开阔地平线", "用随日光方向变化的晴空和地平线散射替换默认远山，适合海洋和高空场景。"),
                "AerialPerspective" => new("大气透视", "调节空气散射对远景色彩和对比度的影响。", (0, 2)),
                "Ghosts" => new("鬼影强度"),
                "UseSun" => new("跟随主光"),
                "RimPower" => new("边缘指数"),
                "PulseHz" => new("脉冲频率"),
                "Channel" => new("纹理通道名称", "捕获相机与显示材质使用同名通道。"),
                "UpdateInterval" => new("更新间隔（帧）"),
                "CullingMask" => new("可见层遮罩", "按位选择可见层，-1 表示全部。"),
                "FieldOfView" => new("视野角度"),
                "Orthographic" => new("正交相机"),
                "OrthoHeight" => new("正交视野高度"),
                "Shadows" => new("启用阴影"),
                "Brightness" => new("亮度"),
                _ => null
            },
        (AudioSourceComponent, nameof(AudioSourceComponent.Bus)) => new("混音分组", "Music 音乐，Sfx 音效，Voice 语音。主音量控制全部分组。"),
        (UiControllerComponent, nameof(UiControllerComponent.Horizontal)) => new("水平滚动"),
        (UiControllerComponent, nameof(UiControllerComponent.Vertical)) => new("垂直滚动"),
        (UiControllerComponent, nameof(UiControllerComponent.ScrollSensitivity)) => new("滚轮灵敏度", "调节鼠标滚轮每次滚动的距离。"),
        (UiControllerComponent, nameof(UiControllerComponent.ScrollOffset)) => new("滚动偏移", "从内容左上角向右、向下计算。"),
        (UiControllerComponent, nameof(UiControllerComponent.ContentSize)) => new("内容尺寸", "设为 0 或关闭相应方向的滚动时，该方向跟随滑动框尺寸。"),
        (UiControllerComponent, nameof(UiControllerComponent.Padding)) => new("内边距"),
        (UiControllerComponent, nameof(UiControllerComponent.Spacing)) => new("子项间距", "X 为水平间距，Y 为垂直间距。"),
        (UiControllerComponent, nameof(UiControllerComponent.ChildAlignment)) => new("子项对齐方式"),
        (UiControllerComponent, nameof(UiControllerComponent.ReverseArrangement)) => new("反向排列"),
        (UiControllerComponent, nameof(UiControllerComponent.ChildControlWidth)) => new("控制子项宽度"),
        (UiControllerComponent, nameof(UiControllerComponent.ChildControlHeight)) => new("控制子项高度"),
        (UiControllerComponent, nameof(UiControllerComponent.ChildForceExpandWidth)) => new("扩展子项宽度"),
        (UiControllerComponent, nameof(UiControllerComponent.ChildForceExpandHeight)) => new("扩展子项高度"),
        (UiControllerComponent, nameof(UiControllerComponent.CellSize)) => new("单元格尺寸", "X 为宽度，Y 为高度。"),
        (UiControllerComponent, nameof(UiControllerComponent.Columns)) => new("固定列数", "优先按列数排列。列数和行数都为 0 时自动计算。"),
        (UiControllerComponent, nameof(UiControllerComponent.Rows)) => new("固定行数", "列数为 0 时生效。"),
        (UiControllerComponent, nameof(UiControllerComponent.StartAxis)) => new("排列方向"),
        (UiControllerComponent, nameof(UiControllerComponent.StartCorner)) => new("起始角"),
        (UiControllerComponent, nameof(UiControllerComponent.HorizontalFit)) => new("水平适配"),
        (UiControllerComponent, nameof(UiControllerComponent.VerticalFit)) => new("垂直适配"),
        (UiControllerComponent, nameof(UiControllerComponent.IgnoreLayout)) => new("忽略布局", "不参与父级布局组的排列。"),
        (UiControllerComponent, nameof(UiControllerComponent.MinWidth)) => new("最小宽度", "设为 -1 时自动计算。"),
        (UiControllerComponent, nameof(UiControllerComponent.MinHeight)) => new("最小高度", "设为 -1 时自动计算。"),
        (UiControllerComponent, nameof(UiControllerComponent.PreferredWidth)) => new("首选宽度", "设为 -1 时自动计算。"),
        (UiControllerComponent, nameof(UiControllerComponent.PreferredHeight)) => new("首选高度", "设为 -1 时自动计算。"),
        (UiControllerComponent, nameof(UiControllerComponent.FlexibleWidth)) => new("宽度弹性权重", "按权重分配剩余宽度。设为 -1 时自动计算。"),
        (UiControllerComponent, nameof(UiControllerComponent.FlexibleHeight)) => new("高度弹性权重", "按权重分配剩余高度。设为 -1 时自动计算。"),
        (EnvironmentComponent, nameof(EnvironmentComponent.SkyRotation)) => new("水平旋转 (°)",
            "绕竖直轴旋转全景贴图，同时改变环境反射的方向。", (-180, 180)),
        (EnvironmentComponent, nameof(EnvironmentComponent.SkyBrightness)) => new("天空亮度",
            "调节天空和全景反射的亮度。1 为原始亮度。", (0, 4)),
        (EnvironmentComponent, nameof(EnvironmentComponent.Ambient)) => new("环境光",
            "调节物体表面受到的环境光照。", (0, 4)),
        (EnvironmentComponent, nameof(EnvironmentComponent.GlobalIllumination)) => new("全局光照",
            "调节物体表面反射到周围的间接光强度。0 为关闭，1 为标准强度。", (0, 2)),
        (EnvironmentComponent, nameof(EnvironmentComponent.FogDensity)) => new("雾密度", "设为 0 关闭环境雾。", (0, 15)),
        (EnvironmentComponent, nameof(EnvironmentComponent.Exposure)) => new("曝光 EV", "增加 1 EV 可使曝光量翻倍。", (-4, 4), "后处理"),
        (EnvironmentComponent, nameof(EnvironmentComponent.Bloom)) => new("泛光", Range: (0, 3)),
        (EnvironmentComponent, nameof(EnvironmentComponent.AmbientOcclusion)) => new("环境遮蔽", Range: (0, 2)),
        (EnvironmentComponent, nameof(EnvironmentComponent.Vignette)) => new("暗角", Range: (0, 3)),
        (EnvironmentComponent, nameof(EnvironmentComponent.Saturation)) => new("饱和度", Range: (0, 2)),
        (EnvironmentComponent, nameof(EnvironmentComponent.Contrast)) => new("对比度", Range: (.1f, 2)),
        (EnvironmentComponent, nameof(EnvironmentComponent.Temperature)) => new("色温偏移", Range: (-1, 1)),
        (EnvironmentComponent, nameof(EnvironmentComponent.FocusDistance)) => new("对焦距离 (米)", Range: (.05f, 100), Header: "景深"),
        (EnvironmentComponent, nameof(EnvironmentComponent.Aperture)) => new("模糊半径", "设为 0 关闭景深。", (0, 16)),
        (EnvironmentComponent, nameof(EnvironmentComponent.Reflections)) => new("屏幕空间反射", Range: (0, 1), Header: "渲染"),
        (EnvironmentComponent, nameof(EnvironmentComponent.Cascades)) => new("级联阴影"),
        (EnvironmentComponent, nameof(EnvironmentComponent.Instancing)) => new("GPU 实例化"),
        (LodGroupComponent, nameof(LodGroupComponent.VirtualGeometry)) => new("虚拟几何",
            $"适用于至少 {VirtualGeometry.MinimumTriangles} 个三角形的静态网格，水面和半透明材质除外。其他网格仍按距离切换。"),
        (LodGroupComponent, nameof(LodGroupComponent.PixelError)) => new("像素误差", "开启虚拟几何后生效。值越小，保留的细节越多。", (LodGroupComponent.MinPixelError, LodGroupComponent.MaxPixelError)),
        (LodGroupComponent, nameof(LodGroupComponent.MediumDistance)) => new("中景距离 (米)", "按距离切换细节时生效。"),
        (LodGroupComponent, nameof(LodGroupComponent.FarDistance)) => new("远景距离 (米)", "按距离切换细节时生效。"),
        (LodGroupComponent, nameof(LodGroupComponent.CullDistance)) => new("剔除距离 (米)", "超过此距离时隐藏整个网格。设为 0 关闭距离剔除。"),
        (ClimateComponent, nameof(ClimateComponent.Weather)) => new("天气", "选择全场景的天气。雷雨模式含短暂闪光。"),
        (ClimateComponent, nameof(ClimateComponent.Density)) => new("天气强度", "调节雾的浓度或雨雪强度。", (0, 1)),
        (ClimateComponent, nameof(ClimateComponent.Wind)) => new("风速", "负值改变风向，设为 0 停风。", (-5, 5)),
        (ClimateComponent, nameof(ClimateComponent.Clouds)) => new("云层", "启用天气云层。"),
        (ClimateComponent, nameof(ClimateComponent.DriveSun)) => new("昼夜循环", "开启后，运行时按时刻控制日照。关闭可保留场景的原有布光。"),
        (ClimateComponent, nameof(ClimateComponent.Hour)) => new("起始时刻 (时)", "开启昼夜循环后生效，按 24 小时制设置。", (0, 24)),
        (ClimateComponent, nameof(ClimateComponent.DaySeconds)) => new("一天时长 (秒)", "开启昼夜循环后生效，0 为固定时刻。"),
        (Graphic2DComponent, "AtlasColumns") => new("图集列数"),
        (Graphic2DComponent, "AtlasRows") => new("图集行数"),
        (Graphic2DComponent, "SortingOrder") => new("绘制顺序", "数值较大的精灵后绘制。"),
        (Graphic2DComponent, "Tint") => new("颜色", "红、绿、蓝、不透明度。1 为原色。"),
        (Skeleton2DComponent, "Clip") => new("骨骼动作", "留空时使用首个动作，循环方式由动作资源决定。"),
        (Skeleton2DComponent, "Speed") => new("播放速度", "1 为原速。", (0, 5)),
        (Skeleton2DComponent, "PixelsPerUnit") => new("每单位像素", "角色图像的多少个像素对应一个场景单位。"),
        (Skeleton2DComponent, "Playing") => new("播放动画"),
        (SpriteRendererComponent, "Width") => new("精灵宽度"),
        (SpriteRendererComponent, "Height") => new("精灵高度"),
        (SpriteRendererComponent, "FlipX") => new("水平翻转"),
        (SpriteRendererComponent, "FlipY") => new("垂直翻转"),
        (SpriteRendererComponent, "Frame") => new("起始帧", "从图集左上角开始，从 0 编号。"),
        (SpriteRendererComponent, "FrameCount") => new("连续帧数"),
        (SpriteRendererComponent, "FramesPerSecond") => new("每秒帧数"),
        (SpriteRendererComponent, "FrameSequence") => new("帧序列", "例如 0:0.1,2:0.4,1。冒号后为秒数，省略则使用每秒帧数。留空时播放连续帧。"),
        (SpriteRendererComponent, "Loop") => new("循环播放"),
        (SpriteRendererComponent, "Playing") => new("播放动画"),
        (TilemapComponent, "Width") => new("地图列数"),
        (TilemapComponent, "Height") => new("地图行数"),
        (TilemapComponent, "Layers") => new("图层数"),
        (TilemapComponent, "TileSize") => new("瓦片边长"),
        (TilemapComponent, "SolidLayer") => new("碰撞图层", "从 0 开始编号。设为 -1 时关闭瓦片碰撞。"),
        (TilemapComponent, "Tiles") => new("瓦片编号", "从左下角开始，逗号分列，/ 分行，| 分层。-1 表示空格，例如 0,1/2,-1|3。"),
        (Rigidbody2DComponent, "Velocity") => new("速度"),
        (Rigidbody2DComponent, "GravityScale") => new("重力倍率"),
        (Rigidbody2DComponent, "Kinematic") => new("运动学刚体", "按设定速度移动，不受重力或接触冲量影响。"),
        (Rigidbody2DComponent, "Mass") => new("质量"),
        (Rigidbody2DComponent, "Drag") => new("阻力"),
        (Collider2DComponent, "Offset") => new("中心偏移"),
        (Collider2DComponent, "Size") => new("矩形尺寸"),
        (Collider2DComponent, "Radius") => new("圆形半径"),
        (Collider2DComponent, "Friction") => new("摩擦系数"),
        (Collider2DComponent or ColliderComponent, "Shape") => new("形状"),
        (Collider2DComponent, "Trigger") => new("触发器"),
        (Collider2DComponent, "Bounce") => new("弹性"),
        (NavAgentComponent, "AutoBakeNavMesh") => new("自动烘焙导航网格", "使用静态表面与导航连接，场景加载时自动烘焙。"),
        (NavAgentComponent, "SmoothPath") => new("平滑路径"),
        (NavAgentComponent, "CrowdAvoidance") => new("人群避让"),
        (NavAgentComponent, "AvoidanceRadius") => new("避让半径"),
        (NavLinkComponent, "StartOffset") => new("起点偏移", "相对于当前对象的局部坐标。"),
        (NavLinkComponent, "EndOffset") => new("终点偏移", "相对于当前对象的局部坐标。"),
        (NavLinkComponent, "Kind") => new("连接类型"),
        (NavLinkComponent, "CostMultiplier") => new("代价倍率"),
        (NavLinkComponent, "Bidirectional") => new("允许双向通行"),
        _ => null
    };

    public static string PaddingCaption(int side) => "左右上下"[side] + "内边距";

    public static string LayoutOption(string value) => value switch
    {
        nameof(UiFitMode.Unconstrained) => "不限制", nameof(UiFitMode.MinSize) => "最小尺寸",
        nameof(UiFitMode.PreferredSize) => "首选尺寸",
        nameof(UiGridAxis.Horizontal) => "水平", nameof(UiGridAxis.Vertical) => "垂直",
        nameof(UiGridCorner.UpperLeft) => "左上", nameof(UiGridCorner.UpperRight) => "右上",
        nameof(UiGridCorner.LowerLeft) => "左下", nameof(UiGridCorner.LowerRight) => "右下",
        _ => UiTextInspector.Option(value)
    };

    public static string FluidOption(string value) => value switch
    {
        nameof(FluidDisplay.Water) => "水面", nameof(FluidDisplay.Dye) => "染料",
        nameof(FluidDisplay.Smoke) => "烟雾", nameof(FluidDisplay.Fire) => "火焰",
        nameof(FluidDisplay.Tracks) => "轨迹", nameof(FluidDisplay.Velocity) => "速度",
        nameof(FluidDisplay.Density) => "密度", nameof(FluidDisplay.Hidden) => "隐藏表面",
        nameof(FluidBrush.Source) => "注入源", nameof(FluidBrush.Disc) => "圆盘障碍",
        nameof(FluidBrush.Box) => "矩形障碍", _ => value
    };

    public static string Option(string value) => value switch
    {
        "Legacy" => "原有强度", "Candela" => "坎德拉 (cd)", "Lumen" => "流明 (lm)",
        "Auto" => "自动", "Static" => "静态", "Stationary" => "固定", "Movable" => "可移动",
        nameof(SkyWeather.Clear) => "晴朗", nameof(SkyWeather.Rain) => "降雨", nameof(SkyWeather.Snow) => "飘雪",
        nameof(SkyWeather.Thunderstorm) => "雷雨", nameof(SkyWeather.Fog) => "雾天",
        "Box" => "矩形", "Circle" => "圆形", "Sphere" => "球体", "Capsule" => "胶囊",
        "Cylinder" => "圆柱", "ConvexHull" => "凸包", "StaticMesh" => "静态网格",
        "Floor" => "平地", "Slope" => "斜坡", "Stair" => "台阶", "Jump" => "跳跃",
        "Lift" => "升降", "Drop" => "下落", "Portal" => "传送", _ => value
    };

    public static object Validate(Component component, System.Reflection.PropertyInfo property, object value)
    {
        if (component is LocalLightComponent or LightProbeVolumeComponent &&
            Describe(component,property.Name)?.Range is { } lampRange)
        {
            if (value is float scalar)
            {
                if (!float.IsFinite(scalar)) throw new InvalidDataException("灯具参数必须是有限数值。");
                return Math.Clamp(scalar,lampRange.Min,lampRange.Max);
            }
            if (value is int number) return Math.Clamp(number,(int)lampRange.Min,(int)lampRange.Max);
        }
        if (component is UiControllerComponent { Kind:UiControllerKind.GridLayoutGroup })
        {
            if (property.Name is "Columns" or "Rows" && value is < 0)
                throw new InvalidDataException("行数和列数不能为负。");
            if (property.Name == "CellSize" && value is System.Numerics.Vector2 size && (size.X <= 0 || size.Y <= 0))
                throw new InvalidDataException("单元格的宽度和高度必须大于零。");
        }
        if (component is UiControllerComponent { Kind:UiControllerKind.LayoutElement } &&
            value is float dimension && dimension < 0 && dimension != -1)
            throw new InvalidDataException("布局尺寸和权重应为非负数，设为 -1 时自动计算。");
        if (component is UiControllerComponent { Kind:UiControllerKind.ScrollView } &&
            value is < 0f or System.Numerics.Vector2 { X: < 0 } or System.Numerics.Vector2 { Y: < 0 })
            throw new InvalidDataException("滑动框的内容尺寸、滚动偏移和滚轮灵敏度不能为负。");
        if (component is ClimateComponent or EnvironmentComponent or SkyAtmosphereComponent && value is float amount)
        {
            if (component is SkyAtmosphereComponent && !float.IsFinite(amount))
                throw new InvalidDataException("天空大气与云的参数必须是有限数值。");
            if (Describe(component, property.Name)?.Range is { } range) return Math.Clamp(amount,range.Min,range.Max);
            if (property.Name == nameof(ClimateComponent.DaySeconds) && amount < 0)
                throw new InvalidDataException("一天时长不能为负。");
        }
        if (component is AirFlowComponent or WindZoneComponent or FluidFieldComponent or FluidEmitterComponent)
        {
            if (component is FluidFieldComponent or FluidEmitterComponent)
            {
                if (value is System.Numerics.Vector3 vector && !float.IsFinite(vector.LengthSquared()))
                    throw new InvalidDataException("流体参数必须是有限数值。");
                if (property.Name == nameof(FluidFieldComponent.Resolution) && value is int resolution)
                    return resolution < 96 ? 64 : resolution < 192 ? 128 : 256;
            }
            if (component is AirFlowComponent && value is System.Numerics.Vector3 extent)
            {
                if (!float.IsFinite(extent.LengthSquared()))
                    throw new InvalidDataException("气流域尺寸必须是有限数值。");
                return System.Numerics.Vector3.Clamp(extent,new(2f),new(250f));
            }
            if (value is float scalar && !float.IsFinite(scalar))
                throw new InvalidDataException(component is FluidFieldComponent or FluidEmitterComponent
                    ? "流体参数必须是有限数值。" : "气流参数必须是有限数值。");
            if (Describe(component,property.Name)?.Range is { } limits)
            {
                if (value is float f) return Math.Clamp(f,limits.Min,limits.Max);
                if (value is int n) return Math.Clamp(n,(int)limits.Min,(int)limits.Max);
            }
        }
        if (component is WindZoneComponent && property.Name=="Radius" && value is 0f) return value;
        if (property.Name is "Width" or "Height" or "TileSize" or "Radius" or "CostMultiplier" or "Mass"
            or "AtlasColumns" or "AtlasRows" or "FrameCount" or "Layers" && Convert.ToSingle(value) <= 0)
            throw new InvalidDataException("数值必须大于零。");
        if (property.Name is "Frame" or "FramesPerSecond" or "Friction" or "Drag" && Convert.ToSingle(value) < 0)
            throw new InvalidDataException("数值不能为负。");
        if (property.Name is "AtlasColumns" or "AtlasRows" && (int)value > 4096)
            throw new InvalidDataException("图集行列数不能超过 4096。");
        if (component is TilemapComponent or Skeleton2DComponent || property.Name == "FrameSequence")
        {
            try { property.SetValue(component.Clone(), value); }
            catch (System.Reflection.TargetInvocationException error)
            { throw new InvalidDataException(error.GetBaseException().Message); }
        }
        return value;
    }
}

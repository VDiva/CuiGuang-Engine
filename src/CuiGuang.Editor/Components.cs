using System.Globalization;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using CuiGuang.Rendering;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    GameObject? lockedObject;
    Component? copiedComponent;
    readonly ComponentCatalog scriptCatalog = new();
    static readonly (string Group, string Label, Type Kind)[] components =
    [
        ("物理", "刚体", typeof(RigidBodyComponent)), ("物理", "角色控制器", typeof(CharacterComponent)),
        ("物理", "水流", typeof(WaterFlowComponent)),
        ("物理", "网格布料", typeof(ClothComponent)),
        ("物理", "柔性绳索", typeof(StrandComponent)),
        ("物理", "悬挂摆动", typeof(SuspendedMotionComponent)),
        ("物理", "水面漂浮", typeof(WaterFloatComponent)),
        ("渲染", "透明水面倒影", typeof(WaterReflectionComponent)),
        ("渲染", "自发光与间接光", typeof(RadianceComponent)),
        ("渲染", "镜头区域", typeof(CameraZoneComponent)),
        ("物理", "绳索", typeof(RopeComponent)), ("渲染", "第三人称相机", typeof(ThirdPersonCameraComponent)),
        ("渲染", "网格渲染器", typeof(MeshRendererComponent)), ("渲染", "摄像机", typeof(CameraComponent)),
        ("渲染/灯光", "平行光", typeof(LightComponent)),
        ("渲染/灯光", "点光源", typeof(PointLightComponent)), ("渲染/灯光", "聚光灯", typeof(SpotLightComponent)),
        ("渲染", "跟随摄像机", typeof(CameraFollowComponent)), ("渲染", "环境与后期", typeof(EnvironmentComponent)),
        ("渲染", "多级细节与虚拟几何", typeof(LodGroupComponent)), ("渲染", "材质节点图", typeof(MaterialGraphComponent)),
        ("渲染/灯光", "矩形面光源", typeof(RectLightComponent)),
        ("渲染/灯光", "反射探针", typeof(ReflectionProbeComponent)),
        ("渲染/灯光", "光照探针体积", typeof(LightProbeVolumeComponent)),
        ("渲染", "后处理体积", typeof(PostProcessVolumeComponent)),
        ("渲染", "贴花投影器", typeof(DecalProjectorComponent)),
        ("渲染", "分层材质", typeof(LayeredMaterialComponent)),
        ("渲染/大气", "局部体积雾", typeof(LocalFogVolumeComponent)),
        ("渲染/大气", "天空大气与云", typeof(SkyAtmosphereComponent)),
        ("渲染/灯光", "镜头光晕", typeof(LensFlareComponent)),
        ("渲染/自然", "风场", typeof(WindZoneComponent)),
        ("渲染/自然", "三维气流域", typeof(AirFlowComponent)),
        ("渲染/自然", "二维流场", typeof(FluidFieldComponent)),
        ("渲染/自然", "流体交互", typeof(FluidEmitterComponent)),
        ("渲染/自然", "天气联动", typeof(WeatherDirectorComponent)),
        ("渲染/自然", "网格距离场", typeof(MeshDistanceFieldComponent)),
        ("渲染/摄影机", "电影镜头", typeof(CineCameraComponent)),
        ("渲染/自然", "草地植被", typeof(FoliagePatchComponent)),
        ("渲染/自然", "地形渲染器", typeof(TerrainRendererComponent)),
        ("渲染", "场景捕获", typeof(SceneCaptureComponent)),
        ("渲染", "渲染纹理显示", typeof(CaptureDisplayComponent)),
        ("渲染", "物体高亮", typeof(HighlightComponent)),
        ("特效", "线条渲染器", typeof(LineRendererComponent)),
        ("特效", "拖尾渲染器", typeof(TrailRendererComponent)),
        ("特效", "公告板", typeof(BillboardComponent)),
        ("2D", "灯光 2D", typeof(Light2DComponent)),
        ("2D", "投影遮挡体 2D", typeof(ShadowCaster2DComponent)),
        ("2D", "精灵遮罩", typeof(SpriteMaskComponent)),
        ("2D", "像素完美相机", typeof(PixelPerfectCameraComponent)),
        ("2D", "排序组", typeof(SortingGroup2DComponent)),
        ("动画", "动画控制器", typeof(AnimatorComponent)), ("动画", "时间轴与运镜", typeof(TimelineComponent)),
        ("动画", "自动旋转", typeof(RotateComponent)), ("动画", "上下浮动", typeof(BobComponent)),
        ("特效", "粒子系统", typeof(ParticlesComponent)),
        ("音频与视频", "音频源", typeof(AudioSourceComponent)), ("音频与视频", "视频播放器", typeof(VideoPlayerComponent)),
        ("UI", "画布", typeof(CanvasComponent)), ("UI", "界面元素", typeof(HudComponent)),
        ("UI/布局", "矩形变换", typeof(RectTransformComponent)),
        ("联机", "联机房间", typeof(Networking.NetworkRoomComponent)),
        ("联机", "网络变换", typeof(Networking.NetworkTransform)),
        ("联机", "网络动画", typeof(Networking.NetworkAnimator)),
        ("2D", "精灵渲染器", typeof(SpriteRendererComponent)), ("2D", "瓦片地图", typeof(TilemapComponent)),
        ("2D", "刚体 2D", typeof(Rigidbody2DComponent)), ("玩法", "导航连接", typeof(NavLinkComponent)),
        ("玩法", "导航代理", typeof(NavAgentComponent)), ("玩法", "收集物", typeof(PickupComponent)),
        ("玩法", "事件逻辑", typeof(VisualLogicComponent))
    ];

    static readonly (string Label, Type Kind)[] liveFlowComponents =
    [
        ("流体预设", typeof(LiveFlowPreset)),
        ("流体笔刷", typeof(LiveFlowBrush)),
        ("随流漂移", typeof(LiveFlowDrift))
    ];

    static readonly (string Group, string Label, string TypeName)[] uiComponents =
    [
        ("UI", "画布组", "CanvasGroup"),
        ("UI/控件", "TMP 文字", "Text"), ("UI/控件", "图像", "Image"), ("UI/控件", "原始图像", "RawImage"),
        ("UI/控件", "按钮", "Button"), ("UI/控件", "滑动条", "Slider"), ("UI/控件", "开关", "Toggle"),
        ("UI/控件", "滑动框", "ScrollView"), ("UI/控件", "输入框", "InputField"),
        ("UI/布局", "水平布局组", "HorizontalLayoutGroup"), ("UI/布局", "垂直布局组", "VerticalLayoutGroup"),
        ("UI/布局", "网格布局组", "GridLayoutGroup"), ("UI/布局", "内容尺寸适配器", "ContentSizeFitter"),
        ("UI/布局", "布局元素", "LayoutElement"), ("UI/事件", "图形射线检测器", "GraphicRaycaster"),
        ("UI/事件", "事件系统", "EventSystem"), ("UI/事件", "独立输入模块", "StandaloneInputModule")
    ];

    sealed record ComponentEntry(string Label, string TypeName, Action Run, string Group = "")
    {
        public string Detail { get; } = TypeName == Label ? "C#" : TypeName switch
        {
            nameof(CharacterComponent) => "CharacterController",
            nameof(CameraFollowComponent) => "FollowCamera",
            nameof(NavAgentComponent) => "NavMeshAgent",
            nameof(HudComponent) => "HUD",
            _ => TypeName.Replace("Component", "")
        };
        public string MenuPath => Group.Length == 0 ? Label : Group + "/" + Label;
        string Aliases => TypeName switch
        {
            nameof(ClimateComponent) => "Weather Rain Snow Thunderstorm Fog 雨 雪 雷 雾",
            nameof(LodGroupComponent) => "VirtualGeometry Virtualized Geometry Nanite 高面数 分簇 像素误差",
            nameof(WaterFlowComponent) => "Waves 海浪 浪花",
            nameof(AirFlowComponent) => "Airflow Wind 风场 空气 气流模拟",
            nameof(FluidFieldComponent) => "流体模拟 水面 烟雾 火焰 染料 轨迹",
            nameof(FluidEmitterComponent) => "流场 发射器 注入源 障碍物",
            "Text" => "TMPText 文本",
            "ScrollView" => "滚动视图 滚动框",
            "ContentSizeFitter" => "自适应大小",
            _ => ""
        };
        public bool Matches(string query) => query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(term => MenuPath.Contains(term, StringComparison.OrdinalIgnoreCase)
                || Detail.Contains(term, StringComparison.OrdinalIgnoreCase)
                || Aliases.Contains(term, StringComparison.OrdinalIgnoreCase)
                || TypeName.StartsWith(term, StringComparison.OrdinalIgnoreCase));
    }

    IEnumerable<ComponentEntry> ComponentEntries(GameObject owner)
    {
        if (copiedComponent is { } copy) yield return new("粘贴组件", "", () => RegisterComponent(owner, copy.Clone()));
        foreach (var (group, label, type) in components)
            yield return new(label, type.Name, () => RegisterComponent(owner, (Component)Activator.CreateInstance(type)!), group);
        foreach (var (label, type) in liveFlowComponents)
            yield return new(label, type.Name, () => RegisterComponent(owner,
                new ScriptComponent { ClassName = type.FullName! }), "渲染/自然/LiveFlow");
        yield return new("昼夜天气", nameof(ClimateComponent), () => RegisterComponent(owner, ClimateComponent.CreateWeather()), "渲染");
        yield return new("矩形碰撞体 2D", "BoxCollider2D", () => RegisterComponent(owner, new Collider2DComponent()), "2D");
        yield return new("圆形碰撞体 2D", "CircleCollider2D", () => RegisterComponent(owner, new Collider2DComponent { Shape = CollisionShape2D.Circle }), "2D");
        yield return new("圆柱碰撞体", "CylinderCollider", () => RegisterComponent(owner, new ColliderComponent { Shape = CollisionShape.Cylinder }), "物理/碰撞体");
        yield return new("凸包碰撞体", "ConvexHullCollider", () => RegisterComponent(owner, new ColliderComponent { Shape = CollisionShape.ConvexHull }), "物理/碰撞体");
        yield return new("静态网格碰撞体", "StaticMeshCollider", () => RegisterComponent(owner, new ColliderComponent { Shape = CollisionShape.StaticMesh, Static = true }), "物理/碰撞体");
        yield return new("盒碰撞体", "BoxCollider", () => RegisterComponent(owner, new ColliderComponent()), "物理/碰撞体");
        yield return new("胶囊碰撞体", "CapsuleCollider", () => RegisterComponent(owner,
            new ColliderComponent { Shape = CollisionShape.Capsule, Size = new(1, 2, 1) }), "物理/碰撞体");
        yield return new("球碰撞体", "SphereCollider", () => RegisterComponent(owner, new ColliderComponent { Shape = CollisionShape.Sphere }), "物理/碰撞体");
        foreach (var (group, label, type) in uiComponents)
            yield return new(label, type, () => RegisterComponent(owner, SceneObjectFactory.CreateUIComponent(type), true), group);
        yield return new("事件逻辑图…", "", () => OpenLogicGraph(owner), "玩法");
        if (project != null)
        {
            ComponentCatalog.MenuItem[] menu = [];
            try { scriptCatalog.Refresh(ProjectScripts(), ProjectSettings.Load(ProjectRoot)); menu = scriptCatalog.Menu; }
            catch (Exception ex) { Log("读取脚本组件失败  ·  " + ex.Message); }
            foreach (var entry in menu)
            {
                var parts = entry.title.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (parts.Length == 0) continue;
                yield return new(parts[^1], entry.className, () =>
                    RegisterComponent(owner, scriptCatalog.FromFile(entry.path, entry.className)), string.Join("/", parts[..^1]));
            }
        }
        else if (scripts != null)
            foreach (var name in scripts.Classes)
                yield return new(name, "C#", () => RegisterComponent(owner, new ScriptComponent { ClassName = name,
                    AssetPath = ProjectScripts().FirstOrDefault(x => Path.GetFileNameWithoutExtension(x.Path) == name.Split('.').Last())?.Id ?? "" }), "脚本");
        yield return new("新建并挂载 C# 脚本…", "", () =>
        {
            if (project == null) NewScript();
            else RequestResource(AssetKindOf(".cs")!, ChosenFolder("Scripts"), scriptOwner: owner);
        });
    }

    sealed class ComponentNode(string label, ComponentEntry? entry = null)
    {
        public string Label { get; } = label;
        public ComponentEntry? Entry { get; } = entry;
        public List<ComponentNode> Children { get; } = [];

        public static ComponentNode Tree(IEnumerable<ComponentEntry> entries)
        {
            var root = new ComponentNode("添加组件");
            var groups = new Dictionary<(ComponentNode, string), ComponentNode>();
            foreach (var item in entries)
            {
                var parent = root;
                foreach (var part in item.Group.Split('/', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!groups.TryGetValue((parent, part), out var group))
                    {
                        groups[(parent, part)] = group = new(part);
                        parent.Children.Add(group);
                    }
                    parent = group;
                }
                parent.Children.Add(new(item.Label, item));
            }
            return root;
        }
    }

    void ShowComponentMenu(FrameworkElement? anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = PlacementMode.Bottom };
        MenuCommand(menu, "添加组件…", OpenComponentPicker, "Ctrl+Shift+A");
        MenuDivider(menu);
        var levels = new Queue<(ItemsControl Parent, ComponentNode Node)>();
        levels.Enqueue((menu, ComponentNode.Tree(ComponentEntries(lockedObject ?? selected))));
        while (levels.TryDequeue(out var level))
        {
            foreach (var child in level.Node.Children)
            {
                if (child.Entry is { } entry) MenuCommand(level.Parent, entry.Label, entry.Run);
                else levels.Enqueue((Submenu(level.Parent, child.Label), child));
            }
        }
        menu.IsOpen = true;
    }

    void OpenComponentPicker()
    {
        CloseMediaPreview();
        ShowPane(Pane.Inspector);
        componentButton.BringIntoView();
        componentButton.UpdateLayout();
        ComponentMenu(componentButton, lockedObject ?? selected);
    }

    void ComponentMenu(FrameworkElement anchor, GameObject owner) => BuildComponentPicker(anchor, owner).IsOpen = true;

    Popup BuildComponentPicker(FrameworkElement anchor, GameObject owner)
    {
        var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false, AllowsTransparency = true };
        var field = new TextBox();
        var search = Search(field, "搜索组件或脚本", clearable: true);
        var rows = new StackPanel();
        var scroll = Scroll(rows);
        scroll.Focusable = false;
        var entries = ComponentEntries(owner).ToArray();
        var node = ComponentNode.Tree(entries);
        var parents = new Stack<(ComponentNode Node, int Index)>();
        List<ComponentNode> matches = [];
        int current = 0;
        var back = Btn("‹", "返回上一级", () => { }, 26);
        back.Focusable = false;
        back.FontSize = 20;
        var title = Text("", Fg, 12, true);
        var heading = Docked(back, Tool("close", "关闭", () => popup.IsOpen = false, 26), title.Margin(5));
        var panel = Below(search.Margin(7, 7), Below(Box(heading, Header, 27), scroll.Margin(4, 3, 4, 5)));
        panel.Width = Math.Clamp(anchor.ActualWidth, 292, 420);
        var frame = Box(panel, "#272A31", 344, 4);
        frame.BorderBrush = B("#484C55"); frame.BorderThickness = new(1);
        popup.Child = frame;
        back.Click += (_, _) => Back();

        void Choose(int index)
        {
            var choice = matches[index];
            if (choice.Entry is { } entry)
            {
                popup.IsOpen = false;
                entry.Run();
                return;
            }
            parents.Push((node, index));
            node = choice;
            Filter();
            field.Focus();
        }
        void Back()
        {
            if (field.Text.Length != 0) field.Clear();
            else if (parents.TryPop(out var parent))
            {
                node = parent.Node;
                Filter(parent.Index);
            }
            field.Focus();
        }
        void Filter(int restore = 0)
        {
            var query = field.Text.Trim();
            matches = query.Length == 0 ? node.Children : entries.Where(e => e.Matches(query))
                .Select(e => new ComponentNode(e.MenuPath, e)).ToList();
            title.Text = query.Length == 0 ? node.Label : $"搜索结果  ·  {matches.Count}";
            back.Visibility = parents.Count > 0 || field.Text.Length != 0 ? Visibility.Visible : Visibility.Collapsed;
            rows.Children.Clear();
            current = restore;
            foreach (var choice in matches)
            {
                var detail = choice.Entry is { } item ? Text(item.Detail, Soft, 11.5).Margin(8, 0, 0) : Icon("right", Soft, 13);
                detail.MaxWidth = panel.Width * .42;
                int index = rows.Children.Count;
                var symbol = choice.Label switch
                {
                    "物理" => "cube", "渲染" or "灯光" => "sun", "动画" => "play", "特效" => "sphere",
                    "音频与视频" => "bars", "UI" => "grid", "玩法" => "game", "脚本" => "console", _ => "folder"
                };
                var icon = choice.Entry == null ? Icon(symbol, Accent, 15).Margin(0, 0, 7) : null;
                var row = Btn(Docked(icon, detail, Text(choice.Label)), choice.Entry?.MenuPath ?? choice.Label, () => Choose(index));
                row.Focusable = false;
                row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                Highlight(row, index == current);
                rows.Children.Add(row);
            }
            if (matches.Count == 0) rows.Children.Add(Text("未找到匹配的组件或脚本", Muted).Margin(10, 12));
            if (current == 0) scroll.ScrollToTop();
            else ((Button)rows.Children[current]).BringIntoView();
        }
        panel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { popup.IsOpen = false; anchor.Focus(); }
            else if (!field.IsKeyboardFocused) return;
            else if (field.Text.Length == 0 && e.Key is Key.Left or Key.Back) Back();
            else if (matches.Count == 0) return;
            else if (e.Key == Key.Enter || e.Key == Key.Right && matches[current].Entry == null) Choose(current);
            else if (e.Key is Key.Up or Key.Down)
            {
                Highlight((Button)rows.Children[current], false);
                current = (current + (e.Key == Key.Up ? -1 : 1) + matches.Count) % matches.Count;
                var row = (Button)rows.Children[current];
                Highlight(row, true);
                row.BringIntoView();
            }
            else return;
            e.Handled = true;
        };
        field.TextChanged += (_, _) => Filter();
        Filter();
        popup.Opened += (_, _) => field.Focus();
        return popup;
    }
    void RegisterComponent(GameObject owner, Component component, bool ui = false)
    {
        if (component is EnvironmentComponent) { owner = Light; lockedObject = null; Select(owner); }
        if (component is LodGroupComponent && owner.Meshes.Count == 0) { Log("请选择带网格的对象"); return; }
        if (component is ClimateComponent { Enabled:true } climate && SceneComponentField.WeatherConflict(scene, climate) is { } conflict)
        { Log(conflict); return; }
        if (component is AirFlowComponent { Enabled:true } air && SceneComponentField.AirConflict(scene,air) is { } airConflict)
        { Log(airConflict); return; }
        if (component is not (ScriptComponent or HudComponent or UiControllerComponent or VisualLogicComponent or ColliderComponent or Collider2DComponent) &&
            owner.Components.Any(c => c.GetType() == component.GetType()))
        { Log("此对象已挂载同类型组件"); return; }
        Component[] additions=[component];
        if (ui || component is CanvasComponent or UiControllerComponent or HudComponent { Widget: not null })
        {
            try { additions = SceneObjectFactory.PlanUIComponents(owner, component); }
            catch (Exception ex) { Log(ex.GetBaseException().Message); return; }
        }
        else if (component is ScriptComponent spec && (project != null || ScriptLibrary.BuiltinType(spec.ClassName) != null))
        {
            try
            {
                if (project != null && ScriptLibrary.BuiltinType(spec.ClassName)?.FullName != spec.ClassName)
                    scriptCatalog.Refresh(ProjectScripts(), ProjectSettings.Load(ProjectRoot));
                additions=scriptCatalog.Plan(owner,spec);
            }
            catch(Exception e) { Log(e.GetBaseException().Message); return; }
        }
        Remember();
        if (component is ThirdPersonCameraComponent && owner.GetComponent<CameraComponent>() == null)
            owner.Add(new CameraComponent());
        if (component is CharacterComponent or RopeComponent)
        {
            if (owner.GetComponent<ColliderComponent>() == null) owner.Add(new ColliderComponent());
            if (owner.GetComponent<RigidBodyComponent>() == null) owner.Add(new RigidBodyComponent());
        }
        if (component is PickupComponent)
        {
            var collider = owner.Get<ColliderComponent>() ?? owner.Add(new ColliderComponent());
            collider.Trigger = true;
        }
        if (component is ColliderComponent { Shape: CollisionShape.Box } col && owner.Source == "平面")
        { col.Size = new(10,.2f,10); col.Center = new(0,-.1f,0); col.Static = true; }
        owner.Components.AddRange(additions); RebuildHierarchy(); RebuildInspector();
        if (session != null && component is ScriptComponent) session.Scripts.Bind(scene,scripts);
        Log("已添加组件  ·  " + owner.Name);
        inspector.Dispatcher.BeginInvoke(() => { if (inspector.Children.Count > 0) ((FrameworkElement)inspector.Children[^1]).BringIntoView(); });
    }

    static string LabelFor(string name) => name switch
    {
        "PlayerTemplate"=>"玩家模板名称","Address"=>"主机地址","Port"=>"端口","Capacity"=>"房间人数",
        "WebSocketPath"=>"WebSocket 路径","WebSocketOrigin"=>"允许的网页来源",
        "GameKey"=>"游戏版本标识","SteamAppId"=>"Steam App ID","LobbyId"=>"Steam 房间 ID",
        "AllowLateJoin"=>"允许中途加入","InviteShortcut"=>"按 I 邀请","ShowStatus"=>"显示联机状态",
        "Interpolation"=>"插值秒数","TeleportDistance"=>"瞬移距离",
        "Velocity"=>"速度向量","Drag"=>"阻力","Mass"=>"质量","Gravity"=>"使用重力","JumpSpeed"=>"跳跃速度","FaceMovement"=>"朝向移动",
        "UseLocalInput"=>"读取本地输入","CameraRelative"=>"相对镜头移动","AirControl"=>"空中控制","Acceleration"=>"加速度",
        "Deceleration"=>"减速度","CoyoteTime"=>"离地宽限时间","JumpBufferTime"=>"跳跃缓冲时间","MaxSlopeAngle"=>"最大坡度","StepHeight"=>"跨阶高度",
        "InheritPlatformVelocity"=>"继承平台速度","Anchor"=>"锚点名称","AnchorOffset"=>"锚点偏移","Length"=>"绳长",
        "RopeColor"=>"绳索颜色","RopeRadius"=>"绳索半径","KeepAliveOnSceneLoad"=>"切换场景保持联机","SyncPlatformParents"=>"同步平台挂接",
        "Attached"=>"已连接","LaunchSpeed"=>"弹射速度","ReelSpeed"=>"收绳速度","Elasticity"=>"弹性时间",
        "LookAhead"=>"运动预判秒数","ReturnBlend"=>"运镜结束过渡秒数","ShakeScale"=>"镜头震动强度",
        "BlendSeconds"=>"切换过渡秒数","CameraOffset"=>"机位偏移","Priority"=>"优先级",
        "LockTarget"=>"锁定目标","PivotOffset"=>"镜头支点偏移","Distance"=>"跟随距离","Yaw"=>"水平角","Pitch"=>"俯仰角",
        "MouseSensitivity"=>"鼠标灵敏度","StickSpeed"=>"摇杆转速","CollisionRadius"=>"避障半径","CollisionMask"=>"避障层掩码",
        "RecoverySpeed"=>"镜头回弹速度","FieldOfView"=>"视野角","SpeedFov"=>"加速视野增量","AimFov"=>"瞄准视野角",
        "AimDistance"=>"瞄准距离","Shoulder"=>"肩侧偏移","Aiming"=>"瞄准",
        "Speed"=>"速度","Shape"=>"形状","Size"=>"尺寸","Center"=>"中心","Trigger"=>"触发器","Static"=>"静态","Bounce"=>"弹性",
        "Target"=>"目标名称","Offset"=>"偏移","Smoothing"=>"平滑度","Points"=>"分值","Collector"=>"收集者","Kind"=>"类型",
        "Color"=>"颜色","ClearColor"=>"背景色","Text"=>"文本","Click"=>"点击动作","OnlyOnWin"=>"仅通关显示","FontSize"=>"字号",
        "Volume"=>"音量","Loop"=>"循环","PlayOnStart"=>"启动播放","Rate"=>"每秒发射","Lifetime"=>"生命周期","Interval"=>"间隔",
        "PlaybackRate"=>"播放倍速","Mute"=>"静音","WidthPercent"=>"宽度 %","HeightPercent"=>"高度 %",
        "Action"=>"动作","Event"=>"事件","Key"=>"按键","CellSize"=>"网格大小","Radius"=>"半径","StopDistance"=>"停止距离",
        "DegreesPerSecond"=>"角速度","Height"=>"振幅","Clip"=>"默认动画","MovingClip"=>"移动动画","JumpClip"=>"跳跃动画",
        "FadeSeconds"=>"过渡秒数","X"=>"横向 %","Y"=>"纵向 %","Intensity"=>"强度","Range"=>"范围","InnerAngle"=>"内锥角",
        "OuterAngle"=>"外锥角","CullDistance"=>"剔除距离","MediumDistance"=>"中距离","FarDistance"=>"远距离",
        "SkyBrightness"=>"天空亮度","SkyRotation"=>"天空旋转","Ambient"=>"环境光","GlobalIllumination"=>"全局光照",
        "FogDensity"=>"雾浓度","FogTint"=>"雾色",
        "Exposure"=>"曝光","Bloom"=>"泛光","AmbientOcclusion"=>"环境遮蔽","Vignette"=>"暗角","Saturation"=>"饱和度",
        "Contrast"=>"对比度","Temperature"=>"色温","Aperture"=>"光圈","FocusDistance"=>"对焦距离","Reflections"=>"反射",
        "Cascades"=>"级联阴影","Instancing"=>"实例化",
        "AnchorMin"=>"锚点最小值","AnchorMax"=>"锚点最大值","AnchoredPosition"=>"锚定位置","SizeDelta"=>"尺寸增量","Pivot"=>"轴心",
        "RenderMode"=>"渲染模式","PlaneDistance"=>"平面距离","PixelPerfect"=>"像素对齐","OverrideSorting"=>"覆盖排序",
        "SortingOrder"=>"排序顺序","SortingLayerId"=>"排序层","TargetDisplay"=>"目标显示器","ScaleFactor"=>"缩放系数",
        "ReferencePixelsPerUnit"=>"每单位像素","ScaleMode"=>"缩放模式","ScreenMatchMode"=>"匹配模式",
        "ReferenceResolution"=>"参考分辨率","MatchWidthOrHeight"=>"宽高匹配","Spacing"=>"间距","Padding"=>"内边距",
        "Columns"=>"列数","ChildForceExpandWidth"=>"扩展子项宽","ChildForceExpandHeight"=>"扩展子项高",
        "Alpha"=>"不透明度","Interactable"=>"可交互","BlocksRaycasts"=>"阻止穿透","Navigation"=>"导航事件",
        "IgnoreReversedGraphics"=>"忽略反面","DragThreshold"=>"拖动阈值","RepeatDelay"=>"重复延迟","ActionsPerSecond"=>"每秒动作",
        "Min"=>"最小值","Max"=>"最大值","Value"=>"当前值","Direction"=>"方向","WholeNumbers"=>"整数",
        "Checked"=>"选中","CharacterLimit"=>"字符上限","ReadOnly"=>"只读","Fill"=>"填充比例","PreserveAspect"=>"保持比例",_=>name
    };
    void Field(StackPanel body, string name, object value, Action<object> save, bool positive = false,
        Func<object,object>? prepare = null)
    {
        string label = LabelFor(name);
        void Apply(object result)
        {
            if (prepare != null)
            {
                try { result = prepare(result); }
                catch (InvalidDataException ex) { Log(ex.Message); RebuildInspector(); return; }
            }
            Remember();
            save(result);
            RebuildInspector();
        }
        if (value is bool enabled) { Property(body,label,Tick(enabled,()=>Apply(!enabled))); return; }
        if (value is Enum option)
        {
            string Title(object v) => v is FluidDisplay or FluidBrush
                ? SceneComponentField.FluidOption(v.ToString()!)
                : v is CollisionShape or CollisionShape2D or Core.Navigation.NavLinkKind or SkyWeather or LightBakeMode or LightIntensityUnit
                ? v is CollisionShape.Box ? "盒体" : SceneComponentField.Option(v.ToString()!)
                : v is UiFitMode or UiGridAxis or UiGridCorner ? SceneComponentField.LayoutOption(v.ToString()!)
                : v is UiTextAlignment or UiTextOverflow
                ? UiTextInspector.Option(v.ToString()!) : v.ToString()!;
            var button = Btn(Title(option) + "   ▾",label,()=>{});
            button.Click += (_,_) => Menu(button, Enum.GetValues(option.GetType()).Cast<object>()
                .Select(v => (Title(v), "", (Action)(() => Apply(v)))).ToArray());
            Property(body,label,button); return;
        }
        bool isColor = label.EndsWith("颜色", StringComparison.Ordinal) || name is "ClearColor" or "FogTint" or "透光 RGB";
        if (isColor && value is string color)
        {
            Property(body, label, ColorPicker.Field(color, true, Apply, prepare == null ? save : null));
            return;
        }
        if (value is Vector2 or Vector3 or Vector4)
        {
            int length = value is Vector2 ? 2 : value is Vector3 ? 3 : 4;
            if (isColor && length >= 3)
            {
                var tint = value is Vector3 v3 ? new Vector4(v3, 1) : (Vector4)value;
                bool alpha = length == 4 && name != "ClearColor";
                var initial = ColorPicker.Hex(tint, alpha);
                object Read(string hex)
                {
                    if (hex == initial) return value;
                    var c = UiRichText.SceneColor(hex);
                    return length == 3 ? new Vector3(c.X, c.Y, c.Z) : c;
                }
                Property(body, label, ColorPicker.Field(initial, alpha, s => Apply(Read(s)),
                    prepare == null && name != "ClearColor" && name != "透光 RGB" ? s => save(Read(s)) : null));
                label = alpha ? "RGBA" : "RGB";
            }
            var xyz = new UniformGrid { Rows=1, Columns=length };
            for (int k=0; k<length; k++)
            {
                int i=k;
                float initial = value switch { Vector2 a => a[i], Vector3 b => b[i], _ => ((Vector4)value)[i] };
                var field = new TextBox { Height=24, FontSize=11.5, Padding=new(3,0,1,0), Text=Format(initial),
                    ToolTip = "XYZW"[i].ToString(), Foreground=B(i < 3 ? axisColors[i] : Soft) };
                Commit(field,s =>
                {
                    if (!float.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out var f) || !float.IsFinite(f) || positive && f <= 0)
                    { field.Text = Format(initial); return; }
                    switch (value)
                    {
                        case Vector2 v: v[i] = f; Apply(v); break;
                        case Vector3 v: v[i] = f; Apply(v); break;
                        case Vector4 v: v[i] = f; Apply(v); break;
                    }
                });
                xyz.Children.Add(field.Margin(1));
            }
            Property(body,label,xyz); return;
        }
        if (value is not (float or int or string)) return;
        var input = new TextBox { Text=value is float f ? Format(f) : value.ToString(), Height=24 };
        Commit(input,s =>
        {
            if (value is string) Apply(s);
            else if (value is int && int.TryParse(s,out var i)) Apply(i);
            else if (value is float && float.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out var x) && float.IsFinite(x) && (!positive || x > 0)) Apply(x);
            else input.Text=value.ToString();
        });
        Property(body,label,input);
    }

    void InspectorChoice(StackPanel settings, string title, string[] options, int selected, Action<int> change)
    {
        var label = (uint)selected < options.Length ? options[selected] : "未识别";
        var button = Btn(label + "   ▾",title,()=>{});
        button.Click += (_,_) => Menu(button, options.Select((text,i) => (text,"",(Action)(() =>
        {
            if (i == selected) return;
            Remember();
            change(i);
            RebuildInspector();
        }))).ToArray());
        Property(settings,title,button);
    }

    void InspectCanvas(GameObject owner, CanvasComponent canvas, StackPanel settings)
    {
        void Choice(string title, string[] options, int selected, Action<int> change) =>
            InspectorChoice(settings, title, options, selected, change);
        if (!UiRoot(owner))
        {
            settings.Children.Add(Text("渲染模式跟随根画布",Muted,11));
            Field(settings,"OverrideSorting",canvas.OverrideSorting,v=>canvas.OverrideSorting=(bool)v);
        }
        else
        {
            Choice("渲染模式",["屏幕空间 - 覆盖","屏幕空间 - 摄像机","世界空间"],(int)canvas.RenderMode,mode =>
            {
                UiLayout.SetRenderMode(owner,canvas,(CuiGuang.Core.RenderMode)mode);
                if (!playing && screen.IsVisible) FrameNewCanvas(owner);
            });
            if (canvas.RenderMode == CuiGuang.Core.RenderMode.ScreenSpaceCamera)
            {
                var cameras = scene.Objects.Where(UiLayout.HasCamera).ToList();
                int index = canvas.CameraId == null ? 0 : cameras.FindIndex(o => o.ScriptId == canvas.CameraId) + 1;
                if (canvas.CameraId != null && index == 0) index = -1;
                Choice("渲染摄像机",["自动（主摄像机）", ..cameras.Select(o=>$"{o.Name}   #{scene.Objects.IndexOf(o)+1}")],
                    index, i => canvas.CameraId = i == 0 ? null : ScriptLibrary.Reference(cameras[i-1])[3..]);
                Field(settings,"PlaneDistance",canvas.PlaneDistance,v=>canvas.PlaneDistance=(float)v,true);
            }
            if (canvas.RenderMode != CuiGuang.Core.RenderMode.WorldSpace)
            {
                Choice("缩放模式",["固定像素大小","随屏幕大小缩放"],canvas.ScaleMode,mode=>canvas.ScaleMode=mode);
                if (canvas.ScaleMode == 1)
                {
                    Field(settings,"ReferenceResolution",canvas.ReferenceResolution,v=>canvas.ReferenceResolution=(Vector2)v,true);
                    Choice("匹配模式",["匹配宽度或高度","扩展","收缩"],canvas.ScreenMatchMode,mode=>canvas.ScreenMatchMode=mode);
                    if (canvas.ScreenMatchMode == 0)
                        Range(settings,"宽高匹配",canvas.MatchWidthOrHeight,0,1,v=>canvas.MatchWidthOrHeight=v);
                }
                else Field(settings,"ScaleFactor",canvas.ScaleFactor,v=>canvas.ScaleFactor=(float)v,true);
            }
        }
        if (UiRoot(owner) || canvas.OverrideSorting)
            Field(settings,"SortingOrder",canvas.SortingOrder,v=>canvas.SortingOrder=(int)v);
    }

    void InspectFields(GameObject owner, Component component)
    {
        bool anchored = owner.Get<RectTransformComponent>() != null;
        var widgetType = component switch
        {
            UiControllerComponent ui => ui.Kind.ToString(),
            HudComponent {Widget: { } widget} => widget.Kind.ToString(),
            HudComponent {Kind: HudKind.Label} when anchored => "Text",
            _ => null
        };
        string name = uiComponents.FirstOrDefault(item => item.TypeName == widgetType).Label ?? component switch
        {
            ScriptComponent script => liveFlowComponents.FirstOrDefault(item => item.Kind.FullName == script.ClassName).Label
                ?? script.ClassName,
            ColliderComponent => "碰撞体",
            Collider2DComponent => "碰撞体 2D",
            Skeleton2DComponent => "2D 骨骼角色",
            LogicAssetsComponent => "玩法资源",
            CuiGuang.Gameplay.AdventureComponent => "守灯人 · 玩法",
            WorldKitComponent => "世界草图",
            RouteComponent => "沿线移动",
            ClimateComponent => "昼夜天气",
            _ => components.FirstOrDefault(x=>x.Kind == component.GetType()).Label ?? component.GetType().Name
        };
        var settings = Section(component is ClimateComponent ? "sun" : component is WaterFlowComponent ? "water" : widgetType != null ? "frame" : "console", name, widgetType ??
            (component is ScriptComponent ? "C#" : component.GetType().Name.Replace("Component","")), () =>
        {
            Remember();
            Component fresh = widgetType != null ? SceneObjectFactory.CreateUIComponent(widgetType)
                : (Component)Activator.CreateInstance(component.GetType())!;
            if (component is ScriptComponent sc) fresh = new ScriptComponent { AssetPath=sc.AssetPath,ClassName=sc.ClassName };
            if (component is AnimatorComponent anim) fresh = new AnimatorComponent { Data=anim.Data };
            if (component is Skeleton2DComponent skeleton) fresh = skeleton.Defaults();
            if (component is WaterFlowComponent flow && fresh is WaterFlowComponent water) water.FollowRiver=flow.FollowRiver;
            if (component is ClimateComponent climate)
            {
                if (owner.Source != "world.climate") fresh = ClimateComponent.CreateWeather();
                fresh.Enabled = climate.Enabled;
            }
            if (component is AirFlowComponent) fresh.Enabled = component.Enabled;
            owner.Components[owner.Components.IndexOf(component)] = fresh;
            if (component is PostProcessVolumeComponent) owner.AssetLinks.Remove(".cgvolume");
            RebuildInspector();
        });
        var actions = Row(Btn("复制", "复制组件", () => { copiedComponent = component.Clone(); Log("已复制  ·  " + name); }),
            Tool("trash","移除组件",()=>
            {
                try
                {
                    scriptCatalog.Refresh(ProjectScripts(), ProjectSettings.Load(ProjectRoot));
                    scriptCatalog.CheckRemoval(owner,component);
                }
                catch(Exception e) { Log(e.GetBaseException().Message); return; }
                Remember(); owner.Components.Remove(component);
                foreach (var key in owner.AssetLinks.Keys.ToArray())
                {
                    bool linked = component switch
                    {
                        AnimatorComponent => key is ".cgclip" or ".cgstate" or ".cganim",
                        LogicAssetsComponent => key is ".cgbt" or ".cgbb" or ".cgdialogue" or ".cgquest" or ".cgskill" or ".cgtable",
                        VisualLogicComponent => key == ".cgbp",
                        TimelineComponent => key == ".cgtimeline",
                        Stage2DComponent => key == ".cg2d",
                        Skeleton2DComponent => key == ".cgrig2d",
                        PostProcessVolumeComponent => key == ".cgvolume",
                        HudComponent => key == ".cgui",
                        WorldKitComponent => key == ".cgworld",
                        ParticlesComponent => key == ".cgfx",
                        _ => false
                    };
                    if (linked) owner.AssetLinks.Remove(key);
                }
                RebuildHierarchy(); RebuildInspector();
            }));
        Property(settings,"启用",Docked(null, actions, Tick(component.Enabled,()=>
        {
            if (component is ClimateComponent { Enabled:false } climate && SceneComponentField.WeatherConflict(scene, climate) is { } conflict)
            { Log(conflict); RebuildInspector(); return; }
            if (component is AirFlowComponent { Enabled:false } air && SceneComponentField.AirConflict(scene,air) is { } airConflict)
            { Log(airConflict); RebuildInspector(); return; }
            Remember(); component.Enabled = !component.Enabled; RebuildInspector();
        })));
        if (component is ScriptComponent spec)
        {
            if (ScriptLibrary.ResolveType(scripts, spec.ClassName) is { } scriptType)
            {
                try
                {
                    var runtime = session?.Scripts;
                    if (scriptType == typeof(LiveFlowDrift))
                    {
                        const string key = nameof(LiveFlowDrift.FieldOwner);
                        var fieldsInScene = scene.Objects.Where(o => o != owner &&
                            (o.GetComponent<FluidFieldComponent>() != null || o.Components.OfType<ScriptComponent>()
                                .Any(s => ScriptLibrary.ResolveType(scripts, s.ClassName) == typeof(LiveFlowPreset)))).ToList();
                        var target = spec.Fields.GetValueOrDefault(key);
                        int selected = target?.StartsWith("@g:") == true
                            ? fieldsInScene.FindIndex(o => o.ScriptId == target[3..]) + 1 : 0;
                        InspectorChoice(settings, "流场物体", ["无", ..fieldsInScene.Select(o=>o.Name)], selected, i =>
                        {
                            string raw = i == 0 ? "null" : ScriptLibrary.Reference(fieldsInScene[i-1]);
                            if (runtime == null) spec.Fields[key] = raw;
                            else runtime.ApplyField(spec,key,raw);
                        });
                    }
                    var fields = runtime?.Lookup(spec) is { } instance
                        ? ScriptLibrary.Inspect(instance) : ScriptLibrary.Inspect(ScriptLibrary.Instantiate(scripts, spec));
                    foreach (var field in fields)
                        Field(settings, field.Name, field.Value, value =>
                        {
                            string raw = ScriptLibrary.Serialize(value);
                            if (runtime == null) spec.Fields[field.Name] = raw;
                            else
                            {
                                try { runtime.ApplyField(spec, field.Name, raw); }
                                catch (InvalidDataException ex) { Log(ex.Message); }
                            }
                        });
                }
                catch (Exception ex) { settings.Children.Add(Text(ex.GetBaseException().Message,Accent)); }
            }
            else settings.Children.Add(Btn("编译项目脚本","F6",()=>_ = CompileScripts()));
            if (project?.Find(spec.AssetPath) is { } item) settings.Children.Add(Btn("编辑 " + item.Name,"",()=>EditScript(item.Path)));
            return;
        }
        AddLogicButtons(owner, component, settings);
        if (component is LogicAssetsComponent) return;
        if (component is CanvasComponent canvas)
        {
            InspectCanvas(owner,canvas,settings);
            return;
        }
        if (component is RectTransformComponent rect)
        {
            if (!UiRoot(owner))
            {
                Property(settings, "锚点预设", AnchorButton(owner, rect));
                if (UiOnly(owner)) InspectTransform(owner,settings);
            }
            else if (!UiLayout.IsWorldRoot(owner))
                settings.Children.Add(Text("位置和尺寸由画布模式与游戏视图决定",Muted,11));
        }
        if (component is TimelineComponent) settings.Children.Add(Btn("编辑时间轴…","",OpenTimeline));
        if (component is WorldKitComponent) settings.Children.Add(Btn("编辑世界草图…","",OpenWorldTools));
        if (component is MaterialGraphComponent) settings.Children.Add(Btn("编辑材质节点…","",OpenMaterialGraph));
        if (component is HudComponent hud)
        {
            if (anchored && hud.HasCanvasText()) InspectText(settings,hud);
            else settings.Children.Add(Btn("编辑游戏界面…","",OpenHudDesigner));
            if (hud.Widget is { } control) InspectWidget(settings, control);
        }
        if (component is VisualLogicComponent rule)
        {
            if (rule.FlowRoot == null) settings.Children.Add(LogicNodes(rule,settings));
            else settings.Children.Add(Text($"流程图入口  #{rule.FlowRoot + 1}   ·   请在节点图中编辑", Accent, 11));
            settings.Children.Add(Btn("打开事件逻辑图…","编辑节点与连线",()=>OpenLogicGraph(owner)));
        }
        if (component is AnimatorComponent animator)
        {
            foreach (var clip in animator.Clips) settings.Children.Add(Text(clip, Soft, 11));
            if (animator.Data.Length == 0) settings.Children.Add(Text("导入含动画的 GLB 或 glTF 时自动挂载", Accent, 11));
        }
        if (playing && component is VideoPlayerComponent video)
            settings.Children.Add(Row(Btn("播放","从头播放",video.Play),Btn("暂停","保持当前帧",video.Pause),
                Btn("继续","恢复播放",video.Resume), Btn("停止","关闭视频",video.Stop)));
        foreach (var prop in component.GetType().GetProperties())
            if (prop.Name != "Enabled" && prop.SetMethod?.IsPublic == true &&
                SceneObjectFactory.ShowUIProperty(component, prop.Name, anchored, owner))
            {
                var value = prop.GetValue(component);
                if (prop.PropertyType == typeof(string) &&
                    InspectAsset(settings, owner, component, prop.Name, value as string)) continue;
                if (value == null) continue;
                if (component is HudComponent text && anchored && text.HasCanvasText() && prop.Name is "Text" or "FontSize" or "Color") continue;
                if (component is RectTransformComponent && prop.Name == "AnchoredPosition" && UiOnly(owner)) continue;
                if (component is UiControllerComponent layout && prop.Name == nameof(UiControllerComponent.Padding))
                {
                    for (int i = 0; i < 4; i++)
                    {
                        int side = i;
                        Field(settings,SceneComponentField.PaddingCaption(side),layout.Padding[side],v =>
                        {
                            var padding = layout.Padding;
                            padding[side] = (float)v;
                            layout.Padding = padding;
                        });
                    }
                    continue;
                }
                if (SceneComponentField.Describe(component, prop.Name) is { } field)
                {
                    if (component is Skeleton2DComponent { Clips: { Count: > 0 } clips } actor && prop.Name == "Clip")
                    {
                        string Caption(string clip) => clip.Length == 0 ? $"默认（{clips[0].Name}）" : clip;
                        var choose = Btn(Caption(actor.Clip) + "   ▾", field.Hint ?? "", () => { });
                        choose.Click += (_,_) => Menu(choose, clips.Select(c => c.Name).Prepend("").Select(clip =>
                            (Caption(clip), "", (Action)(() =>
                            {
                                if (actor.Clip == clip) return;
                                Remember();
                                actor.Clip = clip;
                                RebuildInspector();
                            }))).ToArray());
                        Property(settings, field.Caption, choose);
                        continue;
                    }
                    void SaveField(object next)
                    {
                        var previous = (component as PostProcessVolumeComponent)?.Profile;
                        prop.SetValue(component,next);
                        if (component is PostProcessVolumeComponent volume && !ReferenceEquals(previous,volume.Profile))
                            owner.AssetLinks.Remove(".cgvolume");
                    }
                    if (field.Range is { } limits && value is float x)
                        Range(settings,field.Caption,x,limits.Min,limits.Max,v=>SaveField(v));
                    else Field(settings,field.Caption,value,SaveField,
                            prepare:v=>SceneComponentField.Validate(component,prop,v));
                    if (field.Hint != null) ((FrameworkElement)settings.Children[^1]).ToolTip = field.Hint;
                    continue;
                }
                if (component is WaterFlowComponent && WaterFlowField.Describe(prop.Name) is { } water)
                {
                    if (water.Range is { } range && value is float amount)
                        Range(settings,water.Caption,amount,range.Min,range.Max,v=>prop.SetValue(component,v));
                    else Field(settings,water.Caption,value,v=>prop.SetValue(component,v));
                    ((FrameworkElement)settings.Children[^1]).ToolTip = water.Hint;
                    continue;
                }
                bool worldSize = component is RectTransformComponent && prop.Name == "SizeDelta" && UiLayout.IsWorldRoot(owner);
                string key = worldSize ? "画布尺寸" : prop.Name;
                Field(settings,key,value,v=>prop.SetValue(component,v),worldSize);
            }
    }

    void InspectWidget(StackPanel body, UiWidget widget)
    {
        if (widget.Kind is UiKind.Image or UiKind.RawImage)
        {
            FileField(body, "图像", widget.PictureName ?? (widget.Picture != null ? "内嵌图像" : null),
                [".png", ".jpg", ".jpeg", ".bmp"], path =>
            {
                var staged = widget with { };
                if (path == null) UiPictureAsset.Assign(staged, "", null);
                else if (project == null) UiPictureAsset.AssignFile(staged, path);
                else UiPictureAsset.Assign(staged, project.Root, Path.GetRelativePath(project.AssetRoot, path));
                Remember();
                widget.Picture = staged.Picture;
                widget.PictureName = staged.PictureName;
                RebuildInspector();
            }, embedded: project == null, hint: "图像将保存在场景中");
        }
        foreach (var property in SceneObjectFactory.WidgetProperties(widget.Kind))
        {
            if (property == "Direction")
            {
                Field(body, property, (SliderDirection)widget.Direction,
                    value => widget.Direction = (int)(SliderDirection)value);
                continue;
            }
            var info = typeof(UiWidget).GetProperty(property)!;
            var field = SceneComponentField.DescribeWidget(property);
            Field(body, field?.Caption ?? property, info.GetValue(widget)!, value =>
            {
                info.SetValue(widget, value);
                if (property == "Fill") widget.Fill = Math.Clamp(widget.Fill, 0, 1);
                if (property == "CharacterLimit") widget.CharacterLimit = Math.Max(0, widget.CharacterLimit);
                if (widget.Kind == UiKind.Slider)
                {
                    widget.Max = Math.Max(widget.Min, widget.Max);
                    widget.Value = Math.Clamp(widget.WholeNumbers ? MathF.Round(widget.Value) : widget.Value, widget.Min, widget.Max);
                }
            });
            if (field?.Hint is { } hint) ((FrameworkElement)body.Children[^1]).ToolTip = hint;
        }
    }

    FrameworkElement LogicNodes(VisualLogicComponent rule, StackPanel parent)
    {
        var grid = new UniformGrid { Rows=1, Columns=2 };
        var a = new StackPanel(); var b = new StackPanel();
        a.Children.Add(Text("●  触发事件   →", "#87CEFF",11,true).Margin(5));
        b.Children.Add(Text("●  执行动作", "#FFD194",11,true).Margin(5));
        void Choice(StackPanel panel, Enum value, Action<object> set)
        {
            var btn = Btn(value.ToString(),"点击选择节点",()=>{});
            btn.Click += (_,_) => Menu(btn,Enum.GetValues(value.GetType()).Cast<object>().Select(v=>
                (v.ToString()!,"",(Action)(()=>{Remember(); set(v); RebuildInspector();}))).ToArray());
            panel.Children.Add(btn);
        }
        Choice(a,rule.Event,v=>rule.Event=(EventKind)v);
        Choice(b,rule.Action,v=>rule.Action=(GameAction)v);
        grid.Children.Add(Box(a.Margin(4),"#243749",double.NaN,4).Margin(1));
        grid.Children.Add(Box(b.Margin(4),"#463627",double.NaN,4).Margin(1));
        return grid.Margin(0,4);
    }
}

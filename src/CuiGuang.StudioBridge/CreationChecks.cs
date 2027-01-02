using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckObjectCreation(string output)
    {
        var doc = new StudioDocument();
        var camera = new FlyCamera();
        void Change(string op, object data) => doc.Change(op, JsonSerializer.SerializeToElement(data), camera);
        int Create(string shape, int parent = -1)
        {
            Change("create", new { shape, parent });
            return doc.Selected;
        }
        void Add(string type) => Change("addComponent",new { type });
        void Set(string name, string value) => Change("property",new { index=1, name, value });
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidDataException(message);
        }
        static void Reject(Action action)
        {
            try { action(); }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException) { return; }
            throw new Exception("Invalid UI edit accepted");
        }
        int CountEvents() => doc.Scene.Objects.SelectMany(o => o.Components)
            .Count(c => c is UiControllerComponent { Kind: UiControllerKind.EventSystem });
        int CountCanvases() => doc.Scene.Objects.Count(o => o.Components.Any(c => c is CanvasComponent));

        doc.Open("",true);
        Create("empty");
        Add("CapsuleCollider");
        Add("CharacterController");
        Add("Rope");
        Require(doc.Object.Get<RopeComponent>() != null && doc.Object.Get<RigidBodyComponent>() != null &&
            doc.Object.GetComponents<ColliderComponent>() is [{ Shape: CollisionShape.Capsule }], "Adventure controller setup");
        Create("empty");
        Add("ThirdPersonCamera");
        Require(doc.Object.Get<CameraComponent>() != null && doc.Object.Get<ThirdPersonCameraComponent>() != null,
            "Third-person camera dependency");
        doc.Open("", true);
        int button = Create("button");
        int canvas = doc.Scene.Objects.IndexOf(doc.Object.Parent!);
        Require(doc.Object.Get<HudComponent>()?.Widget?.Kind == UiKind.Button &&
            doc.Object.Parent?.Get<CanvasComponent>() != null && CountEvents() == 1 && CountCanvases() == 1 &&
            doc.Scene.Objects.Count == 5 && doc.UiRect(800,600) is [_,320,285,160,30,0,0,1],
            "Button / Canvas / EventSystem or layout");
        doc.History(false);
        Require(!doc.CanUndo && !doc.Dirty && doc.Scene.Objects.Count == 2, "composite UI undo");
        doc.History(true);
        Require(doc.Selected == button && doc.Object.Parent == doc.Scene.Objects[canvas], "composite UI redo");
        doc.MoveUi(button,new(4,3),true);
        doc.MoveUi(button,new(30,-10),false);
        Reject(() => doc.MoveUi(button,new(float.NaN,0),true));
        Require(doc.UiRect(800,600) is [_,350,295,160,30,30,-10,1], "UI drag position");
        doc.History(false);
        Require(doc.Object.Get<RectTransformComponent>()?.AnchoredPosition == Vector2.Zero,"single drag undo");
        doc.History(true);
        void Preset(int id, int horizontal, int vertical, bool reset = false) =>
            Change("anchorPreset",new {id,horizontal,vertical,width=800,height=600,reset});
        Preset(button,3,2);
        Require(doc.UiRect(800,600) is [_,350,295,160,30,30,-310,1] &&
            doc.Object.Get<RectTransformComponent>()!.SizeDelta == new Vector2(-640,30), "anchor preservation");
        Preset(button,0,2,true);
        Require(doc.UiRect(800,600) is [_,0,0,160,30,80,-15,1], "Alt preset aligns top left");
        doc.History(false);
        Require(doc.UiRect(800,600) is [_,350,295,160,30,30,-310,1], "single preset undo");
        Preset(button,3,2);
        Require(doc.CanRedo, "unchanged preset must not replace redo history");
        Preset(button,3,3,true);
        Require(doc.UiRect(800,600) is [_,0,0,800,600,0,0,1], "Alt stretch fills both axes");
        Reject(() => Preset(button,-1,0));
        Reject(() => Preset(canvas,1,1));
        doc.History(false);
        doc.History(false);
        Require(doc.UiRect(800,600) is [_,350,295,160,30,30,-10,1], "invalid presets are atomic");
        int second = Create("button");
        Require(doc.Object.Name == "Button (1)" && doc.Object.Parent == doc.Scene.Objects[canvas] && CountEvents() == 1,
            "existing canvas and unique sibling names");
        Create("eventSystem");
        doc.History(false);
        Require(doc.Selected == button && doc.Scene.Objects.Count == second, "selecting existing EventSystem is not an edit");
        int otherCanvas = Create("canvas");
        Require(CountCanvases() == 2 && CountEvents() == 1 && doc.UiRect(800,600) == null,"second canvas");
        Reject(() => doc.MoveUi(otherCanvas,new(1,1),true));
        Reject(() => Change("removeComponent",new { index=1 }));
        int panel = Create("panel",otherCanvas);
        Require(doc.Object.Parent == doc.Scene.Objects[otherCanvas] && doc.UiRect(800,600) is [_,0,0,800,600,0,0,1],"stretch panel");
        foreach (string shape in new[] {"tmpText","image","rawImage","toggle","inputField","slider"})
        {
            Create(shape,panel);
            Require(doc.Object.Parent == doc.Scene.Objects[panel] && doc.Object.Get<HudComponent>() != null &&
                doc.Object.Get<RectTransformComponent>() != null, "child control " + shape);
        }
        int slider = doc.Selected;
        Set("Max","10");
        Set("Value","8.8");
        Set("WholeNumbers","true");
        Set("Direction","RightToLeft");
        Reject(() => Set("Min","12"));
        Reject(() => Add("Slider"));
        Reject(() => Change("removeComponent",new { index=0 }));
        var message = JsonSerializer.SerializeToElement(doc.Message("changed","test")).GetProperty("nodes")[slider];
        Require(message.GetProperty("canEditAnchors").GetBoolean(),"anchor menu availability");
        var fields = message.GetProperty("properties")[1].GetProperty("fields").EnumerateArray()
            .Select(p => p.GetProperty("name").GetString()).ToArray();
        Require(message.GetProperty("components")[1].GetString() == "SliderComponent" &&
            fields.Contains("Value") && !fields.Contains("Kind") && !fields.Contains("Text"),"typed inspector");
        Change("addComponent",new { id=panel,type="HorizontalLayoutGroup" });
        doc.Selected = slider;
        Require(doc.UiRect(800,600) == null, "layout-driven rect must not drag");
        Reject(() => Preset(slider,0,2,true));
        Reject(() => doc.MoveUi(slider,new(1,1),true));
        var path = Path.Combine(output,"ui.cgs");
        doc.Save(path,false);
        doc.Open(path);
        Require(CountCanvases() == 2 && CountEvents() == 1 && doc.Scene.Objects[slider].Parent == doc.Scene.Objects[panel] &&
            doc.Scene.Objects[slider].Get<HudComponent>()?.Widget is { Kind: UiKind.Slider, Value:9, Direction:1 } &&
            doc.Scene.Objects[button].Get<RectTransformComponent>()!.AnchoredPosition == new Vector2(30,-10),
            "persisted UI controls and hierarchy");
        Console.WriteLine("PASS UI factory, canvas reuse, EventSystem, nested controls, anchored drag, history and reload");

        var scaled = doc.Scene.Clone();
        scaled.Objects[otherCanvas].Get<CanvasComponent>()!.ScaleFactor = 1.5f;
        var container = scaled.Objects[panel];
        container.Get<UiControllerComponent>()!.Enabled = false;
        var layout = container.Get<RectTransformComponent>()!;
        layout.AnchorMin = layout.AnchorMax = new(.25f,.75f);
        layout.SizeDelta = new(360,240);
        var child = scaled.Objects[slider];
        var childLayout = child.Get<RectTransformComponent>()!;
        childLayout.AnchorMin = new(.25f);
        childLayout.AnchorMax = new(.75f);
        childLayout.SizeDelta = new(20,10);
        childLayout.Pivot = new(.25f,.75f);
        childLayout.AnchoredPosition = new(15,-3);
        UiLayout.TryResolve(child,1200,900,out var start);
        for (int h=0; h<4; h++)
        for (int v=0; v<4; v++)
        {
            UiLayout.ApplyAnchorPreset(child,h,v,1200,900);
            Require(UiLayout.TryResolve(child,1200,900,out var next) && next == start,"scaled nested anchor preservation");
        }
        UiLayout.ApplyAnchorPreset(child,3,0,1200,900,true);
        UiLayout.TryResolve(container,1200,900,out var parentBox);
        Require(UiLayout.TryResolve(child,1200,900,out var bottom) && bottom.Width == parentBox.Width &&
            bottom.X == parentBox.X && bottom.Height == start.Height && bottom.Y+bottom.Height == parentBox.Y+parentBox.Height,
            "Alt bottom stretch with custom pivot and scaled parent");
        Reject(() => UiLayout.ApplyAnchorPreset(child,0,0,float.NaN,900));
        Console.WriteLine("PASS all 16 anchor presets, scaled parent, custom pivot, Alt alignment, no-op, rollback and undo");

        doc.Open("",true);
        int surface = Create("canvas");
        JsonElement Inspector() => JsonSerializer.SerializeToElement(doc.Message("changed","test"));
        Dictionary<string,JsonElement> Rows(int index) => Inspector().GetProperty("nodes")[doc.Selected]
            .GetProperty("properties")[index].GetProperty("fields").EnumerateArray()
            .ToDictionary(p=>p.GetProperty("name").GetString()!);
        Require(Rows(1)["RenderMode"].GetProperty("options").GetArrayLength() == 3 &&
            !Rows(1).ContainsKey("RenderCamera") && !Rows(0).ContainsKey("SizeDelta.X"), "overlay driven properties");
        Set("RenderMode","ScreenSpaceCamera");
        Require(Rows(1)["RenderCamera"].GetProperty("type").GetString() == "ref:Camera" &&
            Rows(1).ContainsKey("PlaneDistance"), "camera inspector");
        string cameraLabel = Inspector().GetProperty("references").GetProperty("ref:Camera")[1].GetString()!;
        Set("RenderCamera",cameraLabel);
        Set("PlaneDistance","4.25");
        string cameraPath = Path.Combine(output,"camera-canvas.cgs");
        doc.Save(cameraPath,false);
        doc.Open(cameraPath);
        doc.Selected = surface;
        Reject(() => Set("RenderCamera","not a camera"));
        Reject(() => Set("PlaneDistance","0"));
        Require(doc.MainCamera.ScriptId != null && doc.Object.Get<CanvasComponent>()?.CameraId == doc.MainCamera.ScriptId &&
            Rows(1)["RenderCamera"].GetProperty("value").GetString() == cameraLabel, "camera reference identity");
        Set("RenderCamera","无");
        Require(doc.Object.Get<CanvasComponent>()?.CameraId == null,"automatic main camera");
        doc.History(false);
        Set("RenderMode","WorldSpace");
        Require(UiLayout.IsWorldRoot(doc.Object) && Rows(0).ContainsKey("SizeDelta.X") &&
            !Rows(0).ContainsKey("AnchoredPosition.X") && !Rows(1).ContainsKey("PlaneDistance") &&
            !Rows(1).ContainsKey("ScaleFactor") && doc.Object.Scale == new Vector3(.01f), "world canvas inspector");
        doc.History(false);
        Require(doc.Object.Get<CanvasComponent>() is {RenderMode:CuiGuang.Core.RenderMode.ScreenSpaceCamera, PlaneDistance:4.25f} &&
            doc.Object.Scale == Vector3.One && doc.Object.Get<RectTransformComponent>()?.SizeDelta == Vector2.Zero, "mode undo");
        doc.History(true);
        Change("property",new { index=0,name="SizeDelta.X",value="450" });
        Set("RenderMode","ScreenSpaceOverlay");
        Set("RenderMode","WorldSpace");
        Require(doc.Object.Get<RectTransformComponent>()?.SizeDelta.X == 450,"preserve authored canvas size");
        Create("canvas",surface);
        Require(!Rows(1).ContainsKey("RenderMode") && Rows(1).ContainsKey("OverrideSorting") &&
            Rows(0).ContainsKey("AnchoredPosition.X"), "nested canvas inherits root mode");
        int boardParent = Create("empty");
        int board = Create("worldCanvas",boardParent);
        Require(doc.Object.Parent == doc.Scene.Objects[boardParent] && UiLayout.IsWorldRoot(doc.Object) &&
            doc.Object.Get<RectTransformComponent>()!.SizeDelta == new Vector2(800,600), "world canvas shortcut");
        int caption = Create("tmpText",board);
        Create("cameraCanvas",caption);
        Require(doc.Object.Parent == doc.Scene.Objects[boardParent] && CountEvents() == 1 &&
            doc.Object.Get<CanvasComponent>()?.RenderMode == CuiGuang.Core.RenderMode.ScreenSpaceCamera,
            "explicit canvas modes create independent surfaces in the same scene hierarchy");
        Console.WriteLine("PASS Canvas creation shortcuts, camera binding, plane distance, world size, nested canvas and undo");

        int overlay = Create("canvas");
        int moved = Create("button",overlay);
        doc.MoveUi(moved,new(25,10),true,3);
        Change("reparent",new {id=moved,parent=board});
        var view = UiView.Game(doc.Scene,800,600);
        Require(doc.Object.Scale == Vector3.One && doc.Object.Position.Z == 3 &&
            doc.Object.Get<RectTransformComponent>()?.AnchoredPosition == new Vector2(25,10) &&
            view.TryProject(doc.Object,out var plane) && MathF.Abs(plane.WorldSize.X-1.6f)<.0001f,
            "drop overlay button onto world canvas preserves authored units");
        var descriptor = JsonSerializer.SerializeToElement(doc.ProjectedRect(view));
        Require(descriptor.GetProperty("anchored").GetBoolean() &&
            descriptor.GetProperty("origin").Deserialize<float[]>() is [25,10,3] &&
            descriptor.GetProperty("axes").GetArrayLength()==3,"projected UI drag basis");
        doc.History(false);
        Require(doc.Object.Parent == doc.Scene.Objects[overlay],"undo UI reparent");
        doc.History(false);
        Require(doc.Object.Position.Z == 0 && doc.Object.Get<RectTransformComponent>()!.AnchoredPosition == Vector2.Zero,
            "undo XYZ anchored move");

        doc.Open("",true);
        int root = Create("empty");
        Add("GraphicRaycaster");
        Add("CanvasGroup");
        Require(doc.Object.Get<RectTransformComponent>() != null && doc.Object.Get<CanvasComponent>() != null,"graphic dependencies");
        int controls = Create("empty");
        Add("StandaloneInputModule");
        Reject(() => Change("removeComponent",new { index=0 }));
        Require(CountEvents() == 1, "event dependencies");
        int element = Create("tmpText",controls);
        Require(doc.Object.Parent == doc.Scene.Objects[root] && CountEvents() == 1, "non-UI parent fallback");
        Add("Button");
        Add("Image");
        Reject(() => Change("addComponent",new { ids=new[]{controls,element},type="Button" }));
        Require(doc.Scene.Objects[controls].Get<HudComponent>() == null, "batch attach rollback");
        foreach (var type in new[] {"RawImage","Slider","Toggle","InputField","VerticalLayoutGroup",
                                   "VisualLogic","Timeline","MaterialGraph"}) Add(type);
        Reject(() => Add("GridLayoutGroup"));
        foreach (var shape in new[] {"square","circle","triangle","hexagon"})
        {
            Create(shape,root);
            var mesh = doc.Object.Meshes.Single();
            Require(doc.Object.Parent == doc.Scene.Objects[root] && doc.Object.Get<ColliderComponent>() == null &&
                doc.Object.Get<Collider2DComponent>()?.Shape == (shape == "circle" ? CollisionShape2D.Circle : CollisionShape2D.Box) &&
                mesh.Vertices.All(v => v.Position.Z == 0 && v.Normal == Vector3.UnitZ) &&
                mesh.Indices.Length == (shape switch { "square"=>6, "circle"=>192, "triangle"=>9, _=>18 }), "2D " + shape);
        }
        foreach (var shape in new[] {"spotLight","particles","audio","video"})
        {
            Create(shape,root);
            Require(doc.Object.Parent == doc.Scene.Objects[root] && doc.Object.Components.Count == 1,shape);
        }
        int count = doc.Scene.Objects.Count;
        int cameraNode = Create("camera",root), sunNode = Create("sun",root);
        Require(doc.Scene.Objects.Count == count + 2 && doc.Scene.Objects[cameraNode].Parent == doc.Scene.Objects[root] &&
            doc.Scene.Objects[cameraNode].Get<CameraComponent>() != null &&
            doc.Scene.Objects[sunNode].Parent == doc.Scene.Objects[root] && doc.Scene.Objects[sunNode].Get<LightComponent>() != null,
            "parented camera and directional light components");
        Create("cube",root);
        Add("MeshRenderer");
        Require(doc.Object.Get<MeshRendererComponent>() is {Enabled:true,CastShadows:true}, "Mesh renderer defaults");
        Console.WriteLine("PASS component dependencies and rollback, 2D meshes, camera, renderer, light, effects and audio presets");

        var legacy = JsonSerializer.Deserialize<LodGroupComponent>("""{"MediumDistance":12,"FarDistance":48}""")!;
        Require(legacy is { VirtualGeometry:false, PixelError:1.5f, MediumDistance:12, FarDistance:48 }, "legacy LOD defaults");
        foreach (var (input, expected) in new[] { (0f,.1f), (99f,32f), (float.NaN,1.5f), (float.PositiveInfinity,1.5f) })
        {
            legacy.PixelError = input;
            Require(legacy.PixelError == expected, "finite and bounded pixel error");
        }
        Add("LODGroup");
        int lodObject = doc.Selected, lodIndex = doc.Object.Components.FindIndex(c => c is LodGroupComponent);
        var lodFields = Rows(lodIndex);
        Require(lodFields["VirtualGeometry"].GetProperty("caption").GetString() == "虚拟几何" &&
            lodFields["PixelError"].GetProperty("range").GetProperty("max").GetSingle() == 32, "virtual geometry inspector");
        Change("property", new { index=lodIndex, name="VirtualGeometry", value="true" });
        Change("property", new { index=lodIndex, name="PixelError", value="2.75" });
        doc.History(false);
        Require(doc.Object.Get<LodGroupComponent>() is { VirtualGeometry:true, PixelError:1.5f }, "pixel error undo");
        doc.History(true);
        Change("property", new { index=lodIndex, name="CullDistance", value="123" });
        var snapshot = new RenderSnapshot();
        snapshot.Capture(doc.Scene);
        var lodPath = Path.Combine(output,"virtual-geometry.cgs");
        SceneFile.Save(doc.Scene, lodPath);
        using var binary = new MemoryStream();
        SceneFile.Write(doc.Scene, binary);
        binary.Position = 0;
        foreach (var copy in new[] { snapshot.Scene, SceneFile.Load(lodPath), SceneFile.Read(binary) })
            Require(copy.Objects[lodObject].Get<LodGroupComponent>() is { VirtualGeometry:true, PixelError:2.75f, CullDistance:123 } lod &&
                lod != doc.Object.Get<LodGroupComponent>(), "independent LOD snapshot and scene round trips");
        Console.WriteLine("PASS virtual geometry settings, inspector, undo, render snapshot and text/binary scenes");

        Create("water", root);
        Require(doc.Object.Parent == doc.Scene.Objects[root] && doc.Object.Get<ColliderComponent>() == null &&
            doc.Object.Get<WaterFlowComponent>() is { FollowRiver:false } &&
            doc.Object.Meshes.Single().Material.Kind == (int)SurfaceModel.Water, "water object");
        int flowIndex = doc.Object.Components.FindIndex(c => c is WaterFlowComponent);
        var flowFields = Rows(flowIndex);
        Require(flowFields["Speed"].GetProperty("range").GetProperty("min").GetDouble() < 0 &&
            flowFields["FollowRiver"].GetProperty("type").GetString() == "bool" &&
            flowFields["Buoyancy"].GetProperty("caption").GetString() == "浮力倍率", "water inspector");
        Require(flowFields["WaveHeight"].GetProperty("range").GetProperty("max").GetDouble() == 3 &&
            flowFields["WaveLength"].GetProperty("range").GetProperty("min").GetDouble() == 2 &&
            flowFields["WaveDirection"].GetProperty("range").GetProperty("min").GetDouble() == -180 &&
            flowFields["Breaking"].GetProperty("range").GetProperty("max").GetDouble() == 1, "wave controls");
        Reject(() => Add("WaterFlow"));
        Change("property",new { index=flowIndex, name="Speed", value="-2.5" });
        Require(doc.Object.Get<WaterFlowComponent>()?.Speed == -2.5f, "reverse water flow");
        doc.History(false);
        Require(doc.Object.Get<WaterFlowComponent>()?.Speed > 0, "water flow undo");
        Create("empty");
        Add("WaterFlow");
        Require(doc.Object.Get<WaterFlowComponent>() != null, "water current on empty object");
        Change("property", new { index=0, name="WaveHeight", value="0.6" });
        Require(doc.Object.Get<WaterFlowComponent>()?.WaveHeight == .6f, "wave height");
        doc.History(false);
        Require(doc.Object.Get<WaterFlowComponent>()?.WaveHeight == 0, "wave height undo");
        Console.WriteLine("PASS water preset, signed flow speed, inspector, undo and component attachment");

        Create("empty");
        Add("FluidField");
        Add("FluidEmitter");
        var fluidRows = Rows(0);
        Require(fluidRows["Display"].GetProperty("optionLabels")[(int)FluidDisplay.Tracks].GetString() == "轨迹" &&
            fluidRows["Accent"].GetProperty("type").GetString() == "rgb" &&
            Rows(1)["Brush"].GetProperty("optionLabels")[(int)FluidBrush.Box].GetString() == "矩形障碍",
            "fluid inspector");
        Change("property", new { index=0, name="Resolution", value="210" });
        Change("property", new { index=0, name="Display", value="Water" });
        Set("Brush", "Box");
        Set("Velocity.Z", "-2.5");
        Set("Swirl", "37");
        Require(doc.Object.Get<FluidFieldComponent>() is { Resolution:256, Display:FluidDisplay.Water } &&
            doc.Object.Get<FluidEmitterComponent>() is { Brush:FluidBrush.Box, Velocity.Z:-2.5f, Swirl:20 },
            "fluid settings and limits");
        doc.History(false);
        Require(doc.Object.Get<FluidEmitterComponent>()?.Swirl == 0, "fluid edit undo");
        var field = doc.Object.Get<FluidFieldComponent>()!;
        var accent = field.Accent;
        using (new InspectorColors.Preview(doc.Object,0,"Accent","#00FF00").Show(doc.Object))
            Require(field.Accent == Vector3.UnitY, "fluid color preview");
        Require(field.Accent == accent, "fluid color preview restore");
        Console.WriteLine("PASS fluid field, brush, inspector limits, undo and color preview");

        Create("empty");
        Add("LiveFlowPreset");
        Add("LiveFlowBrush");
        Add("LiveFlowDrift");
        Reject(() => Add("LiveFlowPreset"));
        var builtins = doc.Object.Components.OfType<ScriptComponent>().ToArray();
        Require(builtins.Select(s => s.ClassName).SequenceEqual(
            ["CuiGuang.LiveFlowPreset", "CuiGuang.LiveFlowBrush", "CuiGuang.LiveFlowDrift"]) &&
            builtins.All(s => s.AssetPath.Length == 0), "LiveFlow built-ins have no project source dependency");
        var presetRows = Rows(0);
        Require(presetRows["Preset"].GetProperty("caption").GetString() == "流体预设" &&
            presetRows["Preset"].GetProperty("optionLabels")[(int)FluidDisplay.Water].GetString() == "水面" &&
            Rows(1)["Brush"].GetProperty("optionLabels")[(int)FluidBrush.Box].GetString() == "矩形障碍" &&
            Rows(2)["FieldOwner"].GetProperty("type").GetString() == "ref:GameObject", "LiveFlow inspector");
        Change("property", new { index=0, name="Resolution", value="200" });
        Change("property", new { index=0, name="Preset", value="Smoke" });
        Set("Brush", "Box");
        Require(builtins[0].Fields["Resolution"] == "256" && builtins[0].Fields["Preset"] == "2" &&
            builtins[1].Fields["Brush"] == "2", "LiveFlow editable built-ins");
        doc.History(false);
        Require(!doc.Object.Components.OfType<ScriptComponent>().ElementAt(1).Fields.ContainsKey("Brush"), "LiveFlow undo");
        Console.WriteLine("PASS built-in LiveFlow preset, brush and drift without project scripts, duplicate rejection and undo");

        int sky = Create("empty");
        Add("Climate");
        Require(doc.Object.Get<ClimateComponent>() is { DriveSun:false, DaySeconds:0, Weather:SkyWeather.Rain },
            "standalone weather keeps authored daylight");
        var weather = Rows(0);
        Require(weather["Weather"].GetProperty("optionLabels")[(int)SkyWeather.Fog].GetString() == "雾天" &&
            weather["Density"].GetProperty("range").GetProperty("max").GetDouble() == 1, "weather inspector");
        Change("property", new { index=0, name="Weather", value="Fog" });
        Require(doc.Object.Get<ClimateComponent>()?.Weather == SkyWeather.Fog, "change weather");
        doc.History(false);
        Require(doc.Object.Get<ClimateComponent>()?.Weather == SkyWeather.Rain, "weather undo");
        Reject(() => Change("property", new { index=0, name="DaySeconds", value="-5" }));
        Create("empty");
        Reject(() => Add("Climate"));
        Change("property", new { id=sky, index=0, name="Enabled", value="false" });
        Create("empty");
        Add("Climate");
        Reject(() => Change("property", new { id=sky, index=0, name="Enabled", value="true" }));
        Console.WriteLine("PASS weather controls, fog option, undo and single-controller enforcement");

        int spriteObject = Create("empty");
        Add("SpriteRenderer");
        Add("Rigidbody2D");
        Add("CircleCollider2D");
        Add("BoxCollider2D");
        void Edit2D(int index, string name, string value) => Change("property", new { index, name, value });
        Require(Rows(0)["FrameSequence"].GetProperty("caption").GetString() == "帧序列" &&
            Rows(0)["Tint.A"].GetProperty("caption").GetString() == "颜色 A" &&
            Rows(1)["Velocity.X"].GetProperty("caption").GetString() == "速度 X" &&
            Rows(2)["Shape"].GetProperty("optionLabels")[1].GetString() == "圆形", "2D translated fields");
        Edit2D(0, "AtlasColumns", "3");
        Edit2D(0, "FrameSequence", "0:0.1,2:0.4,1");
        Edit2D(0, "Tint", "#401FA4C6");
        Require(Rows(0)["Tint"].GetProperty("type").GetString() == "argb" &&
            doc.Object.Get<SpriteRendererComponent>()!.Tint == UiRichText.SceneColor("#401FA4C6"),
            "2D swatch sets all four channels");
        Edit2D(0, "Tint.A", "0.4");
        Edit2D(1, "Velocity.X", "-2.5");
        Edit2D(3, "Trigger", "true");
        Reject(() => Edit2D(0, "FrameSequence", "1:-2"));
        Reject(() => Edit2D(0, "AtlasColumns", "0"));
        int mapObject = Create("empty");
        Add("Tilemap");
        Edit2D(0, "AtlasColumns", "4");
        Edit2D(0, "Tiles", "0,1/2,-1|3");
        Edit2D(0, "SolidLayer", "1");
        Reject(() => Edit2D(0, "Tiles", "-2"));
        Require(Rows(0)["SolidLayer"].GetProperty("caption").GetString() == "碰撞图层", "translated tile fields");
        var file2D = Path.Combine(output,"2d-inspector.cgs");
        SceneFile.Save(doc.Scene, file2D);
        var saved2D = SceneFile.Load(file2D);
        var hero2D = saved2D.Objects[spriteObject];
        Require(hero2D.Get<SpriteRendererComponent>() is { FrameSequence:"0:0.1,2:0.4,1", AtlasColumns:3, Tint.W:.4f } &&
            hero2D.Get<Rigidbody2DComponent>()?.Velocity.X == -2.5f &&
            hero2D.Components.OfType<Collider2DComponent>().ToArray() is [{ Shape:CollisionShape2D.Circle }, { Trigger:true }] &&
            saved2D.Objects[mapObject].Get<TilemapComponent>() is { Width:2, Height:2, Layers:2, SolidLayer:1 } map2D &&
            map2D.GetTile(0, 0, 1) == 3 && map2D.GetTile(1, 1) == -1, "2D inspector persistence");
        Console.WriteLine("PASS 2D component inspector, validation, labels, multiple colliders and scene reload");

        doc.Open("", true);
        int cube = Create("cube"), sphere = Create("sphere");
        var originalTint = doc.Object.Tint;
        var preview = new InspectorColors.Preview(doc.Object,-1,"Tint","#5112CAFC");
        using (preview.Show(doc.Object))
            Require(doc.Object.Tint == UiRichText.SceneColor("#5112CAFC"), "temporary material preview");
        Require(doc.Object.Tint == originalTint && preview.Show(doc.Scene.Objects[cube]) == null, "preview scope and target guard");
        Change("property",new { ids=new[] {sphere,cube}, index=-1, name="Tint", value="#804734DD" });
        Require(doc.Object.Tint == UiRichText.SceneColor("#804734DD") && doc.Object.Tint == doc.Scene.Objects[cube].Tint,
            "mesh color supports group edit without renderer components");
        doc.History(false);
        Require(doc.Object.Tint == Vector4.One && doc.Scene.Objects[cube].Tint == Vector4.One, "single mesh color undo");
        doc.Object.MaterialSlots[0] = new MaterialSlot { Tint = Vector4.One };
        var tintFields = Inspector().GetProperty("nodes")[sphere].GetProperty("meshTints");
        Require(tintFields.GetArrayLength() == 1 && tintFields[0].GetProperty("name").GetString() == "Tint.0",
            "slot overrides replace unused object tint");
        Reject(() => Change("property",new { index=-1, name="Tint", value="#123456" }));
        Change("property",new { index=-1, name="Tint.0", value="#993311" });
        Require(doc.Object.MaterialSlots[0].Tint == UiRichText.SceneColor("#993311") && doc.Object.Tint == Vector4.One,
            "slot color independent of inherited tint");
        Create("light");
        Require(Rows(0)["Color"].GetProperty("type").GetString() == "rgb" && Rows(0).ContainsKey("Color.X"),
            "RGB swatch preserves numeric channels");
        Reject(() => Change("property",new { index=0, name="Color", value="#80CCAA44" }));
        Change("property",new { index=0, name="Color", value="#FF0080" });
        Require(doc.Object.Get<PointLightComponent>()!.Color == new Vector3(1,0,128 / 255f), "light RGB conversion");
        Console.WriteLine("PASS inspector mesh and slot tints, color multi-edit, undo, sprite alpha and RGB lights");

        doc.CreateProject(Path.Combine(output,"PictureTest"));
        string folder = Directory.CreateDirectory(Path.Combine(doc.ProjectRoot,"Assets","Sprites")).FullName;
        byte[] pixel = new byte[58];
        pixel[0]=66; pixel[1]=77; pixel[2]=58; pixel[10]=54; pixel[14]=40;
        pixel[18]=1; pixel[22]=1; pixel[26]=1; pixel[28]=24; pixel[55]=255;
        string picture = Path.Combine(folder,"图标.bmp");
        File.WriteAllBytes(picture,pixel);
        File.WriteAllText(Path.Combine(folder,"invalid.png"),"not an image");
        using (var file = File.Create(Path.Combine(folder,"oversize.jpg"))) file.SetLength(4*1024*1024+1);
        int movie = Create("video");
        void OutputTo(string value) => Change("property",new { index=0, name="TargetTexture", value });
        var videoFields = Rows(0);
        Require(videoFields["TargetTexture"].GetProperty("type").GetString() == "string" &&
            videoFields.ContainsKey("WidthPercent"), "screen video layout and editable output name");
        OutputTo("  Intro  ");
        Change("property",new { index=0, name="MaxTextureSize", value="960" });
        Require(!Rows(0).ContainsKey("WidthPercent") && doc.Object.Get<VideoPlayerComponent>()?.TargetTexture == "Intro",
            "texture output hides overlay fields");
        OutputTo("");
        Require(Rows(0).ContainsKey("WidthPercent"), "clear video output restores overlay fields");
        doc.History(false);
        int image = Create("rawImage");
        var choices = JsonSerializer.SerializeToElement(doc.Message("changed","test")).GetProperty("references")
            .GetProperty("asset:Texture2D").Deserialize<string[]>()!;
        Require(choices.Contains("Sprites/图标.bmp") && !choices.Contains("Sprites/oversize.jpg"), "project texture choices");
        Set("Picture","Sprites/图标.bmp");
        Reject(() => Set("Picture","Sprites/invalid.png"));
        Reject(() => Set("Picture","Sprites/oversize.jpg"));
        Reject(() => Set("Picture","../图标.bmp"));
        Reject(() => Set("Picture",picture));
        doc.History(false);
        Require(doc.Object.Get<HudComponent>()!.Widget!.Picture == null,"image assignment undo");
        doc.History(true);
        Set("Picture","无");
        Require(doc.Object.Get<HudComponent>()!.Widget!.Picture == null,"image cleared");
        doc.History(false);
        Require(Rows(1)["Color"].GetProperty("type").GetString() == "argb", "RawImage color swatch");
        var imageColor = doc.Object.Get<HudComponent>()!.Color;
        using (new InspectorColors.Preview(doc.Object,1,"Color","#4511CD88").Show(doc.Object))
            Require(doc.Object.Get<HudComponent>()!.Color == "#4511CD88", "temporary image preview");
        Require(doc.Object.Get<HudComponent>()!.Color == imageColor, "cancel restores image color");
        Set("Color","#801234AB");
        Reject(() => Set("Color","#QQ1234AB"));
        Require(Rows(1)["RenderTexture"].GetProperty("caption").GetString() == "渲染纹理", "RawImage texture input");
        Set("RenderTexture","Intro");
        Set("PreserveAspect","true");
        Set("RenderTexture","");
        Require(doc.Object.Get<HudComponent>()!.Widget!.RenderTexture == "", "clear RawImage texture");
        Require(!JsonSerializer.Serialize(new UiWidget {Kind=UiKind.RawImage},SceneFile.JsonOptions).Contains("RenderTexture") &&
            !JsonSerializer.Serialize(new VideoPlayerComponent(),SceneFile.JsonOptions).Contains("TargetTexture"),
            "no empty texture fields in legacy scenes");
        doc.History(false);
        string saved = Path.Combine(output,"picture.cgs");
        doc.Save(saved,false);
        doc.Open(saved);
        var restored = doc.Scene.Objects[image].Get<HudComponent>()!.Widget!;
        Require(restored.PictureName == "Sprites/图标.bmp" && restored.Picture!.SequenceEqual(pixel) &&
            doc.Scene.Objects[image].Get<HudComponent>()!.Color == "#801234AB", "embedded UI image and tint");
        Require(restored is { RenderTexture:"Intro", PreserveAspect:true } &&
            doc.Scene.Objects[movie].Get<VideoPlayerComponent>() is { TargetTexture:"Intro", MaxTextureSize:960 },
            "video texture binding and limit survive undo and reload");
        Console.WriteLine("PASS VideoPlayer and RawImage texture fields, clear, undo, reload and embedded fallback");
        Console.WriteLine("PASS UI texture choices, embedded bytes, project boundary, malformed image, size rejection, clear and undo");

        doc.Open("",true);
        int scroll = Create("scrollView");
        Require(doc.Object.Get<RectTransformComponent>()?.SizeDelta == new Vector2(320,200) &&
            doc.Object.Get<HudComponent>()?.Widget?.Kind == UiKind.Image &&
            doc.Object.Get<UiControllerComponent>() is { Kind:UiControllerKind.ScrollView, Horizontal:false, Vertical:true } &&
            CountCanvases() == 1 && CountEvents() == 1, "scroll view preset and dependencies");
        int scrollIndex = doc.Object.Components.FindIndex(c => c is UiControllerComponent { Kind:UiControllerKind.ScrollView });
        var scrollFields = Rows(scrollIndex);
        Require(Inspector().GetProperty("nodes")[scroll].GetProperty("components")[scrollIndex].GetString() == "ScrollViewComponent" &&
            scrollFields.Keys.ToHashSet().SetEquals(["Enabled","Horizontal","Vertical","ScrollSensitivity",
                "ContentSize.X","ContentSize.Y","ScrollOffset.X","ScrollOffset.Y"]) &&
            scrollFields["ContentSize.Y"].GetProperty("caption").GetString() == "内容尺寸 Y", "scroll view inspector");
        void SetScroll(string name, string value) => Change("property", new { index=scrollIndex, name, value });
        SetScroll("Horizontal","true");
        SetScroll("ContentSize.X","512");
        SetScroll("ScrollOffset.Y","60");
        SetScroll("ScrollSensitivity","22");
        Reject(() => SetScroll("ScrollSensitivity","-1"));
        Reject(() => SetScroll("ScrollOffset.X","-5"));
        Reject(() => SetScroll("ContentSize.Y","-1"));
        Reject(() => SetScroll("Columns","2"));
        Reject(() => Add("ScrollView"));
        doc.History(false);
        Require(doc.Object.Get<UiControllerComponent>()!.ScrollSensitivity == 40, "scroll view edit undo");
        doc.History(true);
        int scrollChild = Create("tmpText",scroll);
        string scrollPath = Path.Combine(output,"scroll.cgs");
        doc.Save(scrollPath,false);
        doc.Open(scrollPath);
        Require(doc.Scene.Objects[scrollChild].Parent == doc.Scene.Objects[scroll] &&
            doc.Scene.Objects[scroll].Get<UiControllerComponent>() is { Kind:UiControllerKind.ScrollView,
                Horizontal:true, Vertical:true, ContentSize.X:512, ScrollOffset.Y:60, ScrollSensitivity:22 },
            "scroll view children and properties round-trip");
        Create("empty");
        Add("ScrollView");
        Require(doc.Object.Get<RectTransformComponent>()?.SizeDelta == new Vector2(320,200) &&
            doc.Object.Get<UiControllerComponent>()?.Kind == UiControllerKind.ScrollView, "attach scroll view");
        Console.WriteLine("PASS Scroll view preset, component, inspector, undo and hierarchy reload");

        doc.Open("",true);
        int horizontal = Create("horizontalLayoutGroup");
        Require(doc.Object.Get<RectTransformComponent>()?.SizeDelta == new Vector2(480,100) &&
            doc.Object.Get<UiControllerComponent>()?.Kind == UiControllerKind.HorizontalLayoutGroup &&
            doc.Object.Parent?.Get<CanvasComponent>() != null && CountCanvases() == 1 && CountEvents() == 1,
            "horizontal group creates a canvas and event system");
        var linearFields = Rows(1);
        Require(linearFields.ContainsKey("ChildControlWidth") && linearFields.ContainsKey("ChildControlHeight") &&
            linearFields.ContainsKey("ChildForceExpandWidth") && linearFields.ContainsKey("ChildForceExpandHeight") &&
            !linearFields.ContainsKey("CellSize.X") && !linearFields.ContainsKey("HorizontalFit") &&
            linearFields["ChildAlignment"].GetProperty("optionLabels").GetArrayLength() == 9,
            "linear layout inspector");
        Set("ChildControlWidth","false");
        Set("ChildForceExpandHeight","false");
        Set("Spacing.X","6.5");
        Set("ChildAlignment","BottomRight");
        Set("ReverseArrangement","true");
        Reject(() => Set("StartAxis","Vertical"));
        int vertical = Create("verticalLayoutGroup");
        Require(doc.Object.Get<RectTransformComponent>()?.SizeDelta == new Vector2(240,360) &&
            doc.Object.Get<UiControllerComponent>()?.Kind == UiControllerKind.VerticalLayoutGroup, "vertical group preset");
        int grid = Create("gridLayoutGroup",vertical);
        Require(doc.Object.Parent == doc.Scene.Objects[vertical] &&
            doc.Object.Get<RectTransformComponent>()?.SizeDelta == new Vector2(320,320) &&
            doc.Object.Get<UiControllerComponent>()?.Kind == UiControllerKind.GridLayoutGroup &&
            CountCanvases() == 1 && CountEvents() == 1, "nested grid group uses existing canvas");
        var gridFields = Rows(1);
        Require(!gridFields.ContainsKey("ChildControlWidth") &&
            gridFields["StartAxis"].GetProperty("optionLabels").Deserialize<string[]>()!.SequenceEqual(["水平","垂直"]) &&
            gridFields["StartCorner"].GetProperty("optionLabels").Deserialize<string[]>()!.SequenceEqual(["左上","右上","左下","右下"]),
            "grid options are localized");
        for (int side = 0; side < 4; side++)
        {
            string key = "Padding." + "XYZW"[side];
            Require(gridFields[key].GetProperty("caption").GetString() == "左右上下"[side] + "内边距", "padding side " + key);
            Set(key,(side+1).ToString());
        }
        Reject(() => Set("Padding.R","4"));
        Reject(() => Set("Padding.Y","NaN"));
        Reject(() => Set("Columns","-1"));
        Reject(() => Set("Rows","-1"));
        Reject(() => Set("CellSize.X","0"));
        Set("CellSize.X","48");
        Set("CellSize.Y","32");
        Set("StartAxis","Vertical");
        Set("StartCorner","LowerRight");
        Set("Columns","3");
        Set("Rows","2");
        doc.History(false);
        Require(doc.Object.Get<UiControllerComponent>() is { Columns:3, Rows:0 }, "grid edit undo");
        doc.History(true);
        Add("ContentSizeFitter");
        var fitFields = Rows(2);
        Require(fitFields.Keys.ToHashSet().SetEquals(["Enabled","HorizontalFit","VerticalFit"]) &&
            fitFields["HorizontalFit"].GetProperty("value").GetString() == "PreferredSize" &&
            fitFields["VerticalFit"].GetProperty("optionLabels").Deserialize<string[]>()!.SequenceEqual(["不限制","最小尺寸","首选尺寸"]),
            "content size fitter modes");
        void SetLayout(string name, string value) => Change("property",new { index=2, name, value });
        SetLayout("HorizontalFit","Unconstrained");
        SetLayout("VerticalFit","MinSize");
        Reject(() => SetLayout("HorizontalFit","Horizontal"));
        int layoutChild = Create("button",grid);
        Add("LayoutElement");
        Require(!UiLayout.CanEditAnchors(doc.Object) && Rows(2).Keys.ToHashSet().SetEquals(
            ["Enabled","IgnoreLayout","MinWidth","MinHeight","PreferredWidth","PreferredHeight","FlexibleWidth","FlexibleHeight"]),
            "layout element fields and parent-driven position");
        SetLayout("IgnoreLayout","true");
        Require(UiLayout.CanEditAnchors(doc.Object), "ignore layout restores anchor editing");
        SetLayout("MinWidth","40");
        SetLayout("PreferredHeight","55");
        SetLayout("FlexibleWidth","2");
        SetLayout("FlexibleHeight","-1");
        Reject(() => SetLayout("MinWidth","-0.5"));
        string layoutFile = Path.Combine(output,"layout.cgs");
        doc.Save(layoutFile,false);
        doc.Open(layoutFile);
        Require(doc.Scene.Objects[horizontal].Get<UiControllerComponent>() is { ChildControlWidth:false,
                ChildForceExpandHeight:false, ChildAlignment:UiTextAlignment.BottomRight, ReverseArrangement:true, Spacing.X:6.5f } &&
            doc.Scene.Objects[grid].Get<UiControllerComponent>() is { StartAxis:UiGridAxis.Vertical, StartCorner:UiGridCorner.LowerRight,
                Columns:3, Rows:2, Padding:var inset, CellSize:var cell } && inset == new Vector4(1,2,3,4) && cell == new Vector2(48,32) &&
            doc.Scene.Objects[grid].Components[2] is UiControllerComponent { Kind:UiControllerKind.ContentSizeFitter,
                HorizontalFit:UiFitMode.Unconstrained, VerticalFit:UiFitMode.MinSize } &&
            doc.Scene.Objects[layoutChild].Get<UiControllerComponent>() is { Kind:UiControllerKind.LayoutElement, IgnoreLayout:true,
                MinWidth:40, PreferredHeight:55, FlexibleWidth:2, FlexibleHeight:-1 }, "UI layout round-trip");
        Console.WriteLine("PASS UI layout presets, localized inspector, all padding sides, sizing, exclusions, undo and reload");

        doc.CreateProject(Path.Combine(output,"TextInspector"));
        int classic = Create("empty",Create("canvas"));
        doc.Object.Add(new RectTransformComponent { SizeDelta = new(160,30) });
        doc.Object.Add(new HudComponent { Text = "旧文本" });
        doc.Save(doc.FilePath,true);
        doc.Open(doc.FilePath);
        doc.Selected = classic;
        Require(doc.Object.Get<RectTransformComponent>()!.SizeDelta == new Vector2(160,30) &&
            doc.Object.Get<HudComponent>() is { Text:"旧文本", Typography:null } && Rows(1).ContainsKey("Typography.FontFamily") &&
            doc.Scene.Objects[classic].Get<HudComponent>()!.Typography == null,"classic text keeps legacy layout and data");
        Create("empty");
        Add("Text");
        Require(doc.Object.Get<HudComponent>() is { FontSize:36, Typography.Alignment:UiTextAlignment.Center } &&
            doc.Object.Get<RectTransformComponent>()?.SizeDelta == new Vector2(320,80), "Text component uses TMP defaults");
        Create("text");
        Require(doc.Object.Get<HudComponent>() is { FontSize:36, Typography.Alignment:UiTextAlignment.Center },
            "old text command creates TMP text");
        Create("button");
        Require(Rows(1)["Typography.Alignment"].GetProperty("value").GetString() == "Center","button caption defaults");
        Set("Typography.Italic","true");
        Require(doc.Object.Get<HudComponent>()!.Typography is { Italic:true, Bold:true } &&
            !UiTextStyle.Button.Italic,"editing button leaves shared defaults intact");
        Create("image");
        Require(!Rows(1).ContainsKey("Typography.FontFamily") && Rows(1)["Color"].GetProperty("type").GetString() == "argb",
            "Image has a color swatch and no typography");
        Reject(()=>Set("Typography.Bold","true"));
        int tmp = Create("tmpText");
        Require(doc.Object.Get<HudComponent>() is { Kind:HudKind.Label, FontSize:36, Typography.Alignment:UiTextAlignment.Center } &&
            doc.Object.Get<RectTransformComponent>()!.SizeDelta == new Vector2(320,80) && CountCanvases()==1 && CountEvents()==1,
            "TMP text preset reuses canvas");
        Require(Rows(1)["Typography.Alignment"].GetProperty("options").GetArrayLength() == 9 &&
            !Rows(1).ContainsKey("Typography.FontData") && !Rows(1).ContainsKey("Typography.MinSize") &&
            Inspector().GetProperty("references").GetProperty("font:system").GetArrayLength()>0, "safe system font choices and conditional fields");
        Set("Text",@"<b>第一行</b>\n第二行\\n");
        Set("Typography.Alignment","BottomRight");
        Set("Typography.AutoSize","true");
        Require(Rows(1).ContainsKey("Typography.MinSize"),"automatic size bounds");
        Set("Typography.MinSize","12");
        Set("Typography.WordSpacing","2.5");
        Set("Typography.OutlineWidth","1.5");
        Set("Typography.Shadow","true");
        Set("Typography.ShadowOffset.Y","-3");
        Set("Typography.Gradient","true");
        Set("Typography.GradientColor","#55AACC");
        var beforePreview = doc.Object.Get<HudComponent>()!.Typography;
        using (new InspectorColors.Preview(doc.Object,1,"Typography.GradientColor","#657812DD").Show(doc.Object))
            Require(doc.Object.Get<HudComponent>()!.Typography!.GradientColor == "#657812DD", "typography preview");
        Require(ReferenceEquals(doc.Object.Get<HudComponent>()!.Typography,beforePreview), "preview restores original style");
        Set("Typography.GlowWidth","2");
        Reject(()=>Set("Typography.MaxSize","9"));
        Reject(()=>Set("Typography.OutlineWidth","-1"));
        Reject(()=>Set("Typography.ShadowOffset.Z","1"));
        Reject(()=>Set("Typography.GlowColor","oops"));
        Reject(()=>Set("Typography.FontData","any"));
        Require(doc.Object.Get<HudComponent>() is { Text:"<b>第一行</b>\n第二行\\n",
            Typography:{ Alignment:UiTextAlignment.BottomRight, AutoSize:true, MinSize:12, WordSpacing:2.5f,
                OutlineWidth:1.5f, ShadowOffset.Y:-3, GradientColor:"#55AACC", GlowWidth:2 } }, "multiline, style and effects");
        doc.History(false);
        Require(doc.Object.Get<HudComponent>()!.Typography!.GlowWidth==0,"typography undo survives rejected edits");
        doc.History(true);
        string fontDir = Directory.CreateDirectory(Path.Combine(doc.ProjectRoot,"Assets","Fonts")).FullName;
        File.WriteAllBytes(Path.Combine(fontDir,"invalid.otf"),new byte[32]);
        Reject(()=>Set("Typography.FontFile","Fonts/invalid.otf"));
        Reject(()=>Set("Typography.FontFile","../outside.ttf"));
        Reject(()=>Set("Typography.FontFile","Fonts/image.png"));
        string systemFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        var local = new[]{"CascadiaMono.ttf","segoeui.ttf"}.Select(f=>Path.Combine(systemFonts,f)).FirstOrDefault(File.Exists);
        if (local != null)
        {
            string file = Path.Combine(fontDir,"Test.ttf");
            File.Copy(local,file);
            Require(Inspector().GetProperty("references").GetProperty("asset:Font").Deserialize<string[]>()!
                .Contains("Fonts/Test.ttf"),"font assets picker");
            Set("Typography.FontFile","Fonts/Test.ttf");
            var embedded = doc.Object.Get<HudComponent>()!.Typography!;
            Require(embedded.FontData!.SequenceEqual(File.ReadAllBytes(file)) && embedded.FontFile=="Fonts/Test.ttf","embed font");
            Set("Typography.FontFamily","Arial");
            Require(doc.Object.Get<HudComponent>()!.Typography is { FontData:null, FontFile:null, FontFamily:"Arial" },
                "switch from embedded to system family");
            doc.History(false);
            string scenePath = Path.Combine(output,"font.cgs");
            doc.Save(scenePath,false);
            doc.Open(scenePath);
            Require(doc.Scene.Objects[tmp].Get<HudComponent>()!.Typography!.FontData!.SequenceEqual(embedded.FontData!),
                "font bytes round-trip without outside references");
        }
        Console.WriteLine("PASS TMP preset, classic labels, button captions, multiline, font picker, layout, effects and undo");
    }
}

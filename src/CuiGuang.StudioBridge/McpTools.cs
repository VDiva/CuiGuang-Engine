using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    // MCP and the inspector expose the same editable fields and reference labels.
    IEnumerable<InspectorProperty> McpFields(GameObject owner, Component component, ReferenceChoices references) =>
        properties.Describe(component, ProjectRoot, Asset, references, owner.Get<RectTransformComponent>() != null, owner);

    internal static string McpType(GameObject owner, Component component) =>
        component is ScriptComponent script ? script.ClassName : ComponentName(owner, component);

    internal object McpObject(int id)
    {
        var owner = Scene.Objects[id];
        var references = new ReferenceChoices(Scene);
        static float[] Xyz(Vector3 v) => [v.X, v.Y, v.Z];
        return new
        {
            id, name = owner.Name, parent = owner.Parent == null ? -1 : Scene.Objects.IndexOf(owner.Parent),
            enabled = owner.Enabled, layer = owner.Layer, source = owner.Source, meshes = owner.Meshes.Count,
            position = Xyz(owner.Position), rotation = Xyz(owner.Rotation), scale = Xyz(owner.Scale),
            components = owner.Components.Select((c, index) => new
            {
                index, type = McpType(owner, c),
                fields = McpFields(owner, c, references).ToArray()
            }).ToArray(),
            references = references.Options
        };
    }

    internal void ValidateMcpField(GameObject owner, Component component, string name, string value)
    {
        var references = new ReferenceChoices(Scene);
        var field = McpFields(owner, component, references).FirstOrDefault(f => f.name == name)
            ?? throw new InvalidDataException("请使用 object_get 列出的可编辑字段名。");
        // Native file references also accept existing runtime addresses and an empty value.
        // The same project and file checks as the inspector run before assignment.
        if (SceneAssetField.Describe(component, name) != null && !Path.IsPathRooted(value)) return;
        if (field.options != null && !field.options.Contains(value) ||
            field.type.StartsWith("asset:", StringComparison.Ordinal) && !references.Options[field.type].Contains(value))
            throw new InvalidDataException("请使用 object_get 列出的字段选项。");
    }
}

static partial class Program
{
    // Validate at the editor boundary too. A local pipe client need not be our stdio server.
    internal readonly record struct McpInput(JsonElement Data)
    {
        public void Only(params string[] names)
        {
            var remaining = names.ToHashSet(StringComparer.Ordinal);
            foreach (var field in Data.EnumerateObject())
                if (!remaining.Remove(field.Name)) throw new InvalidDataException($"未知或重复的参数 {field.Name}。");
        }

        public bool Has(string key) => Data.TryGetProperty(key, out _);

        public float Float(string key,float fallback,float min,float max)
        {
            if (!Data.TryGetProperty(key,out var value)) return fallback;
            if (value.ValueKind==JsonValueKind.Number && value.TryGetSingle(out var f) &&
                float.IsFinite(f) && f>=min && f<=max) return f;
            throw new InvalidDataException($"参数 {key} 需要在 {min} 到 {max} 之间。");
        }

        public Vector3 Vec(string key) => Data.TryGetProperty(key,out var value)
            ? Vec(value,key) : throw new InvalidDataException($"请提供参数 {key}。");

        public static Vector3 Vec(JsonElement value,string key)
        {
            if(value.ValueKind!=JsonValueKind.Array || value.GetArrayLength()!=3)
                throw new InvalidDataException($"参数 {key} 必须为 [x,y,z]。");
            var result=new Vector3();
            for(int i=0;i<3;i++)
            {
                if(value[i].ValueKind!=JsonValueKind.Number || !value[i].TryGetSingle(out float n) ||
                    !float.IsFinite(n) || Math.Abs(n)>1_000_000)
                    throw new InvalidDataException($"参数 {key} 每个坐标的绝对值不能超过一百万。");
                result[i]=n;
            }
            return result;
        }

        public string Text(string key, int max = 256)
        {
            if (Data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String &&
                value.GetString() is { } s && s.Length <= max && !string.IsNullOrWhiteSpace(s) && !s.Any(char.IsControl))
                return s;
            throw new InvalidDataException($"参数 {key} 必须为 1 至 {max} 个字符的有效文本。");
        }

        public int Number(string key)
        {
            if (Data.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n))
                return n;
            throw new InvalidDataException($"参数 {key} 必须为整数。");
        }

        public bool Flag(string key, bool fallback)
        {
            if (!Data.TryGetProperty(key, out var value)) return fallback;
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
            throw new InvalidDataException($"参数 {key} 必须为布尔值。");
        }

        public float[] Vector(string key, Vector3 fallback)
        {
            if (!Data.TryGetProperty(key, out var value)) return [fallback.X, fallback.Y, fallback.Z];
            var numbers = new float[3];
            if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() != 3)
                throw new InvalidDataException($"参数 {key} 必须为 [x,y,z]。");
            for (int i = 0; i < 3; i++)
                if (value[i].ValueKind != JsonValueKind.Number || !value[i].TryGetSingle(out numbers[i]) || !float.IsFinite(numbers[i]))
                    throw new InvalidDataException($"参数 {key} 必须仅包含有限数值。");
            return numbers;
        }

        public string Scalar()
        {
            if (Data.TryGetProperty("value", out var value) &&
                value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False &&
                value.ToString() is { Length: <= 16384 } text && !text.Contains('\0')) return text;
            throw new InvalidDataException("value 必须为文本、数字或布尔值，最长 16384 个字符。");
        }

        public (int Offset, int Limit, string Search) Page()
        {
            Only("offset", "limit", "search");
            int offset = Has("offset") ? Number("offset") : 0, limit = Has("limit") ? Number("limit") : 100;
            if (offset < 0 || limit is < 1 or > 200) throw new InvalidDataException("offset 必须非负，limit 必须为 1 至 200。");
            string search = Data.TryGetProperty("search", out var filter) ? filter.GetString() ??
                throw new InvalidDataException("请提供文本 search。") : "";
            return (offset, limit, search);
        }
    }

    sealed partial class Viewport
    {
        static readonly string[] McpShapes =
        [
            "empty", "cube", "sphere", "plane", "quad", "cylinder", "capsule", "water", "camera", "sun",
            "light", "spotLight", "particles", "audio", "video", "square", "circle", "triangle", "hexagon",
            "eventSystem", "canvas", "cameraCanvas", "worldCanvas", "panel", "tmpText", "image",
            "rawImage", "button", "slider", "scrollView", "toggle", "inputField",
            "horizontalLayoutGroup", "verticalLayoutGroup", "gridLayoutGroup"
        ];

        static readonly string[] McpComponents =
        [
            "NavLink", "SpriteRenderer", "Tilemap", "Rigidbody2D", "BoxCollider2D", "CircleCollider2D",
            "CylinderCollider", "ConvexHullCollider", "StaticMeshCollider", "CapsuleCollider", "CameraZone",
            "Rope", "ThirdPersonCamera", "BoxCollider", "SphereCollider", "Rigidbody", "Rotate", "Bob",
            "WaterFlow", "Climate", "MeshRenderer", "Camera", "DirectionalLight", "Light", "SpotLight",
            "AudioSource", "CharacterController", "FollowCamera", "Particles", "Pickup", "HUD", "LODGroup",
            "RectLight", "ReflectionProbe", "LightProbeVolume", "PostProcessVolume", "DecalProjector",
            "LayeredMaterial", "LocalFogVolume", "SkyAtmosphere", "LensFlare", "WindZone", "AirFlow",
            "FluidField", "FluidEmitter", "LiveFlowPreset", "LiveFlowBrush", "LiveFlowDrift",
            "CineCamera", "WeatherDirector", "MeshDistanceField",
            "Cloth",
            "Strand",
            "SuspendedMotion",
            "WaterFloat",
            "WaterReflection",
            "Radiance",
            "FoliagePatch", "SceneCapture", "CaptureDisplay", "Highlight", "LineRenderer",
            "TrailRenderer", "Billboard", "Light2D", "ShadowCaster2D", "SpriteMask",
            "PixelPerfectCamera", "SortingGroup2D", "TerrainRenderer",
            "Environment", "VideoPlayer", "RectTransform", "VisualLogic", "Timeline", "MaterialGraph",
            "Animator", "NavMeshAgent", "NetworkRoom", "NetworkTransform", "NetworkAnimator", "Text", "Canvas",
            .. Enum.GetNames<UiKind>(), .. Enum.GetNames<UiControllerKind>()
        ];

        object McpStatus(bool catalog = false)
        {
            int id = scene == null ? -1 : doc.Selected;
            int[] selection = id < 0 ? [] : [id];
            if (multi != null)
            {
                var selected = multi.ToHashSet();
                selection = doc.Scene.Objects.Select((node, i) => selected.Contains(node) ? i : -1).Where(i => i >= 0).ToArray();
            }
            return new
            {
                projectRoot = doc.ProjectRoot, projectFile = doc.ProjectFile, projectExplicit = doc.ExplicitProject,
                path = doc.FilePath, name = doc.Scene?.Name, count = doc.Scene?.Objects.Count ?? 0,
                id, selected = id, selection, dirty = doc.Dirty, canUndo = doc.CanUndo, canRedo = doc.CanRedo,
                playing = session != null, paused, game,
                shapes = catalog ? McpShapes : null, componentTypes = catalog ? McpComponents : null
            };
        }

        object McpScene(McpInput input)
        {
            var (offset, limit, search) = input.Page();
            var items = doc.Scene.Objects;
            var matches = items.Select((item, id) => (item, id))
                .Where(x => x.item.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
            var nodes = matches.Skip(offset).Take(limit).Select(x => new
            {
                x.id, name = x.item.Name, parent = x.item.Parent == null ? -1 : items.IndexOf(x.item.Parent),
                enabled = x.item.Enabled, layer = x.item.Layer,
                components = x.item.Components.Select(c => StudioDocument.McpType(x.item, c)).ToArray()
            }).ToArray();
            return new { session = McpStatus(), offset, total = matches.Length, nodes };
        }

        object McpAssets(McpInput input)
        {
            var (offset, limit, search) = input.Page();
            if (doc.ProjectRoot.Length == 0) throw new InvalidOperationException("请先打开项目。");
            var matches = ProjectDatabase.ReadAssetIndex(doc.ProjectRoot).Select(file => new
            {
                path = Path.GetRelativePath(doc.ProjectRoot, file.Path).Replace('\\', '/'),
                extension = file.Extension, size = file.Size
            }).Where(x => x.path.Contains(search, StringComparison.OrdinalIgnoreCase))
                .OrderBy(x => x.path, StringComparer.OrdinalIgnoreCase).ToArray();
            return new { offset, total = matches.Length, assets = matches.Skip(offset).Take(limit).ToArray() };
        }

        string McpAssetPath(string relative)
        {
            if (doc.ProjectRoot.Length == 0) throw new InvalidOperationException("请先打开项目。");
            relative = relative.Replace('\\', '/');
            if (!relative.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                relative.Split('/').Any(part => part.Length == 0 || part.StartsWith('.') || part.Contains(':')))
                throw new InvalidDataException("请使用 asset_list 列出的 Assets/ 项目相对路径。");
            string path = ProjectDatabase.Inside(Path.Combine(doc.ProjectRoot, "Assets"), Path.Combine(doc.ProjectRoot, relative));
            if (!File.Exists(path)) throw new FileNotFoundException("项目中找不到该资源。");
            return path;
        }

        // Invoked on the viewport thread. Only synthesize known editor messages, never
        // pass through caller-supplied op, file destinations, raw commands or code.
        public object Mcp(string tool, JsonElement args, double received)
        {
            if (args.ValueKind != JsonValueKind.Object) throw new InvalidDataException("arguments 必须为对象。");
            var a = new McpInput(args);
            if (tool == "session_info") { a.Only(); return McpStatus(true); }
            if (scene == null) throw new InvalidOperationException("请先打开场景。");
            void Run(object message) => Handle(JsonSerializer.SerializeToElement(message), received);
            int Id(string key = "id")
            {
                int i = a.Number(key);
                if ((uint)i < doc.Scene.Objects.Count || key == "parent" && i == -1) return i;
                throw new InvalidDataException($"对象编号 {key} 已失效，请重新调用 scene_get。");
            }
            int Parent() => a.Has("parent") ? Id("parent") : -1;
            int Slot(int id)
            {
                int index = a.Number("index");
                if ((uint)index >= doc.Scene.Objects[id].Components.Count)
                    throw new InvalidDataException("组件编号已失效，请重新调用 object_get。");
                return index;
            }

            switch (tool)
            {
                case "scene_get": return McpScene(a);
                case "object_get":
                    a.Only("id");
                    return doc.McpObject(a.Has("id") ? Id() : doc.Selected);
                case "asset_list": return McpAssets(a);
                case "viewport_capture": a.Only(); return McpCapture();
                case "rig2d_recognize": return McpPortrait(a, create: false);
                case "rig2d_get":
                case "rig2d_weights":
                case "rig2d_pose":
                case "rig2d_capture": return McpRig2D(tool, a);
            }
            if (transforming != null || placement != null || placementPointer != null || marquee != null)
                throw new InvalidOperationException("请先完成视口中的拖动操作。");
            if (session != null && tool != "play_control")
                throw new InvalidOperationException("请先停止游戏再编辑场景。");

            switch (tool)
            {
                case "rig2d_from_image": return McpPortrait(a, create: true);
                case "rig2d_create":
                case "rig2d_bind":
                case "rig2d_weight":
                case "rig2d_ik":
                case "rig2d_animate":
                case "rig2d_spine_import":
                case "rig2d_spine_export":
                case "rig2d_update": return McpRig2D(tool, a);
                case "model_create":
                case "model_open": return LaunchMcpModel(tool,a);
                case "object_select":
                    a.Only("id", "focus");
                    bool focus = a.Flag("focus", false);
                    PickSet([doc.Scene.Objects[Id()]], args);
                    dirty = auxDirty = true;
                    if (focus) Run(new { op = "focus" });
                    break;
                case "object_create":
                    a.Only("shape", "parent", "name");
                    string shape = a.Text("shape");
                    if (shape == "text") shape = "tmpText"; // Older MCP clients used the plain text preset.
                    if (!McpShapes.Contains(shape)) throw new InvalidDataException("请使用 session_info.shapes 中的类型。");
                    Run(new { op = "create", shape, parent = Parent(), initialName = a.Has("name") ? a.Text("name").Trim() : null });
                    break;
                case "object_rename":
                    a.Only("id", "name");
                    Run(new { op = "rename", id = Id(), name = a.Text("name") });
                    break;
                case "object_transform":
                    a.Only("id", "position", "rotation", "scale", "enabled");
                    if (!a.Has("position") && !a.Has("rotation") && !a.Has("scale") && !a.Has("enabled"))
                        throw new InvalidDataException("请至少提供一项变换或 enabled。");
                    int id = Id();
                    var owner = doc.Scene.Objects[id];
                    float[] values = [.. a.Vector("position", owner.Position), .. a.Vector("rotation", owner.Rotation), .. a.Vector("scale", owner.Scale)];
                    Run(new { op = "edit", id, values, enabled = a.Flag("enabled", owner.Enabled), record = true });
                    // Local scrubs already know their values. External edits also need
                    // to publish the new transform to Studio's inspector.
                    PickSet([owner], args);
                    Reply(doc.NodeUpdatedMessage([id]));
                    break;
                case "object_reparent":
                    a.Only("id", "parent");
                    Run(new { op = "reparent", id = Id(), parent = Id("parent") });
                    break;
                case "object_duplicate":
                case "object_delete":
                    a.Only("id");
                    Run(new { op = tool == "object_duplicate" ? "duplicate" : "delete", id = Id() });
                    break;
                case "component_add":
                    a.Only("id", "type");
                    var type = a.Text("type");
                    if (!McpComponents.Contains(type)) throw new InvalidDataException("请使用 session_info.componentTypes 中的类型。");
                    Run(new { op = "addComponent", id = Id(), type });
                    break;
                case "component_remove":
                    a.Only("id", "index");
                    int remove = Id();
                    Run(new { op = "removeComponent", id = remove, index = Slot(remove) });
                    break;
                case "component_set":
                    a.Only("id", "index", "name", "value");
                    int target = Id(), index = Slot(target);
                    var node = doc.Scene.Objects[target];
                    var component = node.Components[index];
                    string name = a.Text("name"), value = a.Scalar();
                    doc.ValidateMcpField(node, component, name, value);
                    Run(new { op = "property", id = target, index, name, value });
                    break;
                case "asset_apply":
                    string path = McpAssetPath(a.Text("path", 1024));
                    string op = Path.GetExtension(path).ToLowerInvariant() switch
                    {
                        ".prefab" => "instantiate", ".obj" or ".glb" or ".gltf" => "import",
                        ".cgmat" or ".cgmi" => "material", ".cgfx" => "effect", ".cg2d" => "stage2d", ".cs" => "attachScript",
                        ".cgvolume" or ".cgworld" or ".cgtimeline" or ".cgui" or ".cganim" or ".cgrig2d" or ".cgbp" or ".cgclip" or ".cgstate" or
                        ".cgbt" or ".cgbb" or ".cgdialogue" or ".cgquest" or ".cgskill" or ".cgtable" => "applyAsset",
                        _ => throw new InvalidDataException("此资源不能直接应用到场景。")
                    };
                    if (op is "instantiate" or "import")
                    {
                        a.Only("path", "parent");
                        Run(new { op, path, parent = Parent() });
                    }
                    else
                    {
                        a.Only("path", "id");
                        Run(new { op, path, id = Id() });
                    }
                    break;
                case "scene_save":
                    a.Only();
                    if (doc.FilePath.Length == 0) throw new InvalidOperationException("请先在 Studio 中为场景选择保存位置。");
                    Run(new { op = "save", path = doc.FilePath, overwrite = true });
                    break;
                case "history_undo":
                case "history_redo":
                    a.Only();
                    bool redo = tool == "history_redo";
                    if (redo ? !doc.CanRedo : !doc.CanUndo) throw new InvalidOperationException(redo ? "没有可重做的操作。" : "没有可撤销的操作。");
                    Run(new { op = redo ? "redo" : "undo" });
                    break;
                case "play_control":
                    a.Only("action");
                    string action = a.Text("action");
                    if (action is not ("play" or "pause" or "resume" or "step" or "stop"))
                        throw new InvalidDataException("未知的运行控制操作。");
                    if (session == null && action is "pause" or "resume" or "step") throw new InvalidOperationException("请先开始运行。");
                    if (action == "pause" && paused || action == "resume" && !paused || action == "stop" && session == null) break;
                    Run(new { op = action == "resume" ? "pause" : action });
                    break;
                case "script_diagnose": a.Only(); return Diagnose();
                default: throw new InvalidDataException("未知的 MCP 工具。");
            }
            return McpStatus();
        }
    }
}

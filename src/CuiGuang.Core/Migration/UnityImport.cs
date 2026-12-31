using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CuiGuang.Core;

public partial class GameObject
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public UnityOrigin? UnitySource { get; set; }
}

public sealed record UnityOrigin(string Guid, long FileId, string Tag, int Layer, string[] ComponentTypes)
{
    public long TransformId { get; init; }
}
public sealed record UnityScene(Scene Scene, IReadOnlyList<string> Notes, int SourceObjects);

/// <summary>Read Unity text serialization without loading assemblies or changing source metadata.
/// Each document has one local file ID. Only fields with a native representation are materialized.</summary>
public static partial class UnityImport
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    [GeneratedRegex(@"^--- !u!(\d+) &(-?\d+)(?: stripped)?\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Header();

    public static string ReadGuid(string meta)
    {
        if (!File.Exists(meta) || (File.GetAttributes(meta) & FileAttributes.ReparsePoint) != 0) return "";
        foreach (var line in File.ReadLines(meta).Take(8))
            if (line.StartsWith("guid: ", StringComparison.Ordinal) &&
                Guid.TryParseExact(line.AsSpan(6).Trim(), "N", out var id) && id != Guid.Empty) return id.ToString("N");
        return "";
    }

    public static Dictionary<string,string> Index(string assets)
    {
        var map = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System };
        foreach (var meta in Directory.EnumerateFiles(assets, "*.meta", options))
        {
            var source = meta[..^5];
            if (!File.Exists(source) || (File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0) continue;
            var guid = ReadGuid(meta);
            if (guid.Length > 0 && !map.TryAdd(guid, source)) map[guid] = "";
        }
        return map;
    }

    sealed class Entry(int type, long id)
    {
        public readonly int Type = type;
        public readonly long Id = id;
        public string Class = "";
        public readonly Dictionary<string,string> Data = new();
        public readonly List<string> Lines = [];
        public string Get(string key, string other = "") => Data.GetValueOrDefault(key, other);
        public string Part(string key, string field) => Value(Get(key), field);
        public long Ref(string key) => long.TryParse(Part(key,"fileID"), out var n) ? n : 0;
        public float Number(string key, float other = 0) => Float(Get(key), other);
        public bool Bool(string key, bool other = false) => Get(key, other ? "1" : "0") is "1" or "true";
        public Vector2 Pair(string key,Vector2 fallback = default) =>
            new(Float(Part(key,"x"),fallback.X),Float(Part(key,"y"),fallback.Y));
        public Vector3 Vec(string key, Vector3 fallback = default) => new(Float(Part(key,"x"),fallback.X),
            Float(Part(key,"y"),fallback.Y), Float(Part(key,"z"),fallback.Z));
        public Vector4 Color(string key) => new(Float(Part(key,"r"),1),Float(Part(key,"g"),1),
            Float(Part(key,"b"),1),Float(Part(key,"a"),1));
    }

    static string Value(string map, string field)
    {
        foreach (var part in map.Trim().Trim('{','}').Split(','))
        {
            int pos = part.IndexOf(':');
            if (pos >= 0 && part[..pos].Trim() == field) return part[(pos+1)..].Trim();
        }
        return "";
    }

    static float Float(string value, float fallback = 0) =>
        float.TryParse(value, NumberStyles.Float, Inv, out float n) && float.IsFinite(n) ? n : fallback;
    static string Text(string raw)
    {
        if (raw.Length > 1 && raw[0] == '"' && raw[^1] == '"')
        {
            try { return JsonSerializer.Deserialize<string>(raw) ?? ""; }
            catch (JsonException) { return raw[1..^1]; }
        }
        if (raw.Length > 1 && raw[0] == '\'' && raw[^1] == '\'') return raw[1..^1].Replace("''","'");
        return raw;
    }

    static List<Entry> Parse(string path)
    {
        if (new FileInfo(path).Length > 64 * 1024 * 1024)
            throw new InvalidDataException("单个 Unity 文本文件超过 64 MiB。");
        List<Entry> all = [];
        HashSet<long> ids = [];
        Entry? item = null;
        foreach (string line in File.ReadLines(path, new UTF8Encoding(false,true)))
        {
            if (line.Length == 0 || line[0] is '%' or '#') continue;
            if (line.StartsWith("---", StringComparison.Ordinal))
            {
                var m = Header().Match(line);
                if (!m.Success || !long.TryParse(m.Groups[2].Value, out long id) || !ids.Add(id) || id == 0)
                    throw new InvalidDataException("Unity 文档标头无效或 fileID 重复。");
                item = new Entry(int.Parse(m.Groups[1].Value, Inv), id);
                all.Add(item);
                if (all.Count > 120000) throw new InvalidDataException("Unity 文档数量过多。");
                continue;
            }
            if (item == null) throw new InvalidDataException("需要 Unity Force Text 格式的场景或预制体。");
            if (line[0] != ' ') { item.Class = line.TrimEnd(':'); continue; }
            if (item.Type is 21 or 23 or 1001) item.Lines.Add(line.Trim());
            if (item.Type==114) item.Lines.Add(line);
            if (item.Type == 114 && line.StartsWith("    m_FontSize:",StringComparison.Ordinal))
                item.Data["m_FontSize"]=line[(line.IndexOf(':')+1)..].Trim();
            if (line.Length < 4 || line[2] is ' ' or '-') continue;
            int colon = line.IndexOf(':');
            if (colon > 2) item.Data[line[2..colon]] = line[(colon+1)..].Trim();
        }
        if (all.Count == 0) throw new InvalidDataException("空 Unity 文件。");
        return all;
    }

    // Reflect Z between Unity's forward +Z and the renderer's forward -Z.
    static Vector3 Position(Vector3 v) => new(v.X, v.Y, -v.Z);
    static Vector3 Angles(Quaternion source, bool camera)
    {
        var rot = new Quaternion(-source.X,-source.Y,source.Z,source.W);
        if (rot.LengthSquared() < 1e-10f || !float.IsFinite(rot.LengthSquared())) return Vector3.Zero;
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rot));
        float cp = MathF.Sqrt(m.M31*m.M31 + m.M33*m.M33);
        float yaw = cp < 1e-6f ? 0 : MathF.Atan2(m.M31,m.M33);
        var right = new Vector3(MathF.Cos(yaw),0,-MathF.Sin(yaw));
        float roll = MathF.Atan2(-Vector3.Dot(new(m.M21,m.M22,m.M23),right),Vector3.Dot(new(m.M11,m.M12,m.M13),right));
        return new Vector3(MathF.Atan2(-m.M32,cp),camera ? -yaw : yaw,roll) / GameObject.Rad;
    }

    public static UnityScene Read(string path, IReadOnlyDictionary<string,string>? index = null)
    {
        path = Path.GetFullPath(path);
        if (Path.GetExtension(path).ToLowerInvariant() is not (".unity" or ".prefab")) throw new InvalidDataException("请选择 Unity 场景或预制体。");
        if (index == null)
            for (var dir = Directory.GetParent(path); dir?.Parent != null; dir = dir.Parent)
                if (dir.Name == "Assets" && Directory.Exists(Path.Combine(dir.Parent.FullName,"ProjectSettings")))
                { index = Index(dir.FullName); break; }
        return ConvertScene(path, index ?? new Dictionary<string,string>(), new(StringComparer.OrdinalIgnoreCase), new(), new());
    }

    static UnityScene ConvertScene(string path, IReadOnlyDictionary<string,string> index, HashSet<string> stack,
        Dictionary<string,GameObject> meshes, Dictionary<GameObject,Quaternion> rotations)
    {
        if (stack.Count > 12 || !stack.Add(path)) throw new InvalidDataException("嵌套预制体过深或存在循环。");
        var all = Parse(path);
        var scene = World.Create(false);
        scene.Name = Path.GetFileNameWithoutExtension(path);
        scene.Objects.RemoveAt(2);
        var notes = new List<string>();
        var fileGuid = ReadGuid(path + ".meta");
        var folder = Directory.GetParent(path);
        while (folder != null && !folder.Name.Equals("Assets",StringComparison.OrdinalIgnoreCase))
            folder = folder.Parent;
        var projectRoot = folder?.Parent?.FullName;
        string Relative(string? resolved)
        {
            if (projectRoot == null || string.IsNullOrWhiteSpace(resolved)) return "";
            string relative = Path.GetRelativePath(projectRoot,resolved).Replace('\\','/');
            return relative.StartsWith("Assets/",StringComparison.OrdinalIgnoreCase) ? relative : "";
        }
        string LocalVideo(string raw)
        {
            var name = Text(raw).Replace('\\','/');
            if (name.StartsWith("StreamingAssets/",StringComparison.OrdinalIgnoreCase)) name="Assets/"+name;
            return Relative(VideoPlayerComponent.ResolveFile(projectRoot,name));
        }
        bool prefab = path.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase);
        var owners = all.Where(d => d.Type == 1 && d.Data.ContainsKey("m_Name")).ToArray();
        var groups = all.Where(d => d.Type != 1).ToLookup(d => d.Ref("m_GameObject"));
        var byTransform = new Dictionary<long,GameObject>();
        var byObject = new Dictionary<long,GameObject>();
        var byComponent = new Dictionary<long,Component>();
        var references = new List<(ScriptComponent script,string field,long id)>();
        var canvasCameras = new List<(CanvasComponent canvas,long id)>();
        var widgets = new List<(Component widget,Entry data)>();
        var parents = new List<(GameObject node,long parent)>();
        bool camera = false, light = false;
        var main = owners.FirstOrDefault(o => o.Get("m_TagString") == "MainCamera" && groups[o.Id].Any(c => c.Type == 20));
        foreach (var owner in owners)
        {
            var group = groups[owner.Id];
            var t = group.SingleOrDefault(c => c.Type is 4 or 224) ?? throw new InvalidDataException("缺少 Transform " + owner.Id);
            var parent = t.Ref("m_Father");
            bool asCamera = !prefab && !camera && parent == 0 && (main == null || main == owner) && group.Any(c => c.Type == 20);
            bool asSun = !prefab && !light && !asCamera && parent == 0 && group.Any(c => c.Type == 108 && c.Get("m_Type") == "1");
            GameObject node;
            if (asCamera) { node = scene.Objects[0]; camera = true; }
            else if (asSun) { node = scene.Objects[1]; light = true; }
            else { node = new GameObject(""); scene.Objects.Add(node); }
            node.Name = Text(owner.Get("m_Name"));
            node.Enabled = owner.Bool("m_IsActive", true);
            node.Position = Position(t.Vec("m_LocalPosition"));
            node.Scale = t.Vec("m_LocalScale",Vector3.One);
            var rotation = new Quaternion(t.Vec("m_LocalRotation"),Float(t.Part("m_LocalRotation","w"),1));
            if (prefab) rotations[node] = rotation;
            node.Rotation = Angles(rotation, asCamera || asSun);
            node.UnitySource = new(fileGuid, owner.Id, Text(owner.Get("m_TagString")), (int)owner.Number("m_Layer"),
                group.Select(c => c.Class).ToArray()) { TransformId = t.Id };
            byTransform.Add(t.Id,node);
            byObject.Add(owner.Id,node);
            if (parent != 0) parents.Add((node,parent));
            foreach (var c in group)
            {
                string Resolve(string key) => index.GetValueOrDefault(c.Part(key,"guid"),"");
                bool enabled = c.Bool("m_Enabled",true);
                int before = node.Components.Count;
                switch (c.Type)
                {
                    case 4: case 81: case 222: break;
                    case 224:
                        node.Add(new RectTransformComponent
                        {
                            AnchorMin=c.Pair("m_AnchorMin",new(.5f)),AnchorMax=c.Pair("m_AnchorMax",new(.5f)),
                            Pivot=c.Pair("m_Pivot",new(.5f)), SizeDelta=c.Pair("m_SizeDelta",new(100)),
                            AnchoredPosition=c.Pair("m_AnchoredPosition")
                        });
                        break;
                    case 223:
                    {
                        var canvas = node.Add(new CanvasComponent
                        {
                            Enabled=enabled, RenderMode=(UnityEngine.RenderMode)Math.Clamp((int)c.Number("m_RenderMode"),0,2),
                            PixelPerfect=c.Bool("m_PixelPerfect"), OverrideSorting=c.Bool("m_OverrideSorting"),
                            SortingOrder=(int)c.Number("m_SortingOrder"), SortingLayerId=(int)c.Number("m_SortingLayerID"),
                            PlaneDistance=c.Number("m_PlaneDistance",100), TargetDisplay=(int)c.Number("m_TargetDisplay")
                        });
                        // Unity stores a zero local scale for screen canvases driven by its layout system.
                        if (canvas.RenderMode != UnityEngine.RenderMode.WorldSpace && node.Scale == Vector3.Zero)
                            node.Scale = Vector3.One;
                        if (c.Ref("m_Camera") != 0) canvasCameras.Add((canvas,c.Ref("m_Camera")));
                        var scaler = group.FirstOrDefault(o => o.Type == 114 && o.Data.ContainsKey("m_UiScaleMode") && o.Bool("m_Enabled",true));
                        if (scaler != null)
                        {
                            canvas.ScaleMode=(int)scaler.Number("m_UiScaleMode");
                            canvas.ScreenMatchMode=(int)scaler.Number("m_ScreenMatchMode");
                            canvas.ReferenceResolution=scaler.Pair("m_ReferenceResolution",new(800,600));
                            canvas.ReferencePixelsPerUnit=scaler.Number("m_ReferencePixelsPerUnit",100);
                            canvas.MatchWidthOrHeight=scaler.Number("m_MatchWidthOrHeight");
                            canvas.ScaleFactor=scaler.Number("m_ScaleFactor",1);
                        }
                        if (canvas.RenderMode == UnityEngine.RenderMode.WorldSpace)
                            notes.Add($"{node.Name} 保留世界空间布局字段，当前 HUD 以屏幕坐标显示。");
                        break;
                    }
                    case 20:
                        byObject[c.Id] = node;
                        if (!asCamera && t.Type != 224) notes.Add($"{node.Name} 作为普通节点保留，未切换主摄像机。");
                        break;
                    case 33: case 137:
                        var mesh = c.Ref("m_Mesh");
                        string source = Resolve("m_Mesh");
                        string shape = mesh switch { 10202=>"立方体",10206=>"圆柱体",10207=>"球体",10208=>"胶囊体",
                            10209=>"平面",10210=>"四边形",_=>"" };
                        if (source.Length != 0) shape = "";
                        else if (c.Part("m_Mesh","guid") is not ("" or "0000000000000000e000000000000000")) shape = "";
                        if (shape.Length == 0 && Path.GetExtension(source).ToLowerInvariant() is not (".obj" or ".glb" or ".gltf"))
                        { notes.Add($"{node.Name} 网格 {mesh} 未解析，已保留节点。"); break; }
                        string key = shape == "" ? source : shape;
                        if (!meshes.TryGetValue(key, out var prototype))
                            meshes[key] = prototype = shape.Length != 0 ? World.Primitive(shape) : ModelLoader.Load(source);
                        node.Meshes.AddRange(prototype.Meshes);
                        if (node.Source == "") node.Source = prototype.Source;
                        if (source != "") node.AssetId = c.Part("m_Mesh","guid");
                        break;
                    case 23:
                        var line = c.Lines.FirstOrDefault(l => l.StartsWith("- {fileID:") && l.Contains("guid:"));
                        if (line != null && index.TryGetValue(Value(line,"guid"),out var mat) && Path.GetExtension(mat) == ".mat")
                        {
                            var asset = Parse(mat).FirstOrDefault(x => x.Type == 21);
                            if (asset != null) foreach (string l in asset.Lines)
                            {
                                if (l.StartsWith("- _Color:") || l.StartsWith("- _BaseColor:"))
                                {
                                    asset.Data["tint"] = l[(l.IndexOf(':')+1)..].Trim();
                                    node.Tint = asset.Color("tint");
                                }
                                if (l.StartsWith("- _Metallic:")) node.Metallic = Float(l.Split(':')[1]);
                                if (l.StartsWith("- _Smoothness:")) node.Roughness = 1 - Float(l.Split(':')[1]);
                            }
                        }
                        if (!enabled) notes.Add($"{node.Name} 原 MeshRenderer 已禁用，请检查可见性。");
                        break;
                    case 54:
                        if (c.Bool("m_IsKinematic")) { notes.Add($"{node.Name} 运动学刚体按静态碰撞处理。"); break; }
                        node.Add(new RigidBodyComponent { Mass=Math.Max(.001f,c.Number("m_Mass",1)), Drag=c.Number("m_Drag"), Gravity=c.Bool("m_UseGravity",true) });
                        break;
                    case 65: case 135: case 136: case 143:
                        float d = c.Number("m_Radius",.5f)*2;
                        node.Add(new ColliderComponent { Enabled=enabled, Trigger=c.Bool("m_IsTrigger"), Center=Position(c.Vec("m_Center")),
                            Shape=c.Type == 135 ? CollisionShape.Sphere : CollisionShape.Box,
                            Size=c.Type == 65 ? c.Vec("m_Size",Vector3.One) : c.Type == 135 ? new(d) : new(d,c.Number("m_Height",2),d) });
                        if (c.Type == 143) { node.Add(new CharacterComponent { Enabled=enabled }); if (!group.Any(x => x.Type == 54)) node.Add(new RigidBodyComponent()); }
                        if (c.Type is 136 or 143) notes.Add($"{node.Name} 胶囊碰撞使用包围盒。");
                        break;
                    case 108:
                        if (asSun) { scene.SunIntensity=enabled?c.Number("m_Intensity",1):0; scene.Shadows=c.Get("m_Shadows") != "0"; }
                        else
                        {
                            var color=c.Color("m_Color");
                            LocalLightComponent point = c.Get("m_Type") == "0" ? new SpotLightComponent {OuterAngle=c.Number("m_SpotAngle",30)} : new PointLightComponent();
                            point.Intensity=c.Number("m_Intensity",1); point.Range=c.Number("m_Range",10);
                            point.Color=new(color.X,color.Y,color.Z); point.Enabled=enabled; node.Add(point);
                        }
                        break;
                    case 82: case 328:
                    {
                        // GUIDs are resolved in the source tree. Keep paths relative to the
                        // project so identically named clips in different folders stay distinct.
                        if (c.Type == 82)
                        {
                            string audio = Relative(Resolve("m_audioClip"));
                            if (audio == "") audio = Relative(Resolve("m_Resource"));
                            if (audio.Length == 0 && (c.Ref("m_audioClip") != 0 || c.Ref("m_Resource") != 0))
                                notes.Add($"{node.Name} 未找到本地音频。");
                            node.Add(new AudioSourceComponent { Enabled=enabled, File=audio,
                                Loop=c.Bool("Loop",c.Bool("m_Loop")), Volume=c.Bool("Mute") ? 0 : c.Number("m_Volume",1),
                                PlayOnStart=c.Bool("m_PlayOnAwake",true) });
                            break;
                        }
                        string video = Relative(Resolve("m_VideoClip"));
                        bool useUrl = c.Number("m_VideoSource",c.Number("m_Source")) == 1;
                        if (useUrl || (video == "" && c.Ref("m_VideoClip") == 0))
                            video = c.Get("m_Url",c.Get("m_URL"));
                        string local = LocalVideo(video);
                        if (local.Length == 0 && (c.Ref("m_VideoClip") != 0 || video.Length > 0))
                            notes.Add($"{node.Name} 未找到支持的本地视频，已保留空播放器。");
                        node.Add(new VideoPlayerComponent {
                            Enabled=enabled, File=local, PlayOnStart=c.Bool("m_PlayOnAwake",true),
                            Loop=c.Bool("m_Looping",c.Bool("m_IsLooping")), PlaybackRate=c.Number("m_PlaybackSpeed",1),
                            Volume=c.Number("m_Volume",1),
                            Mute=c.Get("m_AudioOutputMode") == "0" || c.Bool("m_Mute") ||
                                c.Get("m_DirectAudioMutes").StartsWith("01",StringComparison.Ordinal)
                        });
                        break;
                    }
                    case 198: node.Add(new ParticlesComponent { Enabled=enabled }); notes.Add($"{node.Name} 粒子效果使用默认参数。"); break;
                    case 225:
                        node.Add(new UiControllerComponent {Kind=UiControllerKind.CanvasGroup,Enabled=enabled,Alpha=c.Number("m_Alpha",1),
                            Interactable=c.Bool("m_Interactable",true),BlocksRaycasts=c.Bool("m_BlocksRaycasts",true)});
                        break;
                    case 114:
                        string script = Resolve("m_Script");
                        if (c.Data.ContainsKey("m_UiScaleMode") && group.Any(o=>o.Type==223)) break;
                        if (Path.GetFileName(script) == "FrameworkVideoPlayer.cs" && c.Data.ContainsKey("initialSource"))
                        {
                            var clip = LocalVideo(c.Get("initialSource"));
                            node.Add(new VideoPlayerComponent {
                                Enabled=enabled, File=clip, PlayOnStart=c.Bool("playOnAwake",true),
                                Loop=c.Bool("loop"), Volume=c.Number("volume",1),
                                PlaybackRate=c.Number("playbackRate",1), Mute=c.Bool("mute")
                            });
                            if (clip == "" && c.Get("initialSource").Length > 0)
                                notes.Add($"{node.Name} 已转换 FrameworkVideoPlayer。原视频不在项目内或不可用，请在 File 中选择项目内视频。");
                        }
                        else if (ImportWidget(c,Resolve,node.Name,notes) is {} widget)
                        {
                            widget.Enabled=enabled;
                            node.Add(widget);
                            widgets.Add((widget,c));
                        }
                        else if (c.Data.ContainsKey("m_Text") || c.Data.ContainsKey("m_text") && c.Data.ContainsKey("m_fontSize"))
                        {
                            var ink = c.Color(c.Data.ContainsKey("m_fontColor") ? "m_fontColor" : "m_Color");
                            int Byte(float value) => (int)MathF.Round(Math.Clamp(value,0,1)*255);
                            node.Add(new HudComponent
                            {
                                Enabled=enabled, Text=Text(c.Get("m_Text",c.Get("m_text"))),
                                FontSize=c.Number("m_FontSize",c.Number("m_fontSize",18)),
                                Color=$"#{Byte(ink.W):X2}{Byte(ink.X):X2}{Byte(ink.Y):X2}{Byte(ink.Z):X2}"
                            });
                        }
                        else if (script.EndsWith(".cs",StringComparison.OrdinalIgnoreCase))
                        {
                            var behaviour = node.Add(new ScriptComponent {ClassName=Path.GetFileNameWithoutExtension(script),Enabled=enabled});
                            foreach (var (name,raw) in c.Data.Where(pair => !pair.Key.StartsWith("m_") && pair.Value.Length > 0))
                            {
                                if (raw.StartsWith('{') && raw.Contains("fileID:"))
                                {
                                    if (Value(raw,"guid").Length == 0 && long.TryParse(Value(raw,"fileID"),out var linked))
                                        references.Add((behaviour,name,linked));
                                    else notes.Add($"{behaviour.ClassName}.{name} 引用了独立资源，请在项目内重新绑定。");
                                    continue;
                                }
                                if (raw.StartsWith("{x:")) behaviour.Fields[name] = ScriptLibrary.Serialize(c.Vec(name));
                                else if (double.TryParse(raw,NumberStyles.Float,Inv,out double n) && double.IsFinite(n)) behaviour.Fields[name]=raw;
                                else behaviour.Fields[name]=JsonSerializer.Serialize(Text(raw));
                            }
                            notes.Add($"{node.Name} 保留脚本 {behaviour.ClassName} 的绑定与简单字段，需要可编译的对应类型。");
                        }
                        else notes.Add($"{node.Name} 未解析脚本 {c.Part("m_Script","guid")}。");
                        break;
                    default: notes.Add($"{node.Name} 保留组件类型 {c.Class}，未转换运行逻辑。"); break;
                }
                if (node.Components.Count == before+1) byComponent[c.Id]=node.Components[before];
            }
        }
        var strippedByInstance = all.Where(d => d.Type is 1 or 4 or 224 && d.Ref("m_PrefabInstance") != 0)
            .ToLookup(d => d.Ref("m_PrefabInstance"));
        foreach (var instance in all.Where(d => d.Type == 1001))
        {
            if (!index.TryGetValue(instance.Part("m_SourcePrefab","guid"),out string? source) ||
                !source.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase))
            { notes.Add("无法定位预制体 " + instance.Part("m_SourcePrefab","guid")); continue; }
            var nested = ConvertScene(source,index,stack,meshes,rotations);
            var members = nested.Scene.Objects.Where(n => n.Source is not (World.Light or World.Camera)).ToArray();
            if (scene.Objects.Count + members.Length > 10000) throw new InvalidDataException("对象数量超过 10000。");
            var root = members.Single(n => n.Parent == null);
            root.PrefabId = instance.Part("m_SourcePrefab","guid");
            scene.Objects.AddRange(members);
            notes.AddRange(nested.Notes);
            var targets = new Dictionary<(string guid,long id),GameObject?>();
            foreach (var obj in members)
            {
                if (obj.UnitySource is not { } src) continue;
                string guid = src.Guid.Length == 0 ? root.PrefabId : src.Guid;
                foreach (long id in new[]{src.FileId,src.TransformId})
                    if (!targets.TryAdd((guid,id),obj)) targets[(guid,id)] = null;
            }
            GameObject? Find(string reference)
            {
                string guid = Value(reference,"guid");
                return long.TryParse(Value(reference,"fileID"),out long id)
                    ? targets.GetValueOrDefault((guid.Length == 0 ? root.PrefabId : guid,id)) : null;
            }
            foreach (var stripped in strippedByInstance[instance.Id])
                if (Find(stripped.Get("m_CorrespondingSourceObject")) is { } actual)
                    (stripped.Type==1 ? byObject : byTransform).TryAdd(stripped.Id,actual);
                else notes.Add($"无法匹配预制体子级 {stripped.Id}。");
            GameObject? target = null;
            string property = "";
            foreach (string line in instance.Lines)
            {
                int colon = line.IndexOf(':');
                if (colon < 0) continue;
                var raw = line[(colon+1)..].Trim();
                switch (line[..colon])
                {
                    case "m_TransformParent":
                        if (long.TryParse(Value(raw,"fileID"),out long parent) && parent != 0) parents.Add((root,parent));
                        break;
                    case "- target": target = Find(raw); property = ""; break;
                    case "propertyPath": property = raw; break;
                    case "value":
                        if (target == null || !ApplyOverride(target,property,Text(raw),rotations))
                            notes.Add($"{root.Name} 未转换预制体覆盖项 {property}。");
                        break;
                    case "m_AddedComponents" or "m_RemovedComponents" or "m_RemovedGameObjects" when raw != "[]":
                        notes.Add($"{root.Name} 未转换预制体更改 {line[..colon]}。");
                        break;
                }
            }
        }
        // Resolve in a second pass. File IDs are local to this Unity document,
        // including references to stripped nodes of separate prefab instances.
        string? UiRef(long id) => id==0?null:
            byObject.TryGetValue(id,out var o)?ScriptLibrary.Reference(o):
            byTransform.TryGetValue(id,out var t)?ScriptLibrary.Reference(t,true):
            byComponent.TryGetValue(id,out var c)?ScriptLibrary.Reference(c):null;
        foreach (var (widget,data) in widgets)
        {
            if (widget is UiControllerComponent ui) ui.FirstSelected=UiRef(data.Ref("m_FirstSelected"))?[3..];
            if (widget is HudComponent {Widget:{} view}) BindEvents(view,data,UiRef,notes);
        }
        foreach (var (canvas,id) in canvasCameras)
            if (byObject.TryGetValue(id,out var cam) && UiLayout.HasCamera(cam))
                canvas.CameraId=ScriptLibrary.Reference(cam)[3..];
            else notes.Add($"Canvas 引用的相机 {id} 无法解析。");
        foreach (var (script,field,id) in references)
        {
            if (id == 0) script.Fields[field]="null";
            else if (byObject.TryGetValue(id,out var obj)) script.Fields[field]=ScriptLibrary.Reference(obj);
            else if (byTransform.TryGetValue(id,out var pose)) script.Fields[field]=ScriptLibrary.Reference(pose,true);
            else if (byComponent.TryGetValue(id,out var component)) script.Fields[field]=ScriptLibrary.Reference(component);
            else
            {
                script.Fields[field]="null";
                notes.Add($"{script.ClassName}.{field} 引用的对象 {id} 无法解析。");
            }
        }
        if (scene.Objects.Count > 10000) throw new InvalidDataException("对象数量超过 10000。");
        foreach (var (node,parent) in parents)
        {
            if (!byTransform.TryGetValue(parent,out var linked)) { notes.Add($"{node.Name} 父级 {parent} 缺失，置于根级。"); continue; }
            node.Parent=linked;
        }
        var depths = new Dictionary<GameObject,int>();
        foreach (var obj in scene.Objects)
        {
            int depth = 0;
            for (var node=obj.Parent; node != null; node=node.Parent)
            {
                if (depths.TryGetValue(node,out int d)) { depth += d+1; break; }
                if (++depth > 256) break;
            }
            if (depth > 256) throw new InvalidDataException("Unity 层级包含循环或超过 256 层。");
            depths[obj]=depth;
        }
        stack.Remove(path);
        return new(scene,notes,owners.Length);
    }

    static bool ApplyOverride(GameObject obj, string path, string value, Dictionary<GameObject,Quaternion> rotations)
    {
        if (path == "m_Name") { obj.Name = value; return true; }
        if (path == "m_IsActive" && value is "0" or "1" or "true" or "false")
        { obj.Enabled = value is "1" or "true"; return true; }
        if (path == "m_TagString") { obj.UnitySource = obj.UnitySource! with { Tag = value }; return true; }
        if (path == "m_Layer" && int.TryParse(value,out int layer) && layer is >= 0 and < 32)
        { obj.UnitySource = obj.UnitySource! with { Layer = layer }; return true; }
        if (path.Length < 3 || path[^2] != '.' || !float.TryParse(value,NumberStyles.Float,Inv,out float f) || !float.IsFinite(f)) return false;
        int axis = "xyzw".IndexOf(path[^1]);
        if (axis < 0) return false;
        switch (path[..^2])
        {
            case "m_AnchorMin" or "m_AnchorMax" or "m_SizeDelta" or "m_AnchoredPosition" or "m_Pivot"
                when axis < 2 && obj.Get<RectTransformComponent>() is { } rect:
                Vector2 Replace(Vector2 pair) { pair[axis] = f; return pair; }
                switch (path[..^2])
                {
                    case "m_AnchorMin": rect.AnchorMin = Replace(rect.AnchorMin); break;
                    case "m_AnchorMax": rect.AnchorMax = Replace(rect.AnchorMax); break;
                    case "m_SizeDelta": rect.SizeDelta = Replace(rect.SizeDelta); break;
                    case "m_AnchoredPosition": rect.AnchoredPosition = Replace(rect.AnchoredPosition); break;
                    case "m_Pivot": rect.Pivot = Replace(rect.Pivot); break;
                }
                return true;
            case "m_LocalPosition" when axis < 3:
                var position = obj.Position;
                position[axis] = axis == 2 ? -f : f;
                obj.Position = position;
                return true;
            case "m_LocalScale" when axis < 3:
                var scale = obj.Scale;
                scale[axis] = f;
                obj.Scale = scale;
                return true;
            case "m_LocalRotation":
                // Preserve the unnormalized source components until all overrides have been applied.
                var q = rotations[obj];
                if (axis == 0) q.X = f;
                else if (axis == 1) q.Y = f;
                else if (axis == 2) q.Z = f;
                else q.W = f;
                rotations[obj] = q;
                obj.Rotation = Angles(q,false);
                return true;
            case "m_LocalEulerAnglesHint" when axis < 3: return true;
            default: return false;
        }
    }
}

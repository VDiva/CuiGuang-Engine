using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

internal readonly record struct BrushOptions(string Tool, float Radius = 2, float Strength = .4f, float Level = 0,
    int Density = 5, float Scale = 1, float Width = 3, float Speed = 3, float Height = 2.5f,
    float Depth = 2, float Yaw = 0, int Steps = 8, float Snap = 0)
{
    public static BrushOptions Read(JsonElement data, string mode)
    {
        float Number(string name, float fallback, float min, float max) =>
            data.TryGetProperty(name, out var n) && n.ValueKind == JsonValueKind.Number &&
            n.TryGetSingle(out float f) && float.IsFinite(f) ? Math.Clamp(f, min, max) : fallback;
        string? tool = data.TryGetProperty("tool", out var name) ? name.GetString() : null;
        tool ??= mode switch { "terrain" => "raise", "foliage" => "fir", "spline" => "road", _ => "wall" };
        bool valid = mode switch
        {
            "terrain" => tool is "raise" or "lower" or "smooth" or "level" or "turf" or "sand" or "stone" or "snow",
            "foliage" => tool is "fir" or "grass" or "erase",
            "spline" => tool is "road" or "river" or "fence" or "patrol",
            "blocks" => tool is "wall" or "stairs" or "room" or "cabin" or "erase",
            _ => false
        };
        if (!valid) throw new ArgumentException("请为当前编辑模式选择有效工具。");
        if (data.TryGetProperty("shift", out var shift) && shift.ValueKind == JsonValueKind.True)
            tool = mode is "foliage" or "blocks" ? "erase" : tool switch
            {
                "raise" => "lower", "lower" => "raise", _ => tool
            };
        return new(tool,Number("radius",2,.5f,9),Number("strength",.4f,.05f,1),Number("level",0,-32,32),
            (int)Number("density",5,1,32),Number("scale",1,.3f,2.5f),Number("width",3,.2f,14),
            Number("speed",3,tool == "patrol" ? 0 : -50,50),Number("height",2.5f,.2f,9),
            Number("depth",2,.1f,14),Number("yaw",0,-180,180),(int)Number("steps",8,2,24),Number("snap",0,0,48));
    }
    public WorldBlock Block(Vector2 at) => new(Enum.Parse<BlockKind>(Tool,true), at, new(Width,Height,Depth), Yaw, Steps);
}

// Only the editable plan is copied while dragging. Runtime geometry, scene history
// and world settings are touched once, after the entire gesture has been validated.
internal sealed partial class WorldBrush(StudioDocument doc)
{
    public string Mode { get; private set; } = "";
    public GameObject? Root { get; private set; }
    public WorldPlan Plan { get; private set; } = new();
    public WorldPlan Preview => stroke ?? Plan;
    public Vector2? Cursor { get; private set; }
    public BrushOptions Options { get; private set; }
    public IReadOnlyList<Vector2> Points => points;
    public int EditingLine { get; private set; } = -1;
    public Matrix4x4 Transform => Root?.World ?? Matrix4x4.CreateTranslation(newPosition);
    public Vector3 Center => Vector3.Transform(Plan.Point(Vector2.Zero), Transform);
    public bool Pressed { get; private set; }
    public string Message { get; private set; } = "";
    public IEnumerable<GameObject> Roots => doc.Scene.Objects.Where(IsRoot);
    public string Name => Root?.Name ?? "新建世界草图";
    public int Id => Root == null ? -1 : doc.Scene.Objects.IndexOf(Root);
    readonly List<Vector2> points = [];
    object? identity;
    WorldPlan? stroke;
    Vector3 newPosition;
    Scene? surface, blockSurface;
    readonly Dictionary<GameObject,int> blockParts = [];
    int pickedBlock = -1;
    Vector2? last;
    int moving = -1;
    Vector2? oldNode;
    Random random = new();
    bool refreshPreview = true;

    static bool IsRoot(GameObject o) => o.Components.Any(c => c is WorldKitComponent);
    static GameObject? Find(GameObject? item)
    {
        while (item != null && !IsRoot(item)) item = item.Parent;
        return item;
    }

    public bool Activate(string mode, int? id = null, bool create = false)
    {
        if (mode is not ("terrain" or "foliage" or "spline" or "blocks")) throw new ArgumentException("未知世界编辑模式。");
        GameObject? root;
        if (create) root = null;
        else if (id is >= 0)
        {
            root = (uint)id.Value < doc.Scene.Objects.Count ? Find(doc.Scene.Objects[id.Value]) : null;
            if (root == null) throw new InvalidOperationException("请选择现有世界草图或它的子对象。");
        }
        else root = Mode == "" ? Find(doc.Object) ?? Roots.FirstOrDefault() : Root;
        bool changed = Mode == "" || create || root != Root;
        Cancel(changed || Mode != mode);
        Mode = mode;
        if (changed)
        {
            identity = root == null ? null : doc.ViewId(root);
            BindPlan(root);
        }
        return changed;
    }

    public void Rebind()
    {
        Cancel(true);
        BindPlan(identity == null ? null : Roots.FirstOrDefault(o => doc.ViewId(o) == identity));
    }

    void BindPlan(GameObject? root)
    {
        Root = root;
        Plan = root?.Components.OfType<WorldKitComponent>().First().Plan ?? new WorldPlan();
        if (root == null)
        {
            // Do not superimpose a new draft on an existing one. Keep the first
            // draft a little above the common starter plane to avoid z-fighting.
            newPosition = doc.Scene.Objects.Any(o => o.Source == "平面") ? new(0,.025f,0) : default;
            var centers = Roots.Select(o => o.WorldPosition).ToArray();
            while (centers.Any(c => Math.Abs(c.X - newPosition.X) < 48 && Math.Abs(c.Z - newPosition.Z) < 48))
                newPosition.X += WorldPlan.Half * 2;
        }
        surface = null;
        blockSurface = null;
        blockParts.Clear();
        pickedBlock = -1;
        ResetPreview();
    }

    // Freeze the pick surface at press time. Raising the hill underneath a
    // stationary pointer must not push consecutive samples towards the camera.
    public Vector2? Pick(FlyCamera camera, float x, float y, float aspect, float snap, bool eraseBlock = false)
    {
        pickedBlock = -1;
        if (!(x is >= 0 and <= 1 && y is >= 0 and <= 1 && aspect > 0 && float.IsFinite(aspect))) return null;
        if (!Matrix4x4.Invert(Transform, out var inverse)) return null;
        if (surface == null)
        {
            surface = new Scene();
            var terrain = new GameObject("笔刷拾取面");
            terrain.Meshes.Add(WorldBuilder.Terrain(Plan));
            surface.Objects.Add(terrain);
        }
        var eye = camera.RayOrigin(x,y,aspect);
        var origin = Vector3.Transform(eye, inverse);
        var ray = camera.Ray(x,y,aspect);
        var localRay = Vector3.TransformNormal(ray, inverse);
        float range = localRay.Length() / Vector3.Dot(ray,camera.Forward);
        bool hitTerrain = World.TryPick(surface, origin, localRay, out var hit, camera.NearPlane*range, camera.FarPlane*range);
        if (eraseBlock && Root != null && Plan.Blocks.Count > 0)
        {
            // A tall wall or roof can cover quite a different piece of ground
            // in perspective. Prefer the visible part before testing footprints.
            if (blockSurface == null)
            {
                blockSurface = new Scene();
                var groups = doc.Scene.ChildrenOf(Root).Where(o => o.Source == "world.generated")
                    .Skip((Plan.IncludeTerrain ? 1 : 0) + (Plan.Plants.Count == 0 ? 0 : 1) + Plan.Lines.Count);
                int i = 0;
                foreach (var group in groups.Take(Plan.Blocks.Count))
                {
                    foreach (var node in doc.Scene.DescendantsOf(group).Where(o => o.Source == "world.generated" && o.Meshes.Count > 0))
                    {
                        blockSurface.Objects.Add(node);
                        blockParts[node] = i;
                    }
                    i++;
                }
            }
            float near = camera.NearPlane/Vector3.Dot(ray,camera.Forward);
            float far = hitTerrain ? Vector3.Distance(eye, Vector3.Transform(hit.Position, Transform))
                : camera.FarPlane/Vector3.Dot(ray,camera.Forward);
            if (World.TryPick(blockSurface,eye,ray,out var blockHit,near,far))
            {
                pickedBlock = blockParts[blockHit.Object];
                return Plan.Blocks[pickedBlock].At;
            }
        }
        if (!hitTerrain) return null;
        var p = new Vector2(hit.Position.X, hit.Position.Z);
        if (snap > 0) p = new(MathF.Round(p.X/snap)*snap, MathF.Round(p.Y/snap)*snap);
        return Vector2.Clamp(p, new(-WorldPlan.Half), new(WorldPlan.Half));
    }

    public void Cancel(bool clearLine)
    {
        if (moving >= 0)
        {
            if (oldNode is {} p) points[moving] = p;
            else points.RemoveAt(moving);
        }
        if (clearLine)
        {
            points.Clear();
            EditingLine = -1;
        }
        moving = -1;
        oldNode = Cursor = last = null;
        stroke = null;
        Pressed = false;
        Message = "";
        ResetPreview();
    }

    public void Back()
    {
        Cancel(false);
        if (points.Count > 0) points.RemoveAt(points.Count-1);
    }

    public bool EditLine(int id, bool delete = false)
    {
        if (Mode != "spline" || (uint)id >= Plan.Lines.Count)
            throw new InvalidOperationException("找不到这条路径，请重新选择。");
        if (delete)
        {
            var draft = Plan.Copy();
            draft.Lines.RemoveAt(id);
            Commit(draft);
            Cancel(true);
            return true;
        }
        Cancel(true);
        EditingLine = id;
        var line = Plan.Lines[id];
        points.AddRange(line.Nodes);
        Options = new(line.Kind.ToString().ToLowerInvariant(),Width:line.Width,Speed:line.Speed);
        return false;
    }

    public bool Finish(BrushOptions options)
    {
        if (Mode != "spline") return false;
        if (points.Count < 2 || WorldPlan.PathSamples([..points]).Length < 2)
            throw new InvalidOperationException("请先添加至少两个不同的控制点。");
        if (EditingLine < 0 && Plan.Lines.Count >= 64) throw new InvalidOperationException("每份草图最多包含 64 条样条。");
        var draft = Plan.Copy();
        var kind = Enum.Parse<LineKind>(options.Tool,true);
        var replacement = new WorldLine(kind,[..points],options.Width,options.Speed);
        if (EditingLine >= 0)
        {
            var old = Plan.Lines[EditingLine];
            if (kind == old.Kind)
            {
                if (kind == LineKind.Patrol) replacement = replacement with { Width=old.Width };
                if (kind is LineKind.Road or LineKind.Fence) replacement = replacement with { Speed=old.Speed };
                if (old.Width == replacement.Width && old.Speed == replacement.Speed && old.Nodes.SequenceEqual(points))
                {
                    Cancel(true);
                    return false;
                }
            }
            draft.Lines[EditingLine] = replacement;
        }
        else draft.Lines.Add(replacement);
        Commit(draft);
        Cancel(true);
        return true;
    }

    public bool Pointer(string phase, Vector2? hit, BrushOptions options, float knotRadius = .35f)
    {
        if (phase == "begin") Cancel(false);
        if (phase == "leave") { Cursor = last = null; return false; }
        Cursor = hit;
        if (!Pressed) Options = options;
        if (phase == "hover") return false;
        if (phase == "begin" && hit is {} point)
        {
            if (Root is { ActiveInHierarchy:false }) throw new InvalidOperationException("请先启用世界草图。");
            Pressed = true;
            if (Mode == "spline")
            {
                moving = points.FindIndex(p => Vector2.Distance(point,p) <= knotRadius);
                if (moving >= 0) oldNode = points[moving];
                else
                {
                    if (points.Count >= 96) throw new InvalidOperationException("每条样条最多包含 96 个控制点。");
                    moving = points.Count;
                    points.Add(point);
                }
            }
            else if (Mode is "terrain" or "foliage")
            {
                stroke = Plan.Copy();
                if (Mode == "terrain") stroke.IncludeTerrain = true;
                random = new(Plan.Seed ^ Plan.Plants.Count ^ point.GetHashCode());
            }
        }
        if (!Pressed)
        {
            if (phase == "begin") Message = "请在草图地表内开始绘制。";
            return false;
        }
        if (hit is {} p)
        {
            if (moving >= 0) points[moving] = p;
            else if (stroke != null) Paint(p);
        }
        else last = null;
        if (phase != "end") return false;
        Pressed = false;
        moving = -1;
        oldNode = last = null;
        if (Mode == "spline") return false;
        if (Mode == "blocks" && hit is {} center)
        {
            stroke = Plan.Copy();
            if (Options.Tool == "erase")
            {
                int i = BlockAt(center);
                if (i < 0) Message = "落点下没有白盒。";
                else stroke.Blocks.RemoveAt(i);
            }
            else
            {
                if (stroke.Blocks.Count >= 200) throw new InvalidOperationException("每份草图最多包含 200 个白盒。");
                stroke.Blocks.Add(Options.Block(center));
            }
        }
        if (stroke == null) return false;
        var draft = stroke;
        stroke = null;
        ResetPreview();
        bool changed = Mode switch
        {
            "terrain" => !Plan.IncludeTerrain || !draft.Heights.AsSpan().SequenceEqual(Plan.Heights) ||
                !draft.Layers.AsSpan().SequenceEqual(Plan.Layers),
            "foliage" => draft.Plants.Count != Plan.Plants.Count,
            _ => draft.Blocks.Count != Plan.Blocks.Count
        };
        if (changed) Commit(draft);
        else if (Mode == "foliage") Message = Plan.Plants.Count >= 2500 ? "植被数量已达到 2500 株上限。" : "当前笔刷范围内没有可增减的植被。";
        return changed;
    }

    int BlockAt(Vector2 point)
    {
        if (pickedBlock >= 0 && Plan.Blocks[pickedBlock].At == point) return pickedBlock;
        for (int i = Plan.Blocks.Count-1; i >= 0; --i)
        {
            var b = Plan.Blocks[i];
            Vector2 offset = Vector2.Transform(point-b.At, Matrix3x2.CreateRotation(b.Yaw*GameObject.Rad));
            if (Math.Abs(offset.X) <= b.Size.X*.5f+.16f && Math.Abs(offset.Y) <= b.Size.Z*.5f+.16f) return i;
        }
        return -1;
    }

    void Paint(Vector2 center)
    {
        float step = Math.Max(.12f, Options.Radius * (Mode == "terrain" ? .17f : .35f));
        if (last is not {} start) Dab(center);
        else
        {
            var delta = center - start;
            float length = delta.Length();
            if (length < step) return;
            var stride = delta * (step/length);
            int count = (int)(length/step);
            for (int i = 1; i <= count; i++) Dab(start + stride*i);
            center = start + stride*count;
        }
        last = center;
    }

    void Dab(Vector2 p)
    {
        if (Mode == "terrain")
        {
            stroke!.Brush(Enum.Parse<GroundTool>(Options.Tool,true), p, Options.Radius, Options.Strength, Options.Level);
            refreshPreview = true;
            return;
        }
        int count = stroke!.Plants.Count;
        if (Options.Tool == "erase") stroke.Plants.RemoveAll(q => Vector2.DistanceSquared(p,q.At) <= Options.Radius*Options.Radius);
        else stroke.Scatter(Enum.Parse<Foliage>(Options.Tool,true), p, Options.Radius, Options.Density, Options.Scale, random);
        if (count != stroke.Plants.Count) refreshPreview = true;
    }

    void Commit(WorldPlan draft)
    {
        var sky = Root == null ? null : doc.Scene.ChildrenOf(Root)
            .Where(o => o.Source == "world.climate").SelectMany(o => o.Components.OfType<ClimateComponent>()).FirstOrDefault();
        var bake = WorldBuilder.Prepare(doc.Scene, draft, sky, Root);
        doc.ApplyWorkspace(() =>
        {
            var target = bake();
            if (Root == null)
            {
                target.Position = newPosition;
                int n = Roots.Count();
                if (n > 1) target.Name += " " + n;
            }
            doc.Selected = doc.Scene.Objects.IndexOf(target);
        });
        identity = doc.ViewId(doc.Object);
    }
}

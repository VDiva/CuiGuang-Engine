using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

// Picking always uses the unmodified editor scene. The preview shares its existing
// objects, but adds a separate model or prefab tree which never runs user code.
internal sealed class AssetPlacement
{
    public Scene Original { get; }
    public Scene View { get; }
    public ProjectAsset? Asset { get; }
    public string? Shape { get; }
    public Modeling.ModelPart? Part { get; }
    internal PreparedModel? Prepared { get; }
    readonly Scene pickScene;
    public GameObject? Root { get; }
    public PrefabAsset? Prefab { get; }
    public ModelImportReport Report { get; }
    public GameObject? MaterialTarget { get; private set; }
    public int MaterialMesh { get; private set; } = -1;
    public GameObject[] Highlight { get; private set; } = [];

    readonly GameObject? marker;
    readonly Vector3 center;
    readonly float radius;
    Vector3 supportNormal;
    float support;

    public AssetPlacement(Scene scene, ProjectAsset? asset, Scene? visible = null, string? shape = null,
        string? projectRoot = null, Modeling.ModelPart? part = null, PreparedModel? prepared = null)
    {
        Original = scene;
        pickScene = visible ?? scene;
        Asset = asset;
        Shape = shape;
        Part = part;
        Prepared = prepared;
        if (asset?.Extension is ".cgmat" or ".cgmi" || part?.kind is "material" or "bone")
        {
            View = pickScene;
            return;
        }
        if (shape is "cube" or "sphere" or "capsule" or "cylinder" or "plane" or "quad" or "water"
            or "light" or "spotLight" or "sun" or "camera" or "particles" or "empty")
        {
            Root = SceneObjectFactory.Create(new Scene(), shape);
            Highlight = [Root];
        }
        else if (asset is { IsModel:true } or { Extension: ".fbx" or ".cgmodel" })
        {
            var report = prepared?.Report ?? default;
            Root = prepared?.Item ?? Modeling.ModelImports.Load(projectRoot, asset.Path, out report);
            if (prepared == null) part?.Prepare(projectRoot, asset.Path, Root);
            Report = report;
            Highlight = [Root];
        }
        else if (asset?.Extension == ".prefab")
        {
            Prefab = PrefabAsset.Load(asset);
            Root = Prefab.Root;
            Highlight = Prefab.Tree.Objects.ToArray();
        }
        else throw new InvalidDataException("请拖入模型、预制体、材质或材质实例。");

        Root.Position = Vector3.Zero;
        View = new Scene { Name = scene.Name, SunIntensity = scene.SunIntensity, Shadows = scene.Shadows };
        View.SetDocumentPath(scene.SourcePath);
        View.Objects.AddRange(pickScene.Objects);
        View.Objects.AddRange(Highlight);
        (center, radius) = View.BoundsOf(Root);
        // Empty and script-only prefabs still need a visible, temporary pivot.
        if (!Highlight.Any(o => o.ActiveInHierarchy && o.Meshes.Count > 0))
        {
            marker = World.Primitive("立方体");
            marker.Tint = new(1, .62f, .08f, 1);
            View.Objects.Add(marker);
            Highlight = [marker];
        }
    }

    public void Move(FlyCamera camera, float x, float y, float aspect, float step, bool plane2D)
    {
        if (!(x is >= 0 and <= 1 && y is >= 0 and <= 1 && aspect > 0 && float.IsFinite(aspect)
            && step >= 0 && float.IsFinite(step)))
            throw new InvalidDataException("无效的视口落点。");
        var origin = camera.RayOrigin(x, y, aspect);
        var ray = camera.Ray(x, y, aspect);
        float depth = Vector3.Dot(camera.Forward, ray);
        bool found = World.TryPick(pickScene, origin, ray, out var hit,
            camera.NearPlane / depth, camera.FarPlane / depth);
        if (Part?.kind == "clip" && Root != null)
        {
            MaterialTarget = found && hit.Object.Meshes.Count > 0 ? hit.Object : null;
            Root.Enabled = MaterialTarget == null;
            Highlight = MaterialTarget == null ? [Root] : [MaterialTarget];
            if (MaterialTarget != null) return;
        }
        if (Root == null)
        {
            var target = found && hit.Object.Meshes.Count != 0 ? hit.Object : null;
            MaterialMesh = target == null ? -1 : hit.MeshIndex;
            if (MaterialTarget != target)
            {
                MaterialTarget = target;
                Highlight = target == null ? [] : [target];
            }
            return;
        }

        var point = hit.Position;
        var normal = hit.Normal;
        if (!found)
        {
            var up = plane2D ? Vector3.UnitZ : Vector3.UnitY;
            float slope = Vector3.Dot(ray, up);
            float distance = slope == 0 ? -1 : -Vector3.Dot(origin, up) / slope;
            if (distance * depth > camera.NearPlane && distance * depth < camera.FarPlane)
            {
                point = origin + ray * distance;
                normal = slope < 0 ? up : -up;
            }
            else
            {
                // A ray above the horizon has no ground contact. Keep the object
                // on the pointer ray, far enough away to see the entire asset.
                float forward = Math.Clamp(MathF.Max(5, radius * 2.5f), camera.NearPlane, camera.FarPlane);
                point = origin + ray * (forward / depth);
                normal = Vector3.Zero;
            }
        }

        if (normal != Vector3.Zero && marker == null && normal != supportNormal)
        {
            // Actual transformed vertices seat rotated and off-centre children
            // correctly. Translation does not affect the cached support distance.
            float low = float.MaxValue;
            foreach (var node in Highlight)
            {
                if (!node.ActiveInHierarchy) continue;
                var transform = node.World;
                var axis = Vector3.TransformNormal(normal, Matrix4x4.Transpose(transform));
                float offset = Vector3.Dot(normal, transform.Translation - Root.Position);
                foreach (var mesh in node.Meshes)
                    foreach (ref readonly var vertex in mesh.Vertices.AsSpan())
                        low = MathF.Min(low, offset + Vector3.Dot(axis, vertex.Position));
            }
            support = low == float.MaxValue ? 0 : Vector3.Dot(center, normal) - low;
            supportNormal = normal;
        }

        var lift = Shape is "light" or "spotLight" or "camera" ? 1f : support;
        var position = Snap(point - center + normal * lift, normal, step);
        if (!float.IsFinite(position.LengthSquared())) throw new InvalidDataException("模型落点超出范围。");
        Root.Position = position;
        if (marker != null)
        {
            marker.Position = position;
            marker.Scale = new Vector3(.025f * (camera.Orthographic ? camera.OrthoHeight :
                MathF.Max(.1f, Vector3.Dot(position - origin, camera.Forward))));
        }
    }

    // Snap the two most tangential world axes, solving the third coordinate
    // on the original contact plane. Rounding all three would bury the model.
    internal static Vector3 Snap(Vector3 position, Vector3 normal, float step)
    {
        if (step <= 0) return position;
        var snapped = Vector3.Round(position / step, MidpointRounding.AwayFromZero) * step;
        if (normal == Vector3.Zero) return snapped;
        var n = Vector3.Abs(normal);
        int axis = n.Y >= n.X && n.Y >= n.Z ? 1 : n.X >= n.Z ? 0 : 2;
        snapped[axis] += Vector3.Dot(position - snapped, normal) / normal[axis];
        return snapped;
    }
}

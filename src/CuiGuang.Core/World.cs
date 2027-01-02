using System.Numerics;
using System.Runtime.InteropServices;

namespace CuiGuang.Core;

public static class World
{
    public const string Light = "light";
    public const string Camera = "camera";

    public static Scene Create(bool empty = false)
    {
        var scene = new Scene();
        scene.Objects.Insert(0, new GameObject("主摄像机") { Source = Camera, Position = new(0, 2.15f, 9) });
        scene.Objects.Insert(1, new GameObject("平行光") { Source = Light, Position = new(0, 4, 0), Rotation = new(4.67f, 4.57f, 0) });
        if (!empty) scene.Objects.Add(Primitive("平面"));
        return scene;
    }

    // Keep the original roles for older editor tools, while new projects expose
    // both components to scripts and the inspector from their very first frame.
    public static Scene CreateEditorScene(bool empty = false)
    {
        var scene = Create(empty);
        var camera = FindMainCamera(scene)!;
        var sun = FindPrimaryLight(scene)!;
        camera.Add(new CameraComponent());
        sun.Rotation = new(sun.Rotation.X,-sun.Rotation.Y,sun.Rotation.Z);
        sun.Add(new LightComponent());
        return scene;
    }

    public static bool IsCamera(GameObject obj) =>
        obj.Get<CameraComponent>() != null ||
        (obj.Source == Camera && obj.GetComponent<CameraComponent>() == null);

    public static bool IsLight(GameObject obj) =>
        obj.Get<LocalLightComponent>() != null || obj.Get<LightComponent>() != null ||
        (obj.Source == Light && obj.GetComponent<LightComponent>() == null);

    // A parented camera belongs to the scene that owns the root of its rig.
    // A persistent rig can supply a missing view without overriding a level's own.
    static SceneSession? ActiveScenes(Scene scene) =>
        PlaySession.Current is { Scenes: { } scenes } play && play.Scene == scene
            ? scenes : null;

    public static GameObject? FindMainCamera(Scene scene)
    {
        if (scene.CapturedView is { } view) return view.Camera;
        return FindCamera(scene, ActiveScenes(scene));
    }

    struct CameraChoice
    {
        GameObject? primary, secondary, legacy;
        float best, other;
        public GameObject? Fallback;
        public readonly GameObject? Active => primary ?? legacy ?? secondary;

        public void Consider(GameObject obj, CameraComponent? cam)
        {
            Fallback ??= obj;
            if (!obj.ActiveInHierarchy) return;
            if (cam is { Enabled: true })
            {
                if (cam.IsMain && (primary == null || cam.Depth >= best))
                { primary = obj; best = cam.Depth; }
                if (!cam.IsMain && (secondary == null || cam.Depth >= other))
                { secondary = obj; other = cam.Depth; }
            }
            else if (cam == null) legacy ??= obj;
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    static GameObject? FindCamera(Scene scene, SceneSession? scenes)
    {
        // Classify only camera candidates. A level without a camera used to
        // scan every component again looking for a persistent camera.
        CameraChoice level = default, persistent = default;
        foreach (var obj in CollectionsMarshal.AsSpan(scene.Objects))
        {
            CameraComponent? cam = null;
            foreach (var component in CollectionsMarshal.AsSpan(obj.Components))
                if (component is CameraComponent lens) { cam = lens; break; }
            if (cam == null && obj.Source != Camera) continue;
            var owner = scenes?.Owner(obj);
            if (scenes == null || owner == scenes.Active) level.Consider(obj, cam);
            else if (owner == scenes.Persistent) persistent.Consider(obj, cam);
        }
        return level.Active ?? persistent.Active ?? level.Fallback ?? persistent.Fallback;
    }

    public static GameObject? FindPrimaryLight(Scene scene)
    {
        if (scene.CapturedView is { } view) return view.Sun;
        var scenes = ActiveScenes(scene);
        return FindLight(scene, scenes?.Active) ?? (scenes == null ? null : FindLight(scene, scenes.Persistent));
    }

    static GameObject? FindLight(Scene scene, SceneSession.Loaded? owner)
    {
        GameObject? legacy = null;
        foreach (var obj in scene.Objects)
        {
            if (obj.Source != Light && obj.Components.Count == 0) continue;
            var light = obj.Components.Find(static component => component is LightComponent) as LightComponent;
            if (light == null && obj.Source != Light) continue;
            if (!obj.ActiveInHierarchy || (owner != null && owner.Host.Owner(obj) != owner)) continue;
            if (light is { Enabled: true, Kind: LightKind.Directional }) return obj;
            if (light == null) legacy ??= obj;
        }
        return legacy;
    }

    // Source-only rigs historically used positive yaw to pan towards +X.
    // Native components use the same quaternion convention as every other transform.
    internal static Quaternion ViewRotation(GameObject owner)
    {
        if (owner.Source == Camera && owner.Get<CameraComponent>() == null ||
            owner.Source == Light && owner.Get<LightComponent>() == null)
        {
            var r = owner.Rotation * GameObject.Rad;
            var local = Quaternion.CreateFromYawPitchRoll(-r.Y, r.X, r.Z);
            return owner.Parent is { } parent ? parent.WorldRotation * local : local;
        }
        return owner.WorldRotation;
    }

    internal static void AimCamera(GameObject camera, Vector3 worldDirection)
    {
        if (worldDirection.LengthSquared() <= 1e-10f) return;
        var d = camera.Parent is { } parent
            ? Vector3.Transform(worldDirection, Quaternion.Inverse(parent.WorldRotation)) : worldDirection;
        float yaw = MathF.Atan2(d.X, -d.Z);
        if (camera.Source != Camera || camera.Get<CameraComponent>() != null) yaw = -yaw;
        camera.Rotation = new(MathF.Atan2(d.Y, new Vector2(d.X, d.Z).Length()) / GameObject.Rad,
            yaw / GameObject.Rad, 0);
    }

    public static Vector3 Sun(GameObject light) =>
        Vector3.Normalize(Vector3.Transform(-Vector3.UnitZ, ViewRotation(light)));

    public static GameObject Primitive(string shape)
    {
        var result = new GameObject(shape) { Source = shape };
        List<Vertex> v = new();
        List<int> t = new();
        void Add(int a, int b, int c, int d) => t.AddRange([a, b, c, c, d, a]);
        if (shape == "水流")
        {
            foreach (var (x, z) in new[] { (-1,-1),(-1,1),(1,1),(1,-1) })
                v.Add(new(new(x * .5f, 0, z * .5f), Vector3.UnitY, Vector4.One, new((x+1)*.5f,(z+1)*.5f)));
            Add(0,1,2,3);
        }
        else if (shape is "圆柱体" or "胶囊体")
        {
            // A cylinder has two separate rim normals. The capsule hemispheres
            // join the straight section tangentially. Unit diameter, height 2.
            const int segments = 40;
            int previous = -1;
            void Ring(float height, float radius, float ny, float nr, bool join)
            {
                int start = v.Count;
                for (int i = 0; i <= segments; i++)
                {
                    var angle = i * MathF.Tau / segments;
                    Vector3 axis = new(MathF.Cos(angle), 0, MathF.Sin(angle));
                    v.Add(new(axis * radius + Vector3.UnitY * height, axis * nr + Vector3.UnitY * ny,
                        Vector4.One, new(i / (float)segments, .5f - height * .5f)));
                    if (!join || i == 0) continue;
                    int a = previous + i - 1, b = start + i - 1;
                    if (v[a].Position != v[a + 1].Position) t.AddRange([a, b, a + 1]);
                    if (v[b].Position != v[b + 1].Position) t.AddRange([a + 1, b, b + 1]);
                }
                previous = start;
            }
            if (shape == "圆柱体")
            {
                Ring(-1, 0, -1, 0, false);
                Ring(-1, .5f, -1, 0, true);
                Ring(-1, .5f, 0, 1, false);
                Ring(1, .5f, 0, 1, true);
                Ring(1, .5f, 1, 0, false);
                Ring(1, 0, 1, 0, true);
            }
            else
                foreach (int hemisphere in new[] { -1, 1 })
                    for (int k = 0; k <= 12; k++)
                    {
                        int step = hemisphere < 0 ? k - 12 : k;
                        float a = step * MathF.PI / 24;
                        float nr = Math.Abs(step) == 12 ? 0 : MathF.Cos(a);
                        Ring(.5f * (hemisphere + MathF.Sin(a)), nr * .5f, MathF.Sin(a), nr, previous >= 0);
                    }
        }
        else if (shape == "四边形")
        {
            foreach (var (x, y) in new[] { (-1,-1),(1,-1),(1,1),(-1,1) })
                v.Add(new(new(x * .5f, y * .5f, 0), Vector3.UnitZ, Vector4.One, new((x+1)*.5f,(1-y)*.5f)));
            Add(0,1,2,3);
        }
        else if (shape == "球体")
        {
            for (int i = 0; i <= 32; i++)
            {
                float a = i * MathF.PI / 32;
                for (int j = 0; j <= 48; j++)
                {
                    float b = j * MathF.Tau / 48;
                    var n = new Vector3(MathF.Sin(a) * MathF.Cos(b), MathF.Cos(a), MathF.Sin(a) * MathF.Sin(b));
                    v.Add(new Vertex(n * .5f, n, Vector4.One, new(j / 48f, i / 32f)));
                    int k = i * 49 + j;
                    if (i > 0 && j > 0) Add(k - 50, k - 49, k, k - 1);
                }
            }
        }
        else
        {
            bool plane = shape == "平面";
            foreach (var n in new[] { Vector3.UnitY, -Vector3.UnitY, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ })
            {
                var u = (n.Y == 0 ? Vector3.UnitY : Vector3.UnitZ);
                var w = Vector3.Cross(n, u);
                int k = v.Count;
                foreach (var (x, y) in new[] { (-1, -1), (1, -1), (1, 1), (-1, 1) })
                {
                    var p = plane ? (x * u + y * w) * 5 : (n + x * u + y * w) * .5f;
                    v.Add(new Vertex(p, n, Vector4.One, new((x + 1) / 2f, (y + 1) / 2f)));
                }
                Add(k, k + 1, k + 2, k + 3);
                if (plane) break;
            }
        }
        var material = shape == "水流" ? new Material("水面", .13f, Kind: (int)SurfaceModel.Water) : new Material("标准材质");
        result.Meshes.Add(new Mesh(v.ToArray(), t.ToArray(), material));
        return result;
    }

    public readonly record struct SurfaceHit(GameObject Object, Vector3 Position, Vector3 Normal, float Distance)
    {
        /// <summary>Mesh slot hit by the ray, or -1 for generated graphics.</summary>
        public int MeshIndex { get; init; } = -1;
    }

    // Cache local bounds for groups of consecutive triangles. Copies share the immutable
    // mesh and its index, even when a parent moves. Unused meshes can still be collected.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct PickBox(Vector3 Min, Vector3 Max, int Start, int End)
    {
        public bool Intersects(Vector3 p, Vector3 d, float near, float far)
        {
            for (int axis = 0; axis < 3; axis++)
            {
                if (d[axis] == 0)
                {
                    if (p[axis] < Min[axis] || p[axis] > Max[axis]) return false;
                    continue;
                }
                float a = (Min[axis] - p[axis]) / d[axis], b = (Max[axis] - p[axis]) / d[axis];
                near = MathF.Max(near, MathF.Min(a, b));
                far = MathF.Min(far, MathF.Max(a, b));
                if (near > far) return false;
            }
            return true;
        }
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Mesh, PickBox[]> pickBoxes = new();
    internal static PickBox[] MeshBounds(Mesh mesh) => pickBoxes.GetValue(mesh, IndexMesh);

    [StructLayout(LayoutKind.Sequential)]
    struct PickQuery
    {
        public Vector3 Origin, Direction;
        public float Near, Closest;
        public Matrix4x4 Inverse;
        public Vector3 Normal;
    }

    [DllImport(NativeEngine.Library, EntryPoint = "cg_pick_mesh", CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    static extern unsafe int PickMesh(Vertex* vertices, int vertexCount, int* indices, int indexCount,
        PickBox* boxes, int boxCount, PickQuery* query);

    // Return true for a completed scan, including misses. A failed scan leaves
    // the search distance untouched so the managed path can inspect the mesh.
    static unsafe bool TryNativePick(Mesh mesh, PickBox[] boxes, Vector3 p, Vector3 d, float near, float closest,
        in Matrix4x4 inverse, out PickQuery query)
    {
        query = new PickQuery { Origin = p, Direction = d, Near = near, Closest = closest, Inverse = inverse };
        if (sizeof(PickQuery) != 108 || sizeof(PickBox) != 32 || sizeof(Vertex) != 48) return false;
        fixed (Vertex* v = mesh.Vertices)
        fixed (int* i = mesh.Indices)
        fixed (PickBox* b = boxes)
        fixed (PickQuery* q = &query)
            return PickMesh(v, mesh.Vertices.Length, i, mesh.Indices.Length, b, boxes.Length, q) == 1;
    }

    static PickBox[] IndexMesh(Mesh mesh)
    {
        const int step = 48 * 3;
        int count = mesh.Indices.Length;
        var boxes = new PickBox[(count + step - 1) / step + 1];
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        for (int i = 1; i < boxes.Length; i++)
        {
            int start = (i - 1) * step, end = Math.Min(start + step, count);
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            for (int j = start; j < end; j++)
            {
                var point = mesh.Vertices[mesh.Indices[j]].Position;
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
            boxes[i] = new(min, max, start, end);
            lo = Vector3.Min(lo, min);
            hi = Vector3.Max(hi, max);
        }
        boxes[0] = new(lo, hi, 0, count);
        return boxes;
    }

    public static GameObject? Pick(Scene scene, Vector3 origin, Vector3 direction) =>
        TryPick(scene, origin, direction, out var hit) ? hit.Object : null;

    // Keep the transformed ray unnormalised, so distances remain comparable under
    // nonuniform scaling. The renderer draws both sides, so normals face the viewer.
    public static bool TryPick(Scene scene, Vector3 origin, Vector3 direction, out SurfaceHit hit,
        float near = 0, float far = float.PositiveInfinity)
    {
        hit = default;
        float length = direction.Length();
        if (!float.IsFinite(length) || length <= 0) return false;
        direction /= length;
        float closest = far;
        foreach (var obj in scene.Objects)
        {
            if (!obj.ActiveInHierarchy || obj.Meshes.Count == 0 && obj.Get<Graphic2DComponent>() == null ||
                !Matrix4x4.Invert(obj.World, out var inverse)) continue;
            var p = Vector3.Transform(origin, inverse);
            var d = Vector3.TransformNormal(direction, inverse);
            for (int m = 0; m < obj.Meshes.Count + obj.Components.Count; m++)
            {
                Mesh mesh;
                if (m < obj.Meshes.Count) mesh = obj.Meshes[m];
                else if (obj.Components[m - obj.Meshes.Count] is Graphic2DComponent { Enabled: true, Geometry: { } graphic })
                    mesh = graphic;
                else continue;
                var boxes = MeshBounds(mesh);
                if (!boxes[0].Intersects(p, d, near, closest)) continue;
                // A single 48-triangle block already passed the root test. Small
                // primitives stay local to avoid pinning three arrays per hit.
                if (boxes.Length > 2 && NativeEngine.Enabled &&
                    TryNativePick(mesh, boxes, p, d, near, closest, inverse, out var ray))
                {
                    if (ray.Closest < closest)
                    {
                        var n = Vector3.Normalize(ray.Normal);
                        if (Vector3.Dot(n, direction) > 0) n = -n;
                        closest = ray.Closest;
                        hit = new(obj, origin + direction * closest, n, closest)
                            { MeshIndex = m < obj.Meshes.Count ? m : -1 };
                    }
                    continue;
                }
                var idx = mesh.Indices;
                var v = mesh.Vertices;
                foreach (ref readonly var box in boxes.AsSpan(1))
                {
                    if (boxes.Length > 2 && !box.Intersects(p, d, near, closest)) continue;
                    for (int i = box.Start; i + 2 < box.End; i += 3)
                    {
                        var a = v[idx[i]].Position;
                        var e = v[idx[i + 1]].Position - a;
                        var f = v[idx[i + 2]].Position - a;
                        var h = Vector3.Cross(d, f);
                        float det = Vector3.Dot(e, h);
                        if (det == 0) continue;
                        float u = Vector3.Dot(p - a, h) / det;
                        if (u < 0 || u > 1) continue;
                        var q = Vector3.Cross(p - a, e);
                        float w = Vector3.Dot(d, q) / det;
                        if (w < 0 || u + w > 1) continue;
                        float dist = Vector3.Dot(f, q) / det;
                        if (!(dist > near && dist < closest)) continue;
                        var n = Vector3.TransformNormal(Vector3.Cross(e, f), Matrix4x4.Transpose(inverse));
                        if (n.LengthSquared() == 0) continue;
                        n = Vector3.Normalize(n);
                        if (Vector3.Dot(n, direction) > 0) n = -n;
                        hit = new(obj, origin + direction * dist, n, dist)
                            { MeshIndex = m < obj.Meshes.Count ? m : -1 };
                        closest = dist;
                    }
                }
            }
        }
        return closest < far;
    }
}

public sealed class FlyCamera
{
    public Vector3 Position = new(0, 2.15f, 9);
    public float Yaw, Pitch, Roll;
    public bool Orthographic;
    public float OrthoHeight = 8;
    public float NearPlane = .045f;
    public float FarPlane = 350;
    public const float Fov = 52 * GameObject.Rad;
    public float FieldOfView = Fov;
    public Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, Quaternion.CreateFromYawPitchRoll(-Yaw, Pitch, 0));
    // At exactly +/-90 degrees the world-up cross product is singular. The
    // yaw-derived basis also keeps top and bottom orthographic views stable.
    public Vector3 Right
    {
        get
        {
            var right = new Vector3(MathF.Cos(Yaw), 0, MathF.Sin(Yaw));
            return Roll == 0 ? right : right * MathF.Cos(Roll) + Vector3.Cross(right, Forward) * MathF.Sin(Roll);
        }
    }
    public Vector3 Up => Vector3.Cross(Right, Forward);
    public Matrix4x4 View => Matrix4x4.CreateLookAt(Position, Position + Forward, Up);
    public Matrix4x4 Projection(float aspect) => Orthographic
        ? Matrix4x4.CreateOrthographic(OrthoHeight * aspect, OrthoHeight, NearPlane, FarPlane)
        : Matrix4x4.CreatePerspectiveFieldOfView(FieldOfView, aspect, NearPlane, FarPlane);

    public void Look(float yaw, float pitch)
    {
        Yaw = yaw;
        Roll = 0;
        Pitch = Math.Clamp(pitch, -MathF.PI / 2, MathF.PI / 2);
    }

    /// <summary>Resolve the authored lens against the actual render surface, including optional pixel alignment.</summary>
    public void Match(GameObject camera, int width, int height)
    {
        Match(camera);
        camera.Get<PixelPerfectCameraComponent>()?.Apply(this,width,height);
    }

    public void Match(GameObject camera)
    {
        FieldOfView = Fov;
        NearPlane = .045f;
        FarPlane = 350;
        Orthographic = false;
        if (camera.Get<CameraComponent>() is { } cam)
        {
            FieldOfView = cam.FieldOfView * GameObject.Rad;
            NearPlane = cam.NearPlane;
            FarPlane = MathF.Max(cam.NearPlane + .1f, cam.FarPlane);
            Orthographic = cam.Orthographic;
            if (Orthographic) OrthoHeight = cam.OrthographicSize * 2;
        }
        else if (camera.Get<CameraProjectionComponent>() is { Enabled: true, Orthographic: true } lens)
        {
            Orthographic = true;
            OrthoHeight = lens.OrthographicSize * 2;
        }
        if(!Orthographic && camera.Get<CineCameraComponent>() is {} cine) FieldOfView=cine.VerticalAngle;
        Position = camera.WorldPosition;
        var orientation = World.ViewRotation(camera);
        var forward = Vector3.Transform(-Vector3.UnitZ, orientation);
        var right = Vector3.Transform(Vector3.UnitX, orientation);
        var horizontal = new Vector2(forward.X, forward.Z).Length();
        float yaw = horizontal < 1e-6f ? MathF.Atan2(right.Z, right.X) : MathF.Atan2(forward.X, -forward.Z);
        Look(yaw, MathF.Atan2(forward.Y, horizontal));
        Roll = MathF.Atan2(Vector3.Dot(right, Up), Vector3.Dot(right, Right));
    }

    /// <summary>Put a scene camera at this view, converting the world pose back into its parent's space.</summary>
    public void Align(GameObject camera)
    {
        var orientation = Quaternion.CreateFromYawPitchRoll(-Yaw, Pitch, Roll);
        camera.WorldPosition = Position;
        if (camera.Get<CameraComponent>() is { } component)
        {
            camera.WorldRotation = orientation;
            component.FieldOfView = FieldOfView / GameObject.Rad;
            component.NearPlane = NearPlane;
            component.FarPlane = FarPlane;
            component.Orthographic = Orthographic;
            if (Orthographic) component.OrthographicSize = OrthoHeight * .5f;
            return;
        }
        if (camera.Source == World.Camera)
        {
            var local = camera.Parent is { } parent
                ? Quaternion.Inverse(parent.WorldRotation) * orientation : orientation;
            var angles = GameObject.ToEulerDegrees(local);
            camera.Rotation = new(angles.X, -angles.Y, angles.Z);
        }
        else camera.WorldRotation = orientation;
        var lens = camera.Get<CameraProjectionComponent>();
        if (Orthographic)
        {
            lens ??= camera.Add(new CameraProjectionComponent());
            lens.OrthographicSize = OrthoHeight * .5f;
        }
        if (lens != null) lens.Orthographic = Orthographic;
    }

    Vector3 Offset(float x, float y, float aspect) => (2 * x - 1) * aspect * Right + (1 - 2 * y) * Up;
    public Vector3 RayOrigin(float x, float y, float aspect) => Orthographic
        ? Position + OrthoHeight * .5f * Offset(x, y, aspect) : Position;
    public Vector3 Ray(float x, float y, float aspect) => Orthographic
        ? Forward : Vector3.Normalize(Forward + MathF.Tan(FieldOfView / 2) * Offset(x, y, aspect));
}

using System.Numerics;
using System.Text.Json.Serialization;
using SharpGLTF.Schema2;

namespace CuiGuang.Core;

// Import coordinates follow the glTF scene root. The owner transform is applied by the renderer.
public sealed partial class AnimatorComponent : GameComponent
{
    byte[] data = [];
    string[]? clips;
    public byte[] Data
    {
        get => data;
        set { data = value ?? []; clips = null; root = null; bindings.Clear(); palettes.Clear(); }
    }
    public int Clip { get; set; }
    public int MovingClip { get; set; } = -1;
    public int JumpClip { get; set; } = -1;
    public bool Loop { get; set; } = true;
    public float Speed { get; set; } = 1;
    public float FadeSeconds { get; set; } = .16f;
    [JsonIgnore] public int State { get; private set; } = -1;
    internal int? NetworkClip;
    // Clip names must be available in the inspector before entering play mode.
    // Resolve once on demand instead of parsing every GLB while opening a scene.
    [JsonIgnore]
    public string[] Clips
    {
        get
        {
            if (clips != null) return clips;
            clips = [];
            if (Data.Length > 0)
                try { ReadClips(ModelRoot.ParseGLB(new ArraySegment<byte>(Data))); }
                catch (Exception ex) { Debug.Log("动画列表读取失败  ·  " + ex.Message); }
            return clips;
        }
    }
    sealed class Palette(Skin skin)
    {
        public readonly (Node Node, Matrix4x4 InverseBind)[] Bindings =
            Enumerable.Range(0, skin.JointsCount).Select(skin.GetJoint).ToArray();
        public readonly Matrix4x4[] Bones = new Matrix4x4[skin.JointsCount];
        public bool Changed;
    }
    sealed record Binding(Node Node, Mesh Original, Vector3[] Positions, Vector3[]? Normals,
        int[]? Joints, Vector4[]? Weights, Palette? Skin)
    {
        public Matrix4x4 Transform;
        public Mesh? Rendered;
        public Vertex[]? Deformed;
    }
    readonly Dictionary<Skin, Palette> palettes = [];
    readonly List<Binding> bindings = [];
    ModelRoot? root;
    float time, fade, previousTime, cachedTime, duration;
    int prior = -1, cachedState = -1;
    public override Component Clone() => new AnimatorComponent
    {
        Enabled = Enabled, Data = Data, Clip = Clip, MovingClip = MovingClip,
        JumpClip = JumpClip, Loop = Loop, Speed = Speed, FadeSeconds = FadeSeconds, clips = clips,
        Transitions = Transitions?.ToArray(), Markers = Markers?.ToArray()
    };

    public void Play(int index) { Clip = index; if (index == State) time = 0; }
    public void ReadClips(ModelRoot model) => clips = model.LogicalAnimations
        .Select((a, i) => $"{i}  {a.Name ?? "Clip"}  {a.Duration:0.##}s").ToArray();

    static int[]? ReadJoints(Accessor? accessor)
    {
        if (accessor == null) return null;
        var joints = accessor.AsVector4Array();
        var ids = new int[checked(joints.Count * 4)];
        for (int i = 0; i < joints.Count; i++)
        {
            var j = joints[i];
            for (int k = 0; k < 4; k++) ids[i * 4 + k] = (int)j[k];
        }
        return ids;
    }

    public override void Start(GameObject owner)
    {
        ResetController();
        bindings.Clear(); palettes.Clear(); State = prior = cachedState = -1; time = 0; root = null;
        if (Data.Length == 0) return;
        try
        {
            var model = ModelRoot.ParseGLB(new ArraySegment<byte>(Data));
            if (model.LogicalAnimations.Count == 0) return;
            ReadClips(model);
            foreach (var node in Node.Flatten(model.DefaultScene ?? model.LogicalScenes[0]))
            {
                if (node.Mesh == null || !Matrix4x4.Invert(node.WorldMatrix, out _)) continue;
                foreach (var prim in node.Mesh.Primitives)
                {
                    if (prim.GetVertexAccessor("POSITION") is not { } accessor || !prim.GetTriangleIndices().Any()) continue;
                    var mesh = owner.Meshes[bindings.Count];
                    if (mesh.Vertices.Length != accessor.Count) throw new InvalidDataException("网格与动画不匹配");
                    var joints = ReadJoints(prim.GetVertexAccessor("JOINTS_0"));
                    var weights = prim.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array().ToArray();
                    Palette? palette = null;
                    if (node.Skin is { } skin && joints != null && weights != null && !palettes.TryGetValue(skin, out palette))
                        palettes.Add(skin, palette = new Palette(skin));
                    bindings.Add(new(node, mesh, accessor.AsVector3Array().ToArray(),
                        prim.GetVertexAccessor("NORMAL")?.AsVector3Array().ToArray(), joints, weights, palette));
                }
            }
            root = model;
        }
        catch (Exception ex) { Debug.Log("动画读取失败  ·  " + ex.Message); }
    }

    public override void Update(GameObject owner, float dt)
    {
        if (root == null) return;
        int next = Clip;
        if (owner.Get<RigidBodyComponent>() is { } body)
        {
            if (JumpClip >= 0 && !body.Grounded && body.Gravity) next = JumpClip;
            else if (MovingClip >= 0 && new Vector2(body.Velocity.X, body.Velocity.Z).LengthSquared() > .01f) next = MovingClip;
        }
        next = Math.Clamp(NetworkClip ?? Evaluate(next), 0, root.LogicalAnimations.Count - 1);
        if (next != State)
        {
            prior = State; State = next; previousTime = time; time = fade = 0;
            // SharpGLTF derives duration by walking track samplers.
            duration = Math.Max(.001f, root.LogicalAnimations[State].Duration);
        }
        var clip = root.LogicalAnimations[State];
        if(seek is {} normalized){time=normalized*duration; seek=null;}
        float previous=time;
        time += Math.Clamp(Speed, -100, 100) * dt;
        QueueMarkers(owner,previous,time);
        time = Loop ? (time % duration + duration) % duration : Math.Clamp(time, 0, duration);
        fade += dt;
        bool fading = prior >= 0 && fade < FadeSeconds;
        if (!fading && cachedState == State && cachedTime == time)
        {
            int k = 0;
            while (k < bindings.Count && bindings[k].Rendered == owner.Meshes[k]) k++;
            if (k == bindings.Count) return;
        }
        cachedState = -1;
        Matrix4x4 Pose(Node node)
        {
            var pose = node.GetWorldMatrix(clip, time);
            if (fading)
            {
                var before = node.GetWorldMatrix(root.LogicalAnimations[prior], previousTime);
                float amount = fade / FadeSeconds;
                // Interpolate rotations on the unit sphere so a 180° turn doesn't collapse a limb.
                if (Matrix4x4.Decompose(before, out var s0, out var q0, out var p0) &&
                    Matrix4x4.Decompose(pose, out var s1, out var q1, out var p1))
                    pose = Matrix4x4.CreateScale(Vector3.Lerp(s0, s1, amount)) *
                        Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(q0, q1, amount)) *
                        Matrix4x4.CreateTranslation(Vector3.Lerp(p0, p1, amount));
                else pose = Matrix4x4.Lerp(before, pose, amount);
            }
            return pose;
        }
        // All primitives of a glTF skin use the same palette. Resolve it only
        // once per frame, even when the model has many material slots.
        foreach (var palette in palettes.Values)
        {
            palette.Changed = false;
            for (int i = 0; i < palette.Bones.Length; i++)
            {
                var (joint, inverseBind) = palette.Bindings[i];
                var nextBone = inverseBind * Pose(joint);
                if (nextBone == palette.Bones[i]) continue;
                palette.Bones[i] = nextBone;
                palette.Changed = true;
            }
        }
        for (int k = 0; k < bindings.Count; k++)
        {
            var b = bindings[k];
            var transform = Pose(b.Node);
            // A static track, paused animation or clamped clip can keep the
            // immutable mesh already in the renderer, avoiding a GPU upload.
            if (b.Rendered == owner.Meshes[k] && transform == b.Transform && b.Skin?.Changed != true) continue;
            b.Transform = transform;
            var bones = b.Skin?.Bones ?? [];
            var source = b.Original;
            // Keep a fresh mesh identity for picking and GPU invalidation while reusing the large vertex buffer.
            b.Rendered?.RetirePose();
            var vertices = b.Deformed ??= GC.AllocateUninitializedArray<Vertex>(source.VertexCount);
            Deform(b,transform,bones,vertices);
            // Older Mesh handles can reconstruct their exact pose from the small frozen palette.
            var frozenBones=bones.Length==0 ? bones : (Matrix4x4[])bones.Clone();
            b.Rendered = owner.Meshes[k] = new Mesh(vertices, source.Indices, source.Material)
            {
                Restore = () => Deform(b,transform,frozenBones,GC.AllocateUninitializedArray<Vertex>(source.VertexCount)),
                BaseColorBgra = source.BaseColorBgra, TextureWidth = source.TextureWidth, TextureHeight = source.TextureHeight
            };
        }
        if (!fading) { cachedState = State; cachedTime = time; }
    }

    static Vertex[] Deform(Binding b,Matrix4x4 transform,Matrix4x4[] bones,Vertex[] vertices)
    {
        var source=b.Original;
        if (!NativeSimulation.TrySkin(source.Vertices, b.Positions, b.Normals, b.Joints, b.Weights,
            transform, bones, vertices)) SkinManaged(b, transform, bones, vertices);
        if (b.Normals == null) ModelLoader.MakeNormals(vertices, source.Indices);
        return vertices;
    }

    static void SkinManaged(Binding b, Matrix4x4 transform, Matrix4x4[] bones, Vertex[] vertices)
    {
        var source = b.Original;
        for (int i = 0; i < vertices.Length; i++)
        {
            var m = transform;
            if (bones.Length > 0)
            {
                Matrix4x4 combined = default;
                float sum = 0;
                for (int j = 0; j < 4; j++)
                {
                    int id = b.Joints![4 * i + j];
                    float weight = b.Weights![i][j];
                    if ((uint)id >= bones.Length || weight <= 0) continue;
                    sum += weight; combined += bones[id] * weight;
                }
                if (sum > 0) m = combined * (1f / sum);
            }
            var v = source.Vertices[i];
            Vector3 normal = default;
            if (b.Normals != null)
            {
                // Inverse transpose of the linear part, without translation.
                var x = new Vector3(m.M11, m.M12, m.M13);
                var y = new Vector3(m.M21, m.M22, m.M23);
                var z = new Vector3(m.M31, m.M32, m.M33);
                var yz = Vector3.Cross(y, z);
                var n = b.Normals[i];
                normal = n.X * yz + n.Y * Vector3.Cross(z, x) + n.Z * Vector3.Cross(x, y);
                if (Vector3.Dot(x, yz) < 0) normal = -normal;
                normal = normal.LengthSquared() > 1e-16f ? Vector3.Normalize(normal) : v.Normal;
            }
            vertices[i] = v with { Position = Vector3.Transform(b.Positions[i], m), Normal = normal };
        }
    }
}

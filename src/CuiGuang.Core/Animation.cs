using System.Numerics;
using System.Text.Json.Serialization;
using SharpGLTF.Schema2;

namespace CuiGuang.Core;

/// <summary>Named attachment socket anchored to a skeleton bone with a local offset matrix.</summary>
public readonly record struct BoneSocket(string Name, string BoneName, Matrix4x4 LocalOffset)
{
    public BoneSocket(string name, string boneName) : this(name, boneName, Matrix4x4.Identity) { }
}

/// <summary>Single clip entry inside a 1D <see cref="BlendTree1D"/>.</summary>
public sealed record BlendTree1DNode(int Clip, float Threshold);

/// <summary>Phase-synchronized 1D animation blend tree driven by a parameter or explicit value.</summary>
public sealed class BlendTree1D
{
    public string Parameter { get; set; } = "";
    public float Value { get; set; }
    public bool SynchronizePhase { get; set; } = true;
    public BlendTree1DNode[] Nodes { get; set; } = [];

    internal BlendTree1D Clone() => new()
    {
        Parameter = Parameter, Value = Value, SynchronizePhase = SynchronizePhase,
        Nodes = Nodes?.ToArray() ?? []
    };

    public bool Evaluate(float parameter, out int clipA, out int clipB, out float weight)
    {
        clipA = clipB = -1;
        weight = 0f;
        if (Nodes == null || Nodes.Length == 0) return false;
        if (Nodes.Length == 1) { clipA = clipB = Nodes[0].Clip; return true; }

        // Nodes are expected sorted by threshold; handle unsorted arrays safely with a tiny scan.
        int lower = -1, upper = -1;
        float lowerT = float.NegativeInfinity, upperT = float.PositiveInfinity;
        int minIdx = 0, maxIdx = 0;
        for (int i = 0; i < Nodes.Length; i++)
        {
            float t = Nodes[i].Threshold;
            if (t < Nodes[minIdx].Threshold) minIdx = i;
            if (t > Nodes[maxIdx].Threshold) maxIdx = i;
            if (t <= parameter && t >= lowerT) { lowerT = t; lower = i; }
            if (t >= parameter && t <= upperT) { upperT = t; upper = i; }
        }
        if (lower < 0) { clipA = clipB = Nodes[minIdx].Clip; return true; }
        if (upper < 0) { clipA = clipB = Nodes[maxIdx].Clip; return true; }
        clipA = Nodes[lower].Clip;
        clipB = Nodes[upper].Clip;
        double span = (double)upperT - lowerT;
        weight = span > 0 ? (float)Math.Clamp(((double)parameter - lowerT) / span, 0, 1) : 0f;
        return true;
    }
}

/// <summary>Overlay animation layer blended onto a bone subtree or explicit bone mask.</summary>
public sealed class AnimationLayer
{
    public int Clip { get; set; }
    public float Weight { get; set; } = 1f;
    public float Speed { get; set; } = 1f;
    public bool Loop { get; set; } = true;
    public float Time { get; set; }
    public bool Enabled { get; set; } = true;
    /// <summary>Blend local bone transforms and preserve the parent pose at mask boundaries.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LocalSpace { get; set; }
    /// <summary>Optional root bone name; applies this layer to that bone and all descendants.</summary>
    public string? RootBoneMask { get; set; }
    /// <summary>Optional explicit set of bone names affected by this layer.</summary>
    public HashSet<string>? BoneMask { get; set; }

    internal AnimationLayer Clone()
    {
        var copy = (AnimationLayer)MemberwiseClone();
        if (BoneMask != null) copy.BoneMask = new(BoneMask, BoneMask.Comparer);
        return copy;
    }
}

/// <summary>Two-bone analytic inverse kinematics constraint evaluated in world space.</summary>
public sealed class TwoBoneIkTarget
{
    public string TipBone { get; set; } = "";
    public Vector3 TargetWorldPosition { get; set; }
    public Vector3 PoleWorldPosition { get; set; }
    public Quaternion? TipWorldRotation { get; set; }
    public float Weight { get; set; } = 1f;
    public bool Enabled { get; set; } = true;
    internal TwoBoneIkTarget Clone() => (TwoBoneIkTarget)MemberwiseClone();
}

// Bind-space attributes never change after import. A published pose references a frozen
// palette, shared by all primitives of one skin, never the animator's working matrices.
internal sealed record SkinPose(Mesh Source, SkinAttributes Attributes,
    Matrix4x4[] Bones, Matrix4x4 NodeTransform)
{
    public Vector3[] Positions => Attributes.Positions;
    public Vector3[] Normals => Attributes.Normals!;
    public int[]? Joints => Attributes.Joints;
    public Vector4[]? Weights => Attributes.Weights;
}

// Import coordinates follow the glTF scene root. The owner transform is applied by the renderer.
public sealed partial class AnimatorComponent : GameComponent
{
    byte[] data = [];
    string[]? clips;
    /// <summary>Shared GLB asset. Assign a new array to replace it, as clones share compiled tracks.</summary>
    public byte[] Data
    {
        get => data;
        set
        {
            if (directSource != null) MotionLibrary = null;
            directSource = null;
            sourceBytes = null;
            data = value ?? [];
            clips = null;
            root = null;
            ClearDynamics();
            bindings.Clear();
            palettes.Clear();
            primaryPalette = null;
            frameNodeWorld = scratch = [];
            mask = [];
        }
    }
    public int Clip { get; set; }
    public int MovingClip { get; set; } = -1;
    public int JumpClip { get; set; } = -1;
    public bool Loop { get; set; } = true;
    public float Speed { get; set; } = 1;
    public float FadeSeconds { get; set; } = .16f;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ExtractRootMotion { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ApplyRootMotionToOwner { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RootMotionBone { get; set; }

    [JsonIgnore] public int State { get; private set; } = -1;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BlendTree1D? BlendTree { get; set; }
    List<AnimationLayer> layers = [];
    List<TwoBoneIkTarget> ikTargets = [];
    [JsonInclude]
    public List<AnimationLayer> Layers { get => layers; private set => layers = value ?? []; }
    [JsonInclude]
    public List<TwoBoneIkTarget> IkTargets { get => ikTargets; private set => ikTargets = value ?? []; }
    [JsonInclude, JsonPropertyName("Sockets"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal BoneSocket[]? SerializedSockets
    {
        get => sockets.Count == 0 ? null : sockets.Values.ToArray();
        set
        {
            sockets.Clear();
            if (value != null) foreach (var socket in value) AttachSocket(socket);
        }
    }
    [JsonIgnore] public Vector3 RootMotionDeltaPosition { get; private set; }
    [JsonIgnore] public Quaternion RootMotionDeltaRotation { get; private set; } = Quaternion.Identity;
    [JsonIgnore] public IReadOnlyCollection<string> BoneNames => root == null ? Array.Empty<string>() : root.NodesByName.Keys;

    /// <summary>Current bone skinning matrix palette for GPU skinning consumers.</summary>
    [JsonIgnore] public ReadOnlyMemory<Matrix4x4> CurrentSkinMatrices =>
        primaryPalette != null ? primaryPalette.Bones.AsMemory() : ReadOnlyMemory<Matrix4x4>.Empty;

    /// <summary>Direct reference to the primary skinning matrix palette array, or null when rigid.</summary>
    [JsonIgnore] public Matrix4x4[]? SkinPalette => primaryPalette?.Bones;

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
                try { clips = Source.Labels.ToArray(); }
                catch (Exception ex) { Debug.Log("动画列表读取失败  ·  " + ex.Message); }
            return clips;
        }
    }

    sealed class Palette(SkinBinding skin)
    {
        public readonly (int Node, Matrix4x4 InverseBind)[] Bindings = skin.Joints;
        public readonly Matrix4x4[] Bones = new Matrix4x4[skin.Joints.Length];
        public Matrix4x4[]? FrozenSnapshot;
        public bool Changed;
    }

    sealed record Binding(int Node, Mesh Original, SkinAttributes Attributes, Palette? Skin)
    {
        public ShapeSet? Shapes;
        public float[]? LastWeights;
        public SkinAttributes? Morphed;
        public Matrix4x4 Transform;
        public Mesh? Rendered;
        // Double-buffered deformed vertex pools prevent background render reads from seeing half-written poses.
        public readonly Vertex[]?[] Buffers = new Vertex[2][];
        public readonly Mesh?[] SlotMeshes = new Mesh[2];
        public int NextSlot;
    }

    readonly Dictionary<SkinBinding, Palette> palettes = [];
    readonly List<Binding> bindings = [];
    Matrix4x4[] frameNodeWorld = [], scratch = [];
    bool[] mask = [];
    readonly Dictionary<string, BoneSocket> sockets = new(StringComparer.OrdinalIgnoreCase);
    Palette? primaryPalette;
    AnimationRig? root;
    // Only after Start. A live rig can move the owner and dispatch events.
    internal bool InertUpdate => Started && root == null;
    float time, fade, previousTime, cachedTime, duration, priorDuration;
    Matrix4x4[] outgoingScratch = [];
    int prior = -1, cachedState = -1;
    Matrix4x4 lastOwnerWorld = Matrix4x4.Identity;
    int? rootMotionNode;
    Matrix4x4 previousRootPose;
    bool hasPrevRootMotion;

    public override Component Clone()
    {
        var copy = new AnimatorComponent
        {
            Enabled = Enabled, Data = Data, MotionLibrary = MotionLibrary, directSource = directSource, sourceBytes = sourceBytes,
            Clip = Clip, MovingClip = MovingClip,
            FullRatePose = FullRatePose,
            JumpClip = JumpClip, Loop = Loop, Speed = Speed, FadeSeconds = FadeSeconds,
            ExtractRootMotion = ExtractRootMotion, ApplyRootMotionToOwner = ApplyRootMotionToOwner,
            RootMotionBone = RootMotionBone, clips = clips?.ToArray(), BlendTree = BlendTree?.Clone(),
            Transitions = Transitions?.Select(t => t?.Copy()!).ToArray(), Markers = Markers?.ToArray(),
            StateSettings = StateSettings?.ToDictionary(),
            Tracks = Tracks?.Copy(),
            StateBlends2D = StateBlends2D?.ToDictionary(x => x.Key, x => x.Value.Clone()),
            StateBlends = StateBlends?.ToDictionary(x => x.Key, x => x.Value.Clone())
        };
        foreach (var layer in Layers) if (layer != null) copy.Layers.Add(layer.Clone());
        foreach (var ik in IkTargets) if (ik != null) copy.IkTargets.Add(ik.Clone());
        foreach (var s in sockets.Values) copy.sockets[s.Name] = s;
        return copy;
    }

    public void Play(int index)
    {
        Clip = index;
        if (index != State) return;
        time = 0;
        restartWindows = true;
        StateProgress = 0;
        hasPrevRootMotion = false;
    }
    public void ReadClips(ModelRoot model) => clips = ClipLabels(model);

    public void AttachSocket(BoneSocket socket)
    {
        if (!string.IsNullOrWhiteSpace(socket.Name)) sockets[socket.Name] = socket;
    }

    public bool RemoveSocket(string socketName) => sockets.Remove(socketName);

    public bool TryGetBoneLocalMatrix(string boneName, out Matrix4x4 modelMatrix)
    {
        modelMatrix = Matrix4x4.Identity;
        if (root == null || string.IsNullOrEmpty(boneName) || !root.NodesByName.TryGetValue(boneName, out var node)) return false;
        modelMatrix = frameNodeWorld[node];
        return true;
    }

    public bool TryGetBoneWorldMatrix(string boneName, out Matrix4x4 world)
    {
        if (!TryGetBoneLocalMatrix(boneName, out var modelMatrix))
        {
            world = Matrix4x4.Identity;
            return false;
        }
        world = modelMatrix * lastOwnerWorld;
        return true;
    }

    public bool TryGetSocketWorldMatrix(string socketName, out Matrix4x4 world)
    {
        if (!sockets.TryGetValue(socketName, out var socket) ||
            !TryGetBoneWorldMatrix(socket.BoneName, out var boneWorld))
        {
            world = Matrix4x4.Identity;
            return false;
        }
        world = socket.LocalOffset * boneWorld;
        return true;
    }

    public bool TryGetSkinPalette(int meshIndex, out ReadOnlyMemory<Matrix4x4> palette)
    {
        if ((uint)meshIndex < (uint)bindings.Count && bindings[meshIndex].Skin is { } skin)
        {
            palette = skin.Bones.AsMemory();
            return true;
        }
        palette = ReadOnlyMemory<Matrix4x4>.Empty;
        return false;
    }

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
        ClearActions();
        shapeOverrides=null;
        poseElapsed=0;
        animationOwner = owner;
        ResetController();
        bindings.Clear(); palettes.Clear(); primaryPalette = null;

        State = prior = cachedState = -1;
        time = fade = previousTime = priorDuration = 0;
        activePlan.Reserve(0);
        previousPlan.Reserve(0);
        StateProgress = 0;
        LastTransition = -1;
        outgoingScratch = [];
        root = null;
        rootMotionNode = null;
        ClearDynamics();
        hasPrevRootMotion = false;
        RootMotionDeltaPosition = Vector3.Zero;
        RootMotionDeltaRotation = Quaternion.Identity;
        lastOwnerWorld = owner.World;
        if (Data.Length == 0) return;
        try
        {
            if (directSource == null && MotionLibrary is { } library)
                UseMotionLibrary(library,CuiGuang.Runtime.Resources.Load<byte[]>(library.Asset) ??
                    throw new InvalidDataException("找不到引用的动作资源。"));
            var source = Source;
            clips = source.Labels.ToArray();
            if (clips.Length == 0) return;
            var rig = source.Rig.Value;
            frameNodeWorld = rig.BindWorld.ToArray();
            scratch = new Matrix4x4[frameNodeWorld.Length];
            mask = new bool[frameNodeWorld.Length];
            foreach (var prim in rig.Primitives)
            {
                var mesh = owner.Meshes[bindings.Count];
                // Restarting a live animator must not materialize an earlier pose.
                mesh = mesh.Pose?.Source ?? mesh;
                if (mesh.VertexCount != prim.Attributes.Positions.Length)
                    throw new InvalidDataException("网格与动画不匹配");
                Palette? palette = null;
                if (prim.Skin is { } skin && !palettes.TryGetValue(skin, out palette))
                {
                    palettes.Add(skin, palette = new Palette(skin));
                    primaryPalette ??= palette;
                }
                bindings.Add(new(prim.Node, mesh, prim.Attributes, palette){Shapes=prim.Shapes});
            }
            string? motionName=Tracks?.Dynamics?.MotionBone is {Length:>0} configured ? configured : RootMotionBone;
            if (!string.IsNullOrEmpty(motionName) && rig.NodesByName.TryGetValue(motionName, out var rm))
                rootMotionNode = rm;
            else if (primaryPalette is { Bindings.Length: > 0 })
                rootMotionNode = primaryPalette.Bindings[0].Node;
            else if (frameNodeWorld.Length > 0)
                rootMotionNode = 0;
            root = rig;
            BindMotionLibrary();
        }
        catch (Exception ex) { Debug.Log("动画读取失败  ·  " + ex.Message); }
    }

    static Matrix4x4 BlendMatrix(Matrix4x4 a, Matrix4x4 b, float weight)
    {
        if (weight <= 0f) return a;
        if (weight >= 1f) return b;
        // Interpolate rotations on the unit sphere so a 180° turn doesn't collapse a limb.
        if (Matrix4x4.Decompose(a, out var s0, out var q0, out var p0) &&
            Matrix4x4.Decompose(b, out var s1, out var q1, out var p1))
            return Matrix4x4.CreateScale(Vector3.Lerp(s0, s1, weight)) *
                Matrix4x4.CreateFromQuaternion(Quaternion.Slerp(q0, q1, weight)) *
                Matrix4x4.CreateTranslation(Vector3.Lerp(p0, p1, weight));
        return Matrix4x4.Lerp(a, b, weight);
    }

    public override void Update(GameObject owner, float dt)
    {
        if (root == null) return;
        lastOwnerWorld = owner.World;

        bool hasActiveLayers = PlayingMontage;
        for (int i = 0; i < Layers.Count; i++)
            if (Layers[i] is { Enabled: true, Weight: > 1e-4f }) { hasActiveLayers = true; break; }
        bool hasActiveIk = Tracks?.Pins.Count > 0 || Tracks?.Dynamics!=null || borrowed!=null || MotionLibrary?.Feet!=null;
        for (int i = 0; i < IkTargets.Count; i++)
            if (IkTargets[i] is { Enabled: true, Weight: > 1e-4f }) { hasActiveIk = true; break; }

        int next = Clip;
        if (owner.Get<RigidBodyComponent>() is { } body)
        {
            if (JumpClip >= 0 && !body.Grounded && body.Gravity) next = JumpClip;
            else if (MovingClip >= 0 && new Vector2(body.Velocity.X, body.Velocity.Z).LengthSquared() > .01f) next = MovingClip;
        }
        next = Math.Clamp(NetworkClip ?? Evaluate(next), 0, root.Clips.Length - 1);
        if (next != State)
        {
            float startPhase = TransitionPhase(next, float.NaN);
            // A synchronized contact has already been traversed in the source
            // clip. Do not fire an identical point marker again on entry.
            if (float.IsFinite(startPhase) && !seek.HasValue) markerState=next;
            if (!float.IsFinite(startPhase)) startPhase = StateSettings?.GetValueOrDefault(next) is { Speed: < 0 } ? 1 : 0;
            restartWindows = true;
            prior = State;
            (previousPlan, activePlan) = (activePlan, previousPlan);
            priorSpeed = Math.Clamp(PlaybackSpeed, -100f, 100f);
            priorLoop = PlaybackLoop;
            StateProgress = 0;
            priorDuration = duration > 0f ? duration : (prior >= 0 ? root.Clips[prior].Duration : 1f);
            State = next;
            previousTime = time;
            time = fade = 0;
            duration = root.Clips[State].Duration;
            time = startPhase * duration;
            hasPrevRootMotion = false;
        }

        float clampedSpeed = Math.Clamp(PlaybackSpeed, -100f, 100f);
        bool loop = PlaybackLoop;
        bool seeking=seek.HasValue;
        if (seek is { } normalized)
        {
            time = normalized * duration;
            StateProgress = clampedSpeed < 0 ? 1 - normalized : normalized;
            seek = null;
            hasPrevRootMotion = false;
        }
        ResolveBlend(State);
        bool useBlendTree = activePlan.Count > 0;
        // Keep event times and seeks in the state's reference clip, while the
        // speed of a synchronized cycle follows the weighted sample durations.
        float previous = time;
        float advance = clampedSpeed * dt * (activePlan.Period > 0 ? duration / activePlan.Period : 1);
        time += advance;
        // Track travel across loop boundaries so an exit at 100% cannot be skipped.
        StateProgress = Math.Min(1, StateProgress + Math.Abs(advance) / duration);
        bool enteringClip = markerState != State;
        QueueMarkers(owner, previous, time);
        EmitClipEvents(root.Clips[State].Events, previous, time, loop, enteringClip);
        StateWindows(previous, time, loop);
        int rootCycles = loop ? (int)MathF.Floor(time / duration) : 0;
        float rootStartPhase = previous / duration;
        time = loop ? (time % duration + duration) % duration : Math.Clamp(time, 0, duration);
        fade += dt;
        bool fading = prior >= 0 && fade < FadeSeconds;

        // Advance outgoing clip time during crossfade so both clips stay live instead of freezing.
        if (fading)
        {
            previousTime += priorSpeed * dt * (previousPlan.Period > 0 ? priorDuration / previousPlan.Period : 1);
            previousTime = priorLoop
                ? (previousTime % priorDuration + priorDuration) % priorDuration
                : Math.Clamp(previousTime, 0f, priorDuration);
        }

        if (HoldDistantPose(dt,seeking || fading || useBlendTree || hasActiveLayers || hasActiveIk || ExtractRootMotion || !loop && (time<=0 || time>=duration)))return;
        if (!fading && !useBlendTree && !hasActiveLayers && !hasActiveIk && !ExtractRootMotion &&
            cachedState == State && cachedTime == time)
        {
            int k = 0;
            while (k < bindings.Count && bindings[k].Rendered == owner.Meshes[k]) k++;
            if (k == bindings.Count) return;
        }
        cachedState = -1;

        SampleState(State, time, duration, activePlan, loop, frameNodeWorld, scratch);
        if (borrowed!=null) SampleMotionLibrary(State,time/duration,frameNodeWorld);
        if (fading)
        {
            if (!previousPlan.Local && previousPlan.Count > 1 && outgoingScratch.Length != scratch.Length)
                outgoingScratch = new Matrix4x4[scratch.Length];
            SampleState(prior, previousTime, priorDuration, previousPlan, priorLoop, scratch, outgoingScratch);
            if (borrowed!=null) SampleMotionLibrary(prior,previousTime/priorDuration,scratch);
            for (int i = 0; i < frameNodeWorld.Length; i++)
                frameNodeWorld[i] = BlendMatrix(scratch[i], frameNodeWorld[i], fade / FadeSeconds);
        }

        // Apply masked overlay layers.
        if (hasActiveLayers)
        {
            foreach (var layer in Layers) ApplyAnimationLayer(layer,dt);
            ApplyMontages(dt);
        }

        // Extract optional root motion delta before IK/skinning.
        RootMotionDeltaPosition = Vector3.Zero;
        RootMotionDeltaRotation = Quaternion.Identity;
        var motionMode=Tracks?.Dynamics?.Motion ?? RigMotion.Inherit;
        if ((motionMode is RigMotion.Apply or RigMotion.Extract || motionMode==RigMotion.Inherit && ExtractRootMotion)
            && rootMotionNode is { } motion)
        {
            Matrix4x4 Sample(float phase)
            {
                if (!activePlan.Local && activePlan.Count > 1 && outgoingScratch.Length != scratch.Length)
                    outgoingScratch = new Matrix4x4[scratch.Length];
                SampleState(State, phase * duration, duration, activePlan, loop, scratch, outgoingScratch, true);
                if (borrowed!=null) SampleMotionLibrary(State,phase,scratch);
                return scratch[motion];
            }

            if (!hasPrevRootMotion) previousRootPose = RigidPose(Sample(rootStartPhase));
            var cycle = Matrix4x4.Identity;
            if (rootCycles != 0)
            {
                Matrix4x4.Invert(RigidPose(Sample(0)), out var inverseStart);
                cycle = inverseStart * RigidPose(Sample(1));
            }
            UpdateRootMotion(owner, motion, rootCycles, cycle,motionMode==RigMotion.Apply ||
                motionMode==RigMotion.Inherit && ApplyRootMotionToOwner);
        }
        else hasPrevRootMotion = false;

        // Apply 2-bone analytic IK targets in model space and propagate to child bones.
        if (hasActiveIk) ApplyTwoBoneIk(owner);
        if (Tracks?.Dynamics is {} dynamics) ApplyDynamics(owner,dynamics,dt);
        if (MotionLibrary?.Feet != null) ApplyLibraryFeet(owner);
        DriveAttachments(owner);

        // Resolve each glTF skin palette once per frame and share one frozen snapshot across all its primitives.
        foreach (var palette in palettes.Values)
        {
            palette.Changed = false;
            for (int i = 0; i < palette.Bones.Length; i++)
            {
                var (joint, inverseBind) = palette.Bindings[i];
                var nextBone = inverseBind * frameNodeWorld[joint];
                if (nextBone == palette.Bones[i]) continue;
                palette.Bones[i] = nextBone;
                palette.Changed = true;
            }
            if (palette.Changed || palette.FrozenSnapshot == null)
                palette.FrozenSnapshot = palette.Bones.Length == 0 ? [] : (Matrix4x4[])palette.Bones.Clone();
        }

        for (int k = 0; k < bindings.Count; k++)
        {
            var b = bindings[k];
            var transform = frameNodeWorld[b.Node];
            bool shapeChanged=false;
            var attributes=b.Shapes?.Sample(this,b,fading,out shapeChanged)??b.Attributes;
            if (!shapeChanged && b.Rendered == owner.Meshes[k] && transform == b.Transform && b.Skin?.Changed != true) continue;
            b.Transform = transform;
            var pose = new SkinPose(b.Original, attributes, b.Skin?.FrozenSnapshot ?? [], transform);
            b.Rendered = owner.Meshes[k] = attributes.GpuReady && b.Morphed==null ? new Mesh(pose) : DeformCpuMesh(b, pose);
        }

        if (!fading && !useBlendTree && !hasActiveLayers && !hasActiveIk && !ExtractRootMotion)
        {
            cachedState = State;
            cachedTime = time;
        }
    }

    static Mesh DeformCpuMesh(Binding b, SkinPose pose)
    {
        // Missing normals require a topology pass after deformation. Keep the CPU
        // streaming fallback for these meshes, making a copy only for asynchronous readers.
        int slot = b.NextSlot;
        b.NextSlot = slot ^ 1;
        b.SlotMeshes[slot]?.RetirePose();
        var vertices = b.Buffers[slot] ??= GC.AllocateUninitializedArray<Vertex>(pose.Source.VertexCount);
        return b.SlotMeshes[slot] = new Mesh(pose, Deform(pose, vertices));
    }

    void ApplyAnimationLayer(AnimationLayer layer, float dt)
    {
        if (root == null) return;
        int clipCount = root.Clips.Length;
        if (layer == null || !layer.Enabled || layer.Weight <= 1e-4f || (uint)layer.Clip >= (uint)clipCount)
            return;
        float dur = root.Clips[layer.Clip].Duration;
        layer.Time += Math.Clamp(layer.Speed, -100f, 100f) * dt;
        layer.Time = layer.Loop
            ? (layer.Time % dur + dur) % dur
            : Math.Clamp(layer.Time, 0f, dur);
        float w = Math.Clamp(layer.Weight, 0f, 1f);

        bool masked = false;
        if (!string.IsNullOrEmpty(layer.RootBoneMask))
        {
            if (!root.NodesByName.TryGetValue(layer.RootBoneMask, out int maskRoot)) return;
            SelectSubtree(maskRoot);
            masked = true;
        }
        if (layer.BoneMask is { Count: > 0 })
        {
            if (!masked) Array.Clear(mask);
            masked = true;
            foreach (var name in layer.BoneMask)
                if (root.NodesByName.TryGetValue(name, out int found)) mask[found] = true;
        }
        if (!layer.LocalSpace)
        {
            // Existing scenes store layers in model space.
            root.Sample(layer.Clip, layer.Time, scratch);
            for (int i = 0; i < frameNodeWorld.Length; i++)
                if (!masked || mask[i]) frameNodeWorld[i] = BlendMatrix(frameNodeWorld[i], scratch[i], w);
            return;
        }
        // Keep the base parent transform at a mask boundary. A world-space
        // replacement here would detach an aimed arm from a moving torso.
        Array.Copy(frameNodeWorld, scratch, scratch.Length);
        var tracks = root.Clips[layer.Clip].Sample(layer.Time);
        for (int i = 0; i < frameNodeWorld.Length; i++)
        {
            int parent = root.Parents[i];
            bool selected = !masked || mask[i];
            if (!selected && (parent < 0 || scratch[parent] == frameNodeWorld[parent])) continue;
            var local = scratch[i];
            if (parent >= 0)
            {
                if (!Matrix4x4.Invert(scratch[parent], out var inverse)) continue;
                local *= inverse;
            }
            if (selected) local = BlendMatrix(local, tracks[i], w);
            frameNodeWorld[i] = parent < 0 ? local : local * frameNodeWorld[parent];
        }
    }

    // Parent-first order lets both layers and IK reuse one subtree mask.
    void SelectSubtree(int node, int stopAt = -1)
    {
        var parents = root!.Parents;
        for (int i = 0; i < parents.Length; i++)
            mask[i] = i == node || (i != stopAt && parents[i] >= 0 && mask[parents[i]]);
    }

    static Matrix4x4 RigidPose(Matrix4x4 pose)
    {
        if (!Matrix4x4.Decompose(pose, out _, out var rotation, out var position))
            return Matrix4x4.CreateTranslation(pose.Translation);
        return Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(position);
    }

    void UpdateRootMotion(GameObject owner, int motion, int cycles, Matrix4x4 cycle,bool apply)
    {
        var current = RigidPose(frameNodeWorld[motion]);
        var bind = RigidPose(root!.BindWorld[motion]);
        Matrix4x4.Invert(bind, out var inverseBind);
        Matrix4x4.Invert(previousRootPose, out var inversePrevious);
        previousRootPose = current;
        hasPrevRootMotion = true;

        // Unwrap all completed periods, including reverse playback. The bind
        // transform keeps a non-origin hip joint in place when motion is extracted.
        var delta = inverseBind * current;
        if (cycles < 0) Matrix4x4.Invert(cycle, out cycle);
        for (long count = Math.Abs((long)cycles); count != 0; count >>= 1)
        {
            if ((count & 1) != 0) delta *= cycle;
            if (count > 1) cycle *= cycle;
        }
        delta = delta * inversePrevious * bind;
        RootMotionDeltaPosition = Vector3.TransformNormal(delta.Translation, owner.World);
        RootMotionDeltaRotation = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(delta));
        if (!apply || PreviewOnly || !owner.TrySetWorldPosition(owner.WorldPosition + RootMotionDeltaPosition))
            return;

        owner.LocalRotation *= RootMotionDeltaRotation;
        lastOwnerWorld = owner.World;
        Matrix4x4.Invert(current, out var inverseCurrent);
        var cancel = inverseCurrent * bind;
        for (int i = 0; i < frameNodeWorld.Length; i++) frameNodeWorld[i] *= cancel;
    }

    void ApplyTwoBoneIk(GameObject owner)
    {
        if (!Matrix4x4.Invert(owner.World, out var invOwner)) return;
        Matrix4x4.Decompose(invOwner, out _, out var invOwnerRot, out _);
        invOwnerRot = Quaternion.Normalize(invOwnerRot);

        var pins = Tracks?.Pins;
        for (int i=0; i < IkTargets.Count + (pins?.Count ?? 0); ++i)
        {
            var ik = i < IkTargets.Count ? IkTargets[i] : null;
            var pin = i < IkTargets.Count ? null : pins![i - IkTargets.Count];
            if (pin == null && ik is not {Enabled:true}) continue;
            float weight = pin?.Weight ?? ik!.Weight;
            string bone = pin?.Bone ?? ik!.TipBone;
            if (weight <= 1e-4f || string.IsNullOrEmpty(bone)) continue;
            if (!root!.NodesByName.TryGetValue(bone, out int tipNode)) continue;
            int midNode = root.Parents[tipNode];
            if (midNode < 0) continue;
            int startNode = root.Parents[midNode];
            if (startNode < 0) continue;
            var upperMat = frameNodeWorld[startNode];
            var midMat = frameNodeWorld[midNode];
            var tipMat = frameNodeWorld[tipNode];

            var targetModel = pin?.Target.Position() ?? Vector3.Transform(ik!.TargetWorldPosition, invOwner);
            var poleModel = pin?.Pole.Position() ?? Vector3.Transform(ik!.PoleWorldPosition, invOwner);
            Quaternion? tipRotModel = ik?.TipWorldRotation is { } q
                ? Quaternion.Normalize(invOwnerRot * q)
                : null;

            var origUpper = upperMat;
            var origMid = midMat;
            var origTip = tipMat;
            SolveTwoBoneIk(ref upperMat, ref midMat, ref tipMat, targetModel, poleModel, tipRotModel, weight);

            // Propagate rigid delta transforms cleanly down each solved bone's descendant hierarchy.
            PropagateBoneDelta(startNode, origUpper, upperMat, stopAt: midNode);
            PropagateBoneDelta(midNode, origMid, midMat, stopAt: tipNode);
            PropagateBoneDelta(tipNode, origTip, tipMat);
        }
    }

    void PropagateBoneDelta(int node, Matrix4x4 oldWorld, Matrix4x4 newWorld, int stopAt = -1)
    {
        frameNodeWorld[node] = newWorld;
        if (!Matrix4x4.Invert(oldWorld, out var invOld)) return;
        var delta = invOld * newWorld;
        SelectSubtree(node, stopAt);
        for (int i = node + 1; i < frameNodeWorld.Length; i++)
            if (mask[i]) frameNodeWorld[i] *= delta;
    }

    static Quaternion FromToRotation(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        float dot = Math.Clamp(Vector3.Dot(from, to), -1f, 1f);
        if (dot < -0.99999f)
        {
            var axis = MathF.Abs(from.X) < 0.8f ? Vector3.UnitX : Vector3.UnitY;
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(from, axis)), MathF.PI);
        }
        return Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1f + dot));
    }

    /// <summary>
    /// Analytic two-bone inverse kinematics solver (ported cleanly from PlayKit SkeletalMotion).
    /// Returns remaining distance from the solved tip to <paramref name="target"/>.
    /// </summary>
    public static float SolveTwoBoneIk(ref Matrix4x4 upperWorld, ref Matrix4x4 midWorld, ref Matrix4x4 tipWorld,
        Vector3 target, Vector3 pole, Quaternion? tipRotation = null, float weight = 1f)
    {
        weight = Math.Clamp(weight, 0f, 1f);
        if (weight <= 0f || !float.IsFinite(target.LengthSquared()) || !float.IsFinite(pole.LengthSquared()))
            return Vector3.Distance(target, tipWorld.Translation);

        var a = upperWorld.Translation;
        var b = midWorld.Translation;
        var c = tipWorld.Translation;
        float upperLen = Vector3.Distance(a, b);
        float lowerLen = Vector3.Distance(b, c);
        if (MathF.Min(upperLen, lowerLen) < 1e-5f) return Vector3.Distance(target, c);

        var goal = Vector3.Lerp(c, target, weight);
        var axis = goal - a;
        float rawDist = axis.Length();
        axis = rawDist < 1e-6f ? Vector3.Normalize(b - a) : axis / rawDist;

        var side = pole - a;
        side -= Vector3.Dot(axis, side) * axis;
        if (side.LengthSquared() < 1e-9f)
            side = Vector3.Cross(axis, MathF.Abs(axis.Z) < 0.95f ? Vector3.UnitZ : Vector3.UnitX);
        side = Vector3.Normalize(side);

        float d = Math.Clamp(rawDist, MathF.Abs(upperLen - lowerLen) + 1e-6f, upperLen + lowerLen);
        float along = (upperLen * upperLen - lowerLen * lowerLen + d * d) / (2f * d);
        float height = MathF.Sqrt(MathF.Max(0f, upperLen * upperLen - along * along));
        var bend = a + axis * along + side * height;

        // Rotate upper bone around joint A so B aligns with bend.
        var qUpper = FromToRotation(b - a, bend - a);
        var rotUpper = Matrix4x4.CreateTranslation(-a) * Matrix4x4.CreateFromQuaternion(qUpper) * Matrix4x4.CreateTranslation(a);
        upperWorld *= rotUpper;
        midWorld *= rotUpper;
        tipWorld *= rotUpper;

        // Rotate lower bone around new joint B so C aligns with target direction at distance d.
        var pivot = midWorld.Translation;
        var endGoal = a + axis * d;
        var qMid = FromToRotation(tipWorld.Translation - pivot, endGoal - pivot);
        var rotMid = Matrix4x4.CreateTranslation(-pivot) * Matrix4x4.CreateFromQuaternion(qMid) * Matrix4x4.CreateTranslation(pivot);
        midWorld *= rotMid;
        tipWorld *= rotMid;

        if (tipRotation is { } tipQ && Matrix4x4.Decompose(tipWorld, out var ts, out var curTipQ, out var tp))
        {
            var blendedQ = Quaternion.Slerp(Quaternion.Normalize(curTipQ), Quaternion.Normalize(tipQ), weight);
            tipWorld = Matrix4x4.CreateScale(ts) * Matrix4x4.CreateFromQuaternion(blendedQ) * Matrix4x4.CreateTranslation(tp);
        }

        return Vector3.Distance(target, tipWorld.Translation);
    }

    internal static Vertex[] Deform(SkinPose pose, Vertex[]? vertices = null)
    {
        var (source, b, bones, transform) = pose;
        vertices ??= GC.AllocateUninitializedArray<Vertex>(source.VertexCount);
        if (b.ExtraWeights != null || !NativeSimulation.TrySkin(source.Vertices, b.Positions, b.Normals, b.Joints, b.Weights,
            transform, bones, vertices))
            SkinManaged(source, b, transform, bones, vertices);
        if (b.Normals == null) ModelLoader.MakeNormals(vertices, source.Indices);
        return vertices;
    }

    readonly struct NormalBasis
    {
        readonly Vector3 x, y, z;
        readonly bool reverse;

        public NormalBasis(in Matrix4x4 m)
        {
            var rx = new Vector3(m.M11, m.M12, m.M13);
            var ry = new Vector3(m.M21, m.M22, m.M23);
            var rz = new Vector3(m.M31, m.M32, m.M33);
            var yz = Vector3.Cross(ry, rz);
            x = yz;
            y = Vector3.Cross(rz, rx);
            z = Vector3.Cross(rx, ry);
            reverse = Vector3.Dot(rx, yz) < 0f;
        }

        public Vector3 Apply(Vector3 n, Vector3 fallback)
        {
            var normal = n.X * x + n.Y * y + n.Z * z;
            float lenSq = normal.LengthSquared();
            if (lenSq <= 1e-16f) return fallback;
            float inv = 1f / MathF.Sqrt(lenSq);
            return reverse ? normal * -inv : normal * inv;
        }
    }

    static void SkinManaged(Mesh source, SkinAttributes b, Matrix4x4 transform, Matrix4x4[] bones, Vertex[] vertices)
    {
        var hasNormals = b.Normals != null;

        // Precompute per-bone cofactor normal matrices once per draw instead of per vertex.
        NormalBasis baseBasis = hasNormals ? new NormalBasis(in transform) : default;
        NormalBasis[]? boneBases = null;
        if (hasNormals && bones.Length > 0)
        {
            boneBases = new NormalBasis[bones.Length];
            for (int k = 0; k < bones.Length; k++) boneBases[k] = new NormalBasis(in bones[k]);
        }

        for (int i = 0; i < vertices.Length; i++)
        {
            var m = transform;
            int singleBone = -1;
            if (bones.Length > 0)
            {
                var w = b.Weights![i];
                if (b.ExtraWeights == null && w.Y <= 0f && w.Z <= 0f && w.W <= 0f && w.X > 0f)
                {
                    int id0 = b.Joints![4 * i];
                    if ((uint)id0 < (uint)bones.Length) { m = bones[id0]; singleBone = id0; }
                }
                else
                {
                    Matrix4x4 combined = default;
                    float sum = 0f;
                    int active = 0, lastId = -1;
                    for (int j = 0; j < (b.ExtraWeights == null ? 4 : 8); j++)
                    {
                        int id = (j < 4 ? b.Joints : b.ExtraJoints)![4 * i + (j & 3)];
                        float weight = j < 4 ? w[j] : b.ExtraWeights![i][j - 4];
                        if ((uint)id >= (uint)bones.Length || weight <= 0f) continue;
                        sum += weight;
                        active++;
                        lastId = id;
                        combined += bones[id] * weight;
                    }
                    if (active == 1) { m = bones[lastId]; singleBone = lastId; }
                    else if (sum > 0f) m = combined * (1f / sum);
                }
            }
            var v = source.Vertices[i];
            Vector3 normal = default;
            if (hasNormals)
            {
                var basis = bones.Length == 0
                    ? baseBasis
                    : (singleBone >= 0 ? boneBases![singleBone] : new NormalBasis(in m));
                normal = basis.Apply(b.Normals![i], v.Normal);
            }
            vertices[i] = v with { Position = Vector3.Transform(b.Positions[i], m), Normal = normal };
        }
    }
}

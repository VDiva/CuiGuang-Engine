using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vertex(Vector3 Position, Vector3 Normal, Vector4 Color, Vector2 UV);

public sealed record Material(string Name, float Roughness = 0.65f, float Metallic = 0, float Emission = 0, int Kind = 0);

// Public vertex arrays remain stable even if a later frame reuses the animation stream.
public sealed class Mesh(Vertex[] vertices, int[] indices, Material material)
{
    /// <summary>Original geometry of a simulated surface. Vertex snapshots are immutable across render frames.</summary>
    public Mesh? RestMesh { get; internal init; }
    public bool IsDeformed => RestMesh != null;
    volatile Vertex[]? current = vertices;
    volatile bool borrowed;
    internal SkinPose? Pose { get; }
    readonly FabricPose? fabric;
    internal Mesh(FabricPose frame, Vertex[] stream)
        : this(stream, frame.Source.Indices, frame.Source.Material)
    {
        fabric = frame;
        RestMesh = frame.Source;
        borrowed = true;
        ToonHeadWeights = frame.Source.ToonHeadWeights;
        BaseColorBgra = frame.Source.BaseColorBgra;
        TextureWidth = frame.Source.TextureWidth;
        TextureHeight = frame.Source.TextureHeight;
    }
    // Missing normals require deformed topology, so only expose GPU-ready poses to the renderer.
    internal SkinPose? Skin => Pose?.Attributes.GpuReady == true ? Pose : null;
    internal Mesh(SkinPose pose, Vertex[]? stream = null)
        : this(pose.Source.Vertices, pose.Source.Indices, pose.Source.Material)
    {
        Pose = pose;
        current = stream;
        borrowed = stream != null;
        ToonHeadWeights = pose.Source.ToonHeadWeights;
        BaseColorBgra = pose.Source.BaseColorBgra;
        TextureWidth = pose.Source.TextureWidth;
        TextureHeight = pose.Source.TextureHeight;
    }
    public int VertexCount {get;} = vertices.Length;
    public Vertex[] Vertices
    {
        get
        {
            if (!borrowed && current is { } ready) return ready;
            lock (this)
            {
                if (current == null) current = fabric?.Expand() ?? AnimatorComponent.Deform(Pose!);
                else if (borrowed) current = (Vertex[])current.Clone();
                borrowed = false;
                return current;
            }
        }
    }
    // Only the synchronous draw submission can borrow this buffer.
    internal Vertex[] FrameVertices => current ?? Vertices;
    internal void FreezeForRender()
    {
        // GPU poses are already immutable. Detach only borrowed CPU stream buffers
        // before transferring ownership to another thread.
        if (borrowed) _ = Vertices;
    }
    internal void RetirePose()
    {
        if (!borrowed) return;
        lock (this)
        {
            if (borrowed) current = null;
            borrowed = false;
        }
    }
    public int[] Indices { get; } = indices;
    public Material Material { get; } = material;
    // Optional per-vertex head influence (UNORM8), unchanged by skeletal poses.
    internal byte[]? ToonHeadWeights { get; init; }
    public byte[]? BaseColorBgra { get; init; }
    public int TextureWidth { get; init; }
    public int TextureHeight { get; init; }
}

public partial class GameObject(string name)
{
    static long hierarchyStateVersion;
    internal static long HierarchyStateVersion => Volatile.Read(ref hierarchyStateVersion);
    internal static void BumpHierarchyStateVersion() => Interlocked.Increment(ref hierarchyStateVersion);

    public string Name { get; set; } = name;
    [JsonInclude,JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public Guid CollaborationId { get; internal set; }
    int layer;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Layer
    {
        get => layer;
        set => layer = (uint)value < 32 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }
    // Persistence affects editor grouping without changing script activation.
    static long persistentVersion;
    internal static long PersistentVersion => Volatile.Read(ref persistentVersion);
    bool persistent;
    /// <summary>On a root, keep this object and its descendants for the current play session.</summary>
    [JsonIgnore]
    public bool Persistent
    {
        get => persistent;
        set
        {
            if (persistent == value) return;
            persistent = value;
            Interlocked.Increment(ref persistentVersion);
        }
    }
    GameObject? parent;
    readonly List<GameObject> children = [];
    [JsonIgnore] public IReadOnlyList<GameObject> Children => children;
    [JsonIgnore]
    public GameObject? Parent
    {
        get => parent;
        internal set
        {
            if (ReferenceEquals(parent, value)) return;
            parent?.children.Remove(this);
            parent = value;
            parent?.children.Add(this);
            BumpHierarchyStateVersion();
            MarkWorldDirty();
            MarkActiveDirty();
        }
    }

    Vector3 position, rotation, scale = Vector3.One;
    Quaternion localRotation = Quaternion.Identity;
    bool eulerDirty;
    Matrix4x4 cachedLocal = Matrix4x4.Identity, cachedWorld = Matrix4x4.Identity;
    Quaternion cachedWorldRotation = Quaternion.Identity;
    bool localDirty = true, worldDirty = true;
    bool localTranslationOnly, worldTranslationOnly;
    // Each consumer remembers its own last read. Resolving World on the script or
    // physics thread must not consume a change still pending for a renderer.
    internal ulong WorldRevision { get; private set; }
    internal CrowdGrid.Member? CrowdMember;
    bool enabled = true, activeInHierarchy = true, activeDirty = true;

    public Vector3 Position
    {
        get => position;
        set
        {
            if (position == value) return;
            // The affine basis is independent of translation. Leave non-finite
            // inputs on the full matrix path, including recovery after a bad edit.
            if (!localDirty && FinitePosition(position) && FinitePosition(value))
                cachedLocal.Translation = value;
            else localDirty = true;
            position = value;
            MarkWorldDirty();
        }
    }

    public Vector3 Rotation
    {
        get
        {
            if (eulerDirty)
            {
                rotation = ToEulerDegrees(localRotation);
                eulerDirty = false;
            }
            return rotation;
        }
        set
        {
            rotation = value;
            eulerDirty = false;
            localRotation = FromEulerDegrees(value);
            localDirty = true;
            MarkWorldDirty();
        }
    }

    [JsonIgnore]
    public Quaternion LocalRotation
    {
        get => localRotation;
        set
        {
            localRotation = NormalizeOrIdentity(value);
            eulerDirty = true;
            localDirty = true;
            MarkWorldDirty();
        }
    }

    [JsonIgnore]
    public Quaternion WorldRotation
    {
        get
        {
            EnsureWorld();
            return cachedWorldRotation;
        }
        set
        {
            var q = NormalizeOrIdentity(value);
            LocalRotation = parent != null ? Quaternion.Inverse(parent.WorldRotation) * q : q;
        }
    }

    public Vector3 Scale
    {
        get => scale;
        set
        {
            if (scale == value) return;
            scale = value;
            localDirty = true;
            MarkWorldDirty();
        }
    }

    public Vector4 Tint { get; set; } = Vector4.One;
    public bool Enabled
    {
        get => enabled;
        set
        {
            if (enabled == value) return;
            enabled = value;
            BumpHierarchyStateVersion();
            MarkActiveDirty();
        }
    }
    public float Roughness { get; set; } = -1;
    public float Metallic { get; set; } = -1;
    [JsonIgnore] // SceneFile embeds mesh buffers separately.
    public List<Mesh> Meshes { get; } = new();
    public List<Component> Components { get; set; } = new();
    public string Source { get; set; } = "";
    public string AssetId { get; set; } = "";
    public string PrefabId { get; set; } = "";
    // Only UI templates opt into code generation. Preserve the class across moves and instance edits.
    [JsonPropertyOrder(-1), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? UiClass { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PrefabNodeId { get; internal set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PrefabOverrides? PrefabOverrides { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal string? PrefabRevision { get; set; }
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    internal bool PrefabComponentsKeyed { get; set; }
    // Editor-only source revision for three-way comparison after a disk change.
    internal PrefabAsset? PrefabBaseline { get; set; }
    public string MaterialId { get; set; } = "";
    [JsonIgnore] public Dictionary<string, string> AssetLinks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    // Keep the serialized form of unlinked scenes stable for existing input recordings.
    [JsonInclude, JsonPropertyName("AssetLinks"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Dictionary<string, string>? SerializedAssetLinks
    {
        get => AssetLinks.Count == 0 ? null : AssetLinks;
        set => AssetLinks = new(value ?? [], StringComparer.OrdinalIgnoreCase);
    }
    public const float Rad = MathF.PI / 180f;

    internal static Quaternion NormalizeOrIdentity(Quaternion q)
    {
        float lenSq = q.LengthSquared();
        if (!float.IsFinite(lenSq) || lenSq <= 1e-12f) return Quaternion.Identity;
        return Quaternion.Normalize(q);
    }

    internal static Quaternion FromEulerDegrees(Vector3 degrees) =>
        Quaternion.CreateFromYawPitchRoll(degrees.Y * Rad, degrees.X * Rad, degrees.Z * Rad);

    internal static Vector3 ToEulerDegrees(Quaternion q)
    {
        var m = Matrix4x4.CreateFromQuaternion(NormalizeOrIdentity(q));
        float cp = MathF.Sqrt(m.M31 * m.M31 + m.M33 * m.M33);
        float yaw = cp < 1e-6f ? 0 : MathF.Atan2(m.M31, m.M33);
        float roll = MathF.Atan2(m.M23 * MathF.Sin(yaw) - m.M21 * MathF.Cos(yaw),
            m.M11 * MathF.Cos(yaw) - m.M13 * MathF.Sin(yaw));
        return new Vector3(MathF.Atan2(-m.M32, cp), yaw, roll) / Rad;
    }

    internal static Matrix4x4 Transform(Vector3 position, Vector3 rotation, Vector3 scale) =>
        Matrix4x4.CreateScale(scale) *
        Matrix4x4.CreateFromYawPitchRoll(rotation.Y * Rad, rotation.X * Rad, rotation.Z * Rad) *
        Matrix4x4.CreateTranslation(position);

    static bool FinitePosition(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);

    void ComputeLocal()
    {
        if (!localDirty) return;
        localTranslationOnly = localRotation == Quaternion.Identity && scale == Vector3.One && FinitePosition(position);
        cachedLocal = localTranslationOnly ? Matrix4x4.CreateTranslation(position) : Matrix4x4.CreateScale(scale) *
            Matrix4x4.CreateFromQuaternion(localRotation) *
            Matrix4x4.CreateTranslation(position);
        localDirty = false;
    }

    // These four traversals only touch fields and do not call into user code.
    // Pop clears each reference. Independent render and simulation threads must
    // not share a stack, and a deep hierarchy must not recurse on the call stack.
    [ThreadStatic] static Stack<GameObject>? hierarchyStack;

    void MarkWorldDirty()
    {
        // A moving joint often has exactly one child. Only use the work
        // stack when there are siblings to revisit.
        var root = this;
        while (true)
        {
            if (root.worldDirty) return;
            root.worldDirty = true;
            root.WorldRevision++;
            root.CrowdMember?.Moved();
            if (root.children.Count == 0) return;
            if (root.children.Count != 1) break;
            root = root.children[0];
        }
        var stack = hierarchyStack ??= new Stack<GameObject>(root.children.Count);
        for (int i = 0; i < root.children.Count; i++) stack.Push(root.children[i]);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.worldDirty) continue;
            node.worldDirty = true;
            node.WorldRevision++;
            node.CrowdMember?.Moved();
            var kids = node.children;
            for (int i = 0; i < kids.Count; i++) stack.Push(kids[i]);
        }
    }

    // The parent has already been resolved by EnsureWorld. Do not propagate
    // the translation shortcut through a rotated, scaled or invalid ancestor.
    void ResolveWorld()
    {
        ComputeLocal();
        if (parent == null)
        {
            cachedWorld = cachedLocal;
            cachedWorldRotation = localRotation;
            worldTranslationOnly = localTranslationOnly;
        }
        else if (localTranslationOnly && parent.worldTranslationOnly)
        {
            var translation = position + parent.cachedWorld.Translation;
            cachedWorld = Matrix4x4.CreateTranslation(translation);
            cachedWorldRotation = Quaternion.Identity;
            worldTranslationOnly = FinitePosition(translation);
        }
        else
        {
            worldTranslationOnly = false;
            cachedWorld = cachedLocal * parent.cachedWorld;
            cachedWorldRotation = NormalizeOrIdentity(parent.cachedWorldRotation * localRotation);
        }
        worldDirty = false;
    }

    void EnsureWorld()
    {
        if (!worldDirty) return;
        if (parent == null || !parent.worldDirty)
        {
            ResolveWorld();
            return;
        }
        var chain = hierarchyStack ??= new Stack<GameObject>();
        for (var cur = this; cur != null && cur.worldDirty; cur = cur.parent)
            chain.Push(cur);
        while (chain.Count > 0) chain.Pop().ResolveWorld();
    }

    void MarkActiveDirty()
    {
        if (activeDirty) return;
        activeDirty = true;
        if (children.Count == 0) return;
        var stack = hierarchyStack ??= new Stack<GameObject>(children.Count);
        for (int i = 0; i < children.Count; i++) stack.Push(children[i]);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.activeDirty) continue;
            node.activeDirty = true;
            var kids = node.children;
            for (int i = 0; i < kids.Count; i++) stack.Push(kids[i]);
        }
    }

    void EnsureActive()
    {
        if (!activeDirty) return;
        if (parent == null)
        {
            activeInHierarchy = enabled;
            activeDirty = false;
            return;
        }
        if (!parent.activeDirty)
        {
            activeInHierarchy = enabled && parent.activeInHierarchy;
            activeDirty = false;
            return;
        }
        var chain = hierarchyStack ??= new Stack<GameObject>();
        for (var cur = this; cur != null && cur.activeDirty; cur = cur.parent)
            chain.Push(cur);
        while (chain.Count > 0)
        {
            var node = chain.Pop();
            node.activeInHierarchy = node.enabled && (node.parent == null || node.parent.activeInHierarchy);
            node.activeDirty = false;
        }
    }

    [JsonIgnore]
    public Matrix4x4 World
    {
        get
        {
            EnsureWorld();
            return cachedWorld;
        }
    }

    [JsonIgnore]
    public Vector3 WorldPosition
    {
        get
        {
            EnsureWorld();
            return cachedWorld.Translation;
        }
        set
        {
            if (!TrySetWorldPosition(value)) throw new InvalidOperationException("无法将世界坐标转换到父级空间。");
        }
    }

    public bool TrySetWorldPosition(Vector3 value)
    {
        if (parent != null)
        {
            if (!Matrix4x4.Invert(parent.World, out var inverse)) return false;
            value = Vector3.Transform(value, inverse);
        }
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z)) return false;
        Position = value;
        return true;
    }

    [JsonIgnore]
    public bool ActiveInHierarchy
    {
        get
        {
            if (activeDirty) EnsureActive();
            return activeInHierarchy;
        }
    }

    /// <summary>Copy one object in local space, without hierarchy links.</summary>
    public GameObject Clone()
    {
        var copy = new GameObject(Name)
        {
            Position = Position,
            Scale = Scale,
            Enabled = Enabled,
            Persistent = Persistent,
            Tint = Tint,
            Roughness = Roughness,
            Metallic = Metallic,
            Source = Source
        };
        copy.rotation = rotation;
        copy.localRotation = localRotation;
        copy.eulerDirty = eulerDirty;
        copy.localDirty = true;
        copy.worldDirty = true;
        copy.AssetId = AssetId;
        copy.ScriptId = ScriptId;
        copy.CollaborationId=CollaborationId;
        copy.Layer = Layer;
        copy.PrefabId = PrefabId;
        copy.UiClass = UiClass;
        copy.PrefabNodeId = PrefabNodeId;
        copy.PrefabRevision = PrefabRevision;
        copy.PrefabComponentsKeyed = PrefabComponentsKeyed;
        copy.PrefabBaseline = PrefabBaseline;
        copy.PrefabOverrides = PrefabOverrides?.Clone();
        copy.MaterialId = MaterialId;
        copy.AssetLinks = new(AssetLinks, StringComparer.OrdinalIgnoreCase);
        foreach (var mesh in Meshes) copy.Meshes.Add(mesh.RestMesh ?? mesh);
        copy.ImportedModel = ImportedModel;
        CopyGraphics(copy);
        foreach (var component in Components)
        {
            var cloned = component.Clone();
            cloned.ScriptId = component.ScriptId;
            cloned.CollaborationId=component.CollaborationId;
            cloned.PrefabComponentId=component.PrefabComponentId;
            copy.Components.Add(cloned);
        }
        return copy;
    }

    /// <summary>World-space bounds. Animated meshes use conservative joint boxes
    /// so querying bounds never requires expanding a GPU skin to CPU vertices.</summary>
    public (Vector3 Center, float Radius) Bounds()
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        IncludeGeometry(ref min, ref max);
        return FinishBounds(min, max);
    }

    internal void IncludeGeometry(ref Vector3 min, ref Vector3 max)
    {
        var world = World;
        // Frame skinned vertices and rigid unit quads without materializing the combined picking mesh.
        if (Get<Skeleton2DComponent>() is { } skeleton)
            foreach (var part in skeleton.Parts)
            {
                var transform = part.Local * world;
                if (part.Dynamic)
                {
                    foreach (var vertex in part.Mesh.Vertices)
                    {
                        var point = Vector3.Transform(vertex.Position, transform);
                        min = Vector3.Min(min, point);
                        max = Vector3.Max(max, point);
                    }
                    continue;
                }
                var half = .5f * (Vector3.Abs(new(transform.M11, transform.M12, transform.M13)) +
                    Vector3.Abs(new(transform.M21, transform.M22, transform.M23)));
                min = Vector3.Min(min, transform.Translation - half);
                max = Vector3.Max(max, transform.Translation + half);
            }
        foreach (var mesh in Meshes)
        {
            if (mesh.Pose is { } pose)
            {
                pose.Attributes.IncludeBounds(pose, world, ref min, ref max);
                continue;
            }
            foreach (var v in mesh.Vertices)
            {
                var p = Vector3.Transform(v.Position, world);
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
        }
    }

    internal (Vector3 Center, float Radius) FinishBounds(Vector3 min, Vector3 max) =>
        min.X > max.X ? (WorldPosition, 1) : ((min + max) / 2, MathF.Max(0.1f, Vector3.Distance(min, max) / 2));
}

public partial class Scene
{
    readonly List<GameObject> objectSnapshot = [];
    readonly List<Component> componentSnapshot = [];
    int iterationDepth;

    [JsonIgnore] public string? SourcePath { get; internal set; }

    // Saving a backup or build snapshot must not change the active document.
    public void SetDocumentPath(string? path)
    {
        SourcePath = string.IsNullOrEmpty(path) ? null : Path.GetFullPath(path);
    }
    [JsonIgnore] public int StructureVersion { get; private set; }
    public void NotifyStructureChanged()
    {
        StructureVersion++;
        if (PlaySession.Current?.Scene == this) PlaySession.NotifyUIChanged();
    }

    public string Name { get; set; } = "新场景";
    public List<GameObject> Objects { get; } = new();
    public float SunIntensity { get; set; } = 1;
    public bool Shadows { get; set; } = true;

    public void AddObject(GameObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        Objects.Add(obj);
        NotifyStructureChanged();
    }

    /// <summary>Remove a single node and promote its children, keeping their world transforms.
    /// Returns false without mutation if preserving a child would require a sheared transform.</summary>
    public bool RemoveObject(GameObject obj)
    {
        if (!Objects.Contains(obj)) return false;
        foreach (var child in obj.Children)
            if (!CanReparent(child, obj.Parent)) return false;
        foreach (var child in obj.Children.ToArray())
            Reparent(child, obj.Parent);
        Objects.Remove(obj);
        obj.Parent = null;
        NotifyStructureChanged();
        return true;
    }

    List<GameObject> SnapshotObjects(out bool pooled)
    {
        if (iterationDepth == 0)
        {
            objectSnapshot.Clear();
            objectSnapshot.AddRange(Objects);
            pooled = true;
            return objectSnapshot;
        }
        pooled = false;
        return new List<GameObject>(Objects);
    }

    List<Component> SnapshotComponents(GameObject owner, out bool pooled)
    {
        if (iterationDepth == 1)
        {
            componentSnapshot.Clear();
            componentSnapshot.AddRange(owner.Components);
            pooled = true;
            return componentSnapshot;
        }
        pooled = false;
        return new List<Component>(owner.Components);
    }

    // Appends leave every existing index intact. After an insertion or removal,
    // the next stretch of the snapshot usually has the same displacement.
    // Callbacks can replace Objects[i] without changing the list size or
    // StructureVersion. Check the expected slot even on an ordinary frame.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    bool StillPresent(GameObject owner, int index, ref int offset)
    {
        int expected = index + offset;
        if ((uint)expected < (uint)Objects.Count && ReferenceEquals(Objects[expected], owner)) return true;
        for (int current = 0; current < Objects.Count; current++)
        {
            if (!ReferenceEquals(Objects[current], owner)) continue;
            offset = current - index;
            return true;
        }
        return false;
    }

    public void Start()
    {
        int offset = 0;
        var owners = SnapshotObjects(out bool pooledObjects);
        iterationDepth++;
        try
        {
            for (int i = 0; i < owners.Count; i++)
            {
                var owner = owners[i];
                if (!StillPresent(owner, i, ref offset)) continue;
                if (owner.Components.Count == 0) continue;
                var components = SnapshotComponents(owner, out bool pooledComponents);
                try
                {
                    for (int j = 0; j < components.Count; j++)
                    {
                        var component = components[j];
                        if ((j >= owner.Components.Count || !ReferenceEquals(owner.Components[j], component)) &&
                            !owner.Components.Contains(component)) continue;
                        bool shouldStart = owner.ActiveInHierarchy && component.Enabled;
                        component.Started = shouldStart;
                        if (shouldStart) component.Start(owner);
                    }
                }
                finally { if (pooledComponents) componentSnapshot.Clear(); }
            }
        }
        finally
        {
            iterationDepth--;
            if (pooledObjects) objectSnapshot.Clear();
        }
    }

    internal bool MeasureAnimation;
    Vector3? animationEye;
    internal long AnimationTicks;
    /// <summary>Optional timing of the cloth simulation, included in Scene.Update.</summary>
    [JsonIgnore] public bool ProfileFabric { get; set; }
    [JsonIgnore] public double FabricMilliseconds { get; private set; }
    /// <summary>Advance all active behaviours by dt seconds.</summary>
    public void Update(float dt)
    {
        if (!float.IsFinite(dt) || dt < 0) throw new ArgumentOutOfRangeException(nameof(dt));
        animationEye=null;
        if (iterationDepth == 0) BeginNavigationStep();
        int offset = 0;
        var owners = SnapshotObjects(out bool pooledObjects);
        iterationDepth++;
        try
        {
            for (int i = 0; i < owners.Count; i++)
            {
                var owner = owners[i];
                var local = owner.Components;
                // Started, sealed renderers and colliders have no update callback.
                // Check the live component slot before skipping it, since
                // scripts can replace it without a structural notification.
                if (local.Count == 0 || (local.Count == 1 && local[0] is
                    MeshRendererComponent { Started: true } or ColliderComponent { Started: true }))
                    continue;
                if (!StillPresent(owner, i, ref offset) || !owner.ActiveInHierarchy) continue;
                if (local.Count == 1)
                {
                    // A single local reference is already a complete snapshot.
                    var only = local[0];
                    if (!only.Enabled) continue;
                    if (iterationDepth == 1 && only is NavAgentComponent { Started: true } agent)
                    {
                        // This sealed agent has no sibling that could drive its
                        // motion. Keep the same batching flags as UpdateComponent.
                        updatingCrowd = shareNavigation = true;
                        agent.UpdateStandalone(owner, dt);
                    }
                    else UpdateComponent(owner, only, dt);
                    continue;
                }
                if (owner.Components.Count == 2)
                {
                    // Capture both references before a callback can reorder or
                    // replace the second slot. New components wait until next step.
                    var first = owner.Components[0];
                    var second = owner.Components[1];
                    if (first is RectTransformComponent { Started: true } && second is HudComponent { Started: true })
                        continue;
                    if (first.Enabled) UpdateComponent(owner, first, dt);
                    if (second.Enabled && owner.ActiveInHierarchy &&
                        ((owner.Components.Count > 1 && ReferenceEquals(owner.Components[1], second)) ||
                         owner.Components.Contains(second)))
                        UpdateComponent(owner, second, dt);
                    continue;
                }
                var components = SnapshotComponents(owner, out bool pooledComponents);
                try
                {
                    for (int j = 0; j < components.Count; j++)
                    {
                        var component = components[j];
                        if (!component.Enabled || !owner.ActiveInHierarchy) continue;
                        if ((j >= owner.Components.Count || !ReferenceEquals(owner.Components[j], component)) &&
                            !owner.Components.Contains(component))
                            continue;
                        UpdateComponent(owner, component, dt);
                    }
                }
                finally { if (pooledComponents) componentSnapshot.Clear(); }
            }
        }
        finally
        {
            iterationDepth--;
            EndNavigationBatch();
            if (iterationDepth == 0)
            {
                updatingCrowd = false;
                crowd?.EndUpdate();
            }
            if (pooledObjects) objectSnapshot.Clear();
        }
        // Resolve moving attachment points after all object transforms have advanced.
        if (iterationDepth == 0)
        {
            FabricMilliseconds = 0;
            if (Fabrics != null)
            {
                long begin = ProfileFabric || MeasureAnimation ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
                FabricSimulation.Step(this,dt);
                if (begin!=0) FabricMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            }
        }
        // Run one last pass when the final layout controller was disabled or removed.
        if (iterationDepth == 0 && (uiLayoutRequested || HasDrivenRects)) RequestUiLayout();
    }

    void UpdateComponent(GameObject owner, Component component, float dt)
    {
        // User components can also edit the public object and component lists
        // directly, bypassing structural notifications. Never cache across them.
        updatingCrowd = component is NavAgentComponent or LogicAssetsComponent;
        // These sealed components have no Update behaviour. ScriptRuntime
        // dispatches scripts outside Scene.Update. Keep late Start intact.
        bool inert = component is ColliderComponent or MeshRendererComponent or
            RigidBodyComponent or ScriptComponent or LodGroupComponent;
        if (inert && component.Started) return;
        if (component is NavAgentComponent && iterationDepth == 1) shareNavigation = true;
        else if (shareNavigation && !inert && component is not AnimatorComponent { InertUpdate: true })
            EndNavigationBatch();
        if (!updatingCrowd && crowd is { Ready: true } &&
            (component is VisualLogicComponent || component.GetType().Assembly != typeof(Scene).Assembly))
            crowd.Clear();

        // Also covers behaviours attached or enabled after play began.
        if (!component.Started)
        {
            component.Started = true;
            component.Start(owner);
            if (!component.Enabled || !owner.ActiveInHierarchy || !owner.Components.Contains(component)) return;
        }
        if (component is FabricComponent) Fabrics ??= new();
        if(component is AnimatorComponent visual)
        {
            visual.PoseInterval=0;
            if(!visual.FullRatePose && owner.Get<LodGroupComponent>() is {Enabled:true} lod &&
                (animationEye??=World.FindMainCamera(this)?.WorldPosition) is {} eye)
            {
                float distance=Vector3.DistanceSquared(eye,owner.WorldPosition);
                if(lod.FarDistance>0 && distance>=lod.FarDistance*lod.FarDistance)visual.PoseInterval=1f/12;
                else if(lod.MediumDistance>0 && distance>=lod.MediumDistance*lod.MediumDistance)visual.PoseInterval=1f/24;
            }
            if (visual.InertUpdate) return;
        }
        if (MeasureAnimation && component is AnimatorComponent)
        {
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            component.Update(owner, dt);
            AnimationTicks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
        }
        else if (component is SuspendedMotionComponent suspended) suspended.Advance(this,owner,dt);
        else if (component is WaterFloatComponent floater) floater.Advance(this,owner,dt);
        else component.Update(owner, dt);
    }

    public Scene Clone()
    {
        var copy = new Scene { Name = Name, SunIntensity = SunIntensity, Shadows = Shadows, SourcePath = SourcePath,
            Direction = Direction };
        CloneInto(copy, Objects, null);
        return copy;
    }
}

public enum SceneViewMode { Lit, Unlit, WorldNormal, Roughness, Metallic, MaterialOcclusion, Emissive, ShadowCascades, ProbeInfluence,
    LightOverlap, TransparentLayers, ReflectionHits, MotionVectors, TemporalHistory, ReactiveMask }

public sealed record RenderFrame(int Width, int Height, Matrix4x4 View, Matrix4x4 Projection,
    Vector3 CameraPosition, Vector3 SunDirection, float SunIntensity, float Time, bool Shadows,
    bool Wireframe, bool Grid, GameObject? Selected)
{
    public SceneViewMode ViewMode { get; init; }
    public int CullingMask { get; init; } = -1;
    /// <summary>Return straight-alpha BGRA for compositing over an editor background.
    /// The environment still contributes light and reflections.</summary>
    public bool TransparentBackground { get; init; }
    /// <summary>Toon stroke radius in render-target pixels (1 to 4). Scale with supersampling.</summary>
    public int ToonOutlineWidth { get; init; } = 1;
    public IReadOnlyCollection<GameObject>? Selection { get; init; }
    /// <summary>Use this lens's background settings when previewing a specific scene camera.</summary>
    public GameObject? CameraOverride { get; init; }
    public string? AssetRoot { get; init; }
    /// <summary>Optional project settings for this camera. Null uses the renderer's pipeline defaults.</summary>
    public RenderPipelineAsset? Pipeline { get; init; }
}

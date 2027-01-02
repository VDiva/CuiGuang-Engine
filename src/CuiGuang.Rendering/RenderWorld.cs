using System.Numerics;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using CuiGuang.Core;

namespace CuiGuang.Rendering;

/// <summary>Latest view. Transform and normal counts are per mesh owner, not per submesh.</summary>
public readonly record struct RenderEcsStats(int Entities, int TransformUpdates, int NormalUpdates,
    int InstancedObjects, int DrawCalls)
{
    public int PoseUploads { get; init; }
    public long PoseUploadBytes { get; init; }
    public int LocalShadowTests { get; init; }
    public int InstanceUploads { get; init; }
    public long AtlasBytes { get; init; }
    public int CaptureUpdates { get; init; }
    public double SceneSyncMs { get; init; }
    public double VisibilityMs { get; init; }
    public double SortMs { get; init; }
    public double ShadowCandidatesMs { get; init; }
    public double InstanceUploadMs { get; init; }
    public int ShadowCandidates { get; init; }
    public int StaticInstanceReuses { get; init; }
    public int InstanceUploadBytes { get; init; }
    public int ShadowInstanceUploadBytes { get; init; }
    public bool OpaqueSortReused { get; init; }
    public bool StaticViewReused { get; init; }
}

public sealed partial class Renderer
{
    // A renderer may alternate between unrelated scenes (or thread-owned snapshots).
    // Never transfer references from a live scene to a snapshot or pin a closed scene.
    readonly ConditionalWeakTable<Scene, RenderWorld> renderWorlds = new();
    int entityCount, transformUpdates, normalUpdates;
    long syncTicks, visibilityTicks, sortTicks, candidateTicks, instanceTicks;
    int shadowCandidates, staticInstanceReuses, instanceUploadBytes, shadowInstanceUploadBytes;
    bool opaqueSortReused;
    static double Milliseconds(long ticks) => ticks * 1000d / Stopwatch.Frequency;
    long StartMeasure() => EnableGpuProfiling ? Stopwatch.GetTimestamp() : 0;
    static long Elapsed(long start) => start == 0 ? 0 : Stopwatch.GetTimestamp() - start;
    RenderWorld _activeWorld = null!;
    public RenderEcsStats RenderStats => new(entityCount, transformUpdates, normalUpdates, InstancedObjects, DrawCalls)
    {
        PoseUploads = _poseUploads, PoseUploadBytes = _poseUploadBytes, LocalShadowTests = _localShadowTests,
        InstanceUploads = _instanceUploads, AtlasBytes = _atlasCache.Bytes, CaptureUpdates = LastCaptureUpdates,
        SceneSyncMs = Milliseconds(syncTicks), VisibilityMs = Milliseconds(visibilityTicks),
        SortMs = Milliseconds(sortTicks), ShadowCandidatesMs = Milliseconds(candidateTicks),
        InstanceUploadMs = Milliseconds(instanceTicks), ShadowCandidates = shadowCandidates,
        StaticInstanceReuses = staticInstanceReuses, InstanceUploadBytes = instanceUploadBytes,
        ShadowInstanceUploadBytes = shadowInstanceUploadBytes, OpaqueSortReused = opaqueSortReused,
        StaticViewReused = staticViewReused
    };

    // The stable identity is the GameObject, shared with its script attachments. Row
    // indices are private to this view. Never keep GPU resources in an entity column.
    sealed class RenderWorld
    {
        enum Role : byte { Ignore, Renderer, Animator, Lod, Extra, Post, Quality, Capture, Display, Hud, Video }

        // Filled during the one pass that must already check mutable public component
        // lists. View-specific features visit only owners that can contribute.
        public readonly List<GameObject> PostOwners = [], QualityOwners = [], CaptureOwners = [], DisplayOwners = [];
        public readonly List<(GameObject Owner,HudComponent Hud)> HudItems = [];
        public readonly List<(GameObject Owner,Component Clip)> VideoItems = [];

        struct Source
        {
            public Component Value;
            public Role Role;
        }

        public struct Entity
        {
            public GameObject Owner;
            public int First, Count;
            public LodGroupComponent? Lod;
            public bool Animated, CastShadows, DrawMesh;
        }

        public struct TransformData
        {
            public Matrix4x4 World, Normal;
            public ulong Revision;
            public bool Invertible, Valid;
        }

        Source[] sources = [];
        Component[] extras = [];
        Entity[] entities = [];
        TransformData[] transforms = [];
        int sourceCount, extraCount, count;

        public ReadOnlySpan<Component> Extras(in Entity entity) => extras.AsSpan(entity.First, entity.Count);
        public ReadOnlySpan<Entity> Entities => entities.AsSpan(0,count);
        public ref readonly TransformData Transform(int index) => ref transforms[index];

        // Public lists allow direct index replacement, sorting and Add/Remove without
        // notifying Scene. A reference check catches even same-length edits. Cache
        // only the component's role, never mutable values such as Enabled or an LOD.
        static Role Identify(Component component) => component switch
        {
            MeshRendererComponent => Role.Renderer,
            AnimatorComponent => Role.Animator,
            LodGroupComponent => Role.Lod,
            PostProcessVolumeComponent => Role.Post,
            LocalFogVolumeComponent or LensFlareComponent or SkyAtmosphereComponent => Role.Quality,
            SceneCaptureComponent => Role.Capture,
            CaptureDisplayComponent => Role.Display,
            HudComponent => Role.Hud,
            VideoPlayerComponent or Stage2DComponent => Role.Video,
            RadianceComponent or LocalLightComponent or LightComponent or LightVolumeComponent or RopeComponent or Graphic2DComponent or VisualComponent => Role.Extra,
            _ => Role.Ignore
        };

        static void Grow<T>(ref T[] array, int size)
        {
            if (size > array.Length) Array.Resize(ref array, Math.Max(size, Math.Max(32, array.Length * 2)));
        }

        public void Sync(Scene scene, AtlasCache cache, int mask, out int updated, out int normals)
        {
            updated = normals = 0;
            PostOwners.Clear();
            QualityOwners.Clear();
            CaptureOwners.Clear();
            DisplayOwners.Clear();
            HudItems.Clear();
            VideoItems.Clear();
            int componentIndex = 0, extra = 0, index = 0;
            foreach (var owner in CollectionsMarshal.AsSpan(scene.Objects))
            {
                if (!owner.ActiveInHierarchy) continue;
                // The public lists may change without a scene notification. Only
                // skip the slot if it still describes a plain mesh at this index.
                if (owner.Components.Count == 0 && owner.Meshes.Count != 0 && index < count)
                {
                    ref readonly var prior = ref entities[index];
                    if (ReferenceEquals(prior.Owner, owner) && prior.DrawMesh && prior.CastShadows &&
                        !prior.Animated && prior.Lod == null && prior.Count == 0 && prior.First == extra &&
                        transforms[index].Valid && transforms[index].Revision == owner.WorldRevision)
                    {
                        index++;
                        continue;
                    }
                }
                var components = CollectionsMarshal.AsSpan(owner.Components);
                Grow(ref sources, componentIndex + components.Length);
                var entity = new Entity { Owner = owner, First = extra, CastShadows = true, DrawMesh = owner.Meshes.Count != 0 };
                int added = 0;
                foreach (var component in components)
                {
                    ref var source = ref sources[componentIndex++];
                    bool changed = !ReferenceEquals(source.Value, component);
                    if (changed)
                    {
                        source.Value = component;
                        source.Role = Identify(component);
                    }
                    switch (source.Role)
                    {
                        case Role.Post:
                            if ((added & 1) == 0) { PostOwners.Add(owner); added |= 1; }
                            break;
                        case Role.Quality:
                            if ((added & 2) == 0) { QualityOwners.Add(owner); added |= 2; }
                            break;
                        case Role.Capture:
                            if ((added & 4) == 0) { CaptureOwners.Add(owner); added |= 4; }
                            break;
                        case Role.Display:
                            if ((added & 8) == 0) { DisplayOwners.Add(owner); added |= 8; }
                            break;
                        case Role.Hud:
                            HudItems.Add((owner,(HudComponent)component));
                            break;
                        case Role.Video:
                            VideoItems.Add((owner,component));
                            break;
                        case Role.Renderer:
                            entity.DrawMesh &= component.Enabled;
                            entity.CastShadows &= ((MeshRendererComponent)component).CastShadows;
                            break;
                        case Role.Lod:
                            if (component.Enabled) entity.Lod = (LodGroupComponent)component;
                            break;
                        case Role.Animator:
                            entity.Animated |= component.Enabled && ((AnimatorComponent)component).Data.Length != 0;
                            break;
                        case Role.Extra:
                            if (!component.Enabled || component is LightComponent { Kind: LightKind.Directional } ||
                                component is RopeComponent rope && (!rope.Attached || !(rope.RopeRadius > 0))) break;
                            if (changed && (mask & (1 << owner.Layer)) != 0) cache.Prefetch(component);
                            Grow(ref extras, extra + 1);
                            extras[extra++] = component;
                            break;
                    }
                }
                entity.Count = extra - entity.First;
                if (!entity.DrawMesh && entity.Count == 0) continue;
                Grow(ref entities, index + 1);
                Grow(ref transforms, index + 1);
                ref var data = ref transforms[index];
                if (!ReferenceEquals(entities[index].Owner, owner)) data.Valid = false;
                if (entity.DrawMesh && (!data.Valid || data.Revision != owner.WorldRevision))
                {
                    var world = owner.World;
                    updated++;
                    // Only the linear part transforms a normal. Translating an entire
                    // swarm must not cause a matrix inversion per agent every frame.
                    if (!data.Valid || !SameBasis(in data.World, in world))
                    {
                        normals++;
                        var linear = world;
                        linear.Translation = Vector3.Zero;
                        data.Invertible = Matrix4x4.Invert(linear, out var inverse);
                        data.Normal = Matrix4x4.Transpose(inverse);
                    }
                    data.World = world;
                    data.Revision = owner.WorldRevision;
                    data.Valid = true;
                }
                entities[index++] = entity;
            }
            if (sourceCount > componentIndex) Array.Clear(sources, componentIndex, sourceCount - componentIndex);
            if (extraCount > extra) Array.Clear(extras, extra, extraCount - extra);
            if (count > index) Array.Clear(entities, index, count - index);
            sourceCount = componentIndex;
            extraCount = extra;
            count = index;
        }

        static bool SameBasis(in Matrix4x4 a, in Matrix4x4 b) =>
            a.M11 == b.M11 && a.M12 == b.M12 && a.M13 == b.M13 &&
            a.M21 == b.M21 && a.M22 == b.M22 && a.M23 == b.M23 &&
            a.M31 == b.M31 && a.M32 == b.M32 && a.M33 == b.M33;
    }
}

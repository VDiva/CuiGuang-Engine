using System.Runtime.InteropServices;

namespace CuiGuang.Core;

public sealed partial class Physics
{
    internal void CopyLayerMasks(int[] destination) => layerMasks.CopyTo(destination,0);
}

public partial class Scene
{
    // Keep camera history across alternating render buffers without retaining a live scene.
    internal object ViewHistoryKey = new();
    // The render thread has no access to the live session's scene ownership map.
    internal (GameObject? Camera, GameObject? Sun)? CapturedView;
    internal int[]? CapturedLayerMasks;
    internal bool WaterLayersInteract(int first,int second) => CapturedLayerMasks != null
        ? (CapturedLayerMasks[first] & (1 << second)) == 0
        : PlaySession.Current is not { } game || game.Scene != this || game.Physics.GetLayerCollision(first,second);
}

public partial class GameObject
{
    // Snapshot buffers alternate. A per-instance number lets the render thread
    // match a rigid body across buffers without keeping its live owner alive.
    // Cloning an object allocates a new number, even when its mesh is shared.
    static long nextRenderIdentity;
    internal long RenderIdentity = Interlocked.Increment(ref nextRenderIdentity);
}

/// <summary>Mutable frame storage with one owner at a time. Meshes and texture pixels are immutable.</summary>
public sealed class RenderSnapshot
{
    public Scene Scene { get; } = new();
    Dictionary<GameObject,GameObject> copies = [], previous = [];
    readonly record struct Row(GameObject Owner, GameObject Copy, GameObject? Parent, GameObject? CopyParent);
    readonly List<Row> rows = [];

    public void Capture(Scene source)
    {
        if (ReferenceEquals(source, Scene)) throw new ArgumentException("Cannot capture a snapshot into itself.", nameof(source));
        if (!MatchesHierarchy(source)) RebuildHierarchy(source);
        Scene.ViewHistoryKey = source.ViewHistoryKey;
        Scene.Shadows = source.Shadows;
        Scene.SunIntensity = source.SunIntensity;
        if (source.CapturedLayerMasks is { } masks)
            masks.CopyTo(Scene.CapturedLayerMasks ??= new int[32],0);
        else if (PlaySession.Current is { } session && session.Scene == source)
            session.Physics.CopyLayerMasks(Scene.CapturedLayerMasks ??= new int[32]);
        else Scene.CapturedLayerMasks = null;
        bool hasPersistentRoots = false;
        foreach (ref readonly var row in CollectionsMarshal.AsSpan(rows))
        {
            var o = row.Owner;
            var copy = row.Copy;
            if (o.Persistent && o.Parent == null) hasPersistentRoots = true;
            copy.RenderIdentity = o.RenderIdentity;
            copy.Name = o.Name;
            copy.Source = o.Source;
            copy.Layer = o.Layer;
            copy.Position = o.Position; copy.Scale = o.Scale;
            if (copy.LocalRotation != o.LocalRotation) copy.LocalRotation = o.LocalRotation;
            copy.Enabled = o.Enabled; copy.Tint = o.Tint;
            copy.Metallic = o.Metallic; copy.Roughness = o.Roughness;
            CopyMaterials(o, copy);
            CopyMeshes(o.Meshes,copy.Meshes);
            CopyComponents(source, o, copy);
        }
        Scene.CapturedView = null;
        if (source.CapturedView.HasValue || PlaySession.Current is { Scenes: { } scenes } play &&
            play.Scene == source && (hasPersistentRoots || scenes.LoadedScenes.Count > 1))
        {
            var camera = World.FindMainCamera(source);
            var sun = World.FindPrimaryLight(source);
            Scene.CapturedView = (camera == null ? null : copies[camera], sun == null ? null : copies[sun]);
        }
    }

    // Either public list can change in place without a structure notification.
    // Verify both ends of each mapping, including parent edits and same-size swaps.
    bool MatchesHierarchy(Scene source)
    {
        var owners = CollectionsMarshal.AsSpan(source.Objects);
        var targets = CollectionsMarshal.AsSpan(Scene.Objects);
        var cache = CollectionsMarshal.AsSpan(rows);
        if (cache.Length != owners.Length || cache.Length != targets.Length) return false;
        for (int i=0;i<cache.Length;i++)
        {
            ref readonly var row = ref cache[i];
            if (!ReferenceEquals(row.Owner,owners[i]) || !ReferenceEquals(row.Copy,targets[i]) ||
                !ReferenceEquals(row.Owner.Parent,row.Parent) || !ReferenceEquals(row.Copy.Parent,row.CopyParent))
                return false;
        }
        return true;
    }

    void RebuildHierarchy(Scene source)
    {
        (copies, previous) = (previous, copies);
        copies.Clear();
        rows.Clear();
        Scene.Objects.Clear();
        foreach (var o in source.Objects)
        {
            if (!previous.Remove(o, out var copy)) copy = new GameObject(o.Name);
            copies.Add(o, copy);
            Scene.Objects.Add(copy);
        }
        // Parent pointers also maintain Children. Drop obsolete links before
        // reconnecting, including children removed while their parent survives.
        foreach (var retired in previous.Values) retired.Parent = null;
        previous.Clear();
        for (int i=0; i<source.Objects.Count; i++)
        {
            var old = Scene.Objects[i].Parent;
            if (old != null && (source.Objects[i].Parent is not { } next || old != copies[next]))
                Scene.Objects[i].Parent = null;
        }
        for (int i=0; i<source.Objects.Count; i++)
        {
            var o = source.Objects[i];
            var copy = Scene.Objects[i];
            if (o.Parent is { } parent) copy.Parent = copies[parent];
            rows.Add(new(o,copy,o.Parent,copy.Parent));
        }
    }

    static void CopyMeshes(List<Mesh> source, List<Mesh> target)
    {
        for (int i=0; i<source.Count; i++)
        {
            var mesh = source[i];
            mesh.FreezeForRender();
            if (i == target.Count) target.Add(mesh);
            else if (!ReferenceEquals(target[i],mesh)) target[i] = mesh;
        }
        if (target.Count > source.Count) target.RemoveRange(source.Count,target.Count-source.Count);
    }

    static void CopyMaterials(GameObject owner, GameObject copy)
    {
        var source = owner.MaterialSlots;
        if (ReferenceEquals(copy.MaterialSlots, source)) copy.MaterialSlots = [];
        var slots = copy.MaterialSlots;
        if (source.Count == 0) { slots.Clear(); return; }
        foreach (var (index, slot) in source)
        {
            if (slots.TryGetValue(index, out var cached) && !ReferenceEquals(cached, slot))
                cached.CopySnapshotState(slot);
            else slots[index] = slot.Clone();
        }
        // New slots are already present, so any remaining difference is a removal.
        if (slots.Count != source.Count)
            foreach (var (index, _) in slots)
                if (!source.ContainsKey(index)) slots.Remove(index);
    }

    static void CopyComponents(Scene scene, GameObject owner, GameObject copy)
    {
        if (ReferenceEquals(copy.Components, owner.Components)) copy.Components = [];
        var target = copy.Components;
        int count = 0;
        foreach (var component in owner.Components)
        {
            // Match by position in the filtered output. Public lists may have
            // been reordered or replaced even when their lengths are unchanged.
            var cached = count < target.Count ? target[count] : null;
            if (ReferenceEquals(cached, component)) cached = null;
            Component next;
            if (component is MeshRendererComponent or ColliderComponent or LodGroupComponent or
                LightComponent or PointLightComponent or SpotLightComponent or RectLightComponent or CameraComponent)
                next = CopySimpleComponent(component, cached);
            else if (component is Graphic2DComponent { Enabled: true } graphic)
                next = graphic.RenderCopy(cached);
            else if (component is VisualComponent { Enabled: true } visual)
                next = visual.RenderCopy();
            else if (component is WaterFloatComponent { Enabled: true } floater)
                next = floater.RenderCopy();
            // Resolve additive ownership before leaving the play session.
            else if (component is ClimateComponent { Enabled: true } climate && ClimateComponent.InActiveScene(scene, owner))
                next = climate.RenderCopy();
            else if (component is BakedSurfaceComponent or BakedProbesComponent or EnvironmentComponent or LocalLightComponent
                or PostProcessVolumeComponent or ReflectionProbeComponent or LightProbeVolumeComponent
                or RadianceComponent or LayeredMaterialComponent or LocalFogVolumeComponent or LensFlareComponent or SkyAtmosphereComponent
                or SceneCaptureComponent or CaptureDisplayComponent or HighlightComponent
                or RopeComponent or CameraProjectionComponent or WaterFlowComponent or WaterReflectionComponent)
                next = component.Clone();
            else if (component is AnimatorComponent { Enabled: true, Data.Length: > 0 } active)
            {
                // The immutable mesh carries the pose. Only the CPU-stream
                // fallback needs to know that an animator is active.
                var stream = cached as AnimatorComponent ?? new AnimatorComponent();
                if (!ReferenceEquals(stream.Data, active.Data)) stream.Data = active.Data;
                next = stream;
            }
            else continue;
            if (count == target.Count) target.Add(next);
            else if (!ReferenceEquals(next,cached)) target[count] = next;
            count++;
        }
        if (count < target.Count) target.RemoveRange(count, target.Count - count);
    }

    static Component CopySimpleComponent(Component source, Component? cached)
    {
        switch (source, cached)
        {
            case (MeshRendererComponent renderer, MeshRendererComponent dst):
                dst.LightingChannels = renderer.LightingChannels;
                dst.BakeMode = renderer.BakeMode;
                dst.CastShadows = renderer.CastShadows;
                dst.ReceiveShadows = renderer.ReceiveShadows;
                break;
            case (ColliderComponent collider, ColliderComponent dst):
                dst.Shape = collider.Shape;
                dst.Size = collider.Size;
                dst.Center = collider.Center;
                dst.Trigger = collider.Trigger;
                dst.Static = collider.Static;
                dst.Bounce = collider.Bounce;
                break;
            case (LodGroupComponent lod, LodGroupComponent dst):
                dst.VirtualGeometry = lod.VirtualGeometry;
                dst.PixelError = lod.PixelError;
                dst.MediumDistance = lod.MediumDistance;
                dst.FarDistance = lod.FarDistance;
                dst.CullDistance = lod.CullDistance;
                break;
            case (LightComponent light, LightComponent dst):
                dst.LightingChannels = light.LightingChannels;
                dst.AffectTranslucent = light.AffectTranslucent;
                dst.VolumetricScattering = light.VolumetricScattering;
                dst.CastVolumetricShadow = light.CastVolumetricShadow;
                dst.CookieRotationSpeed = light.CookieRotationSpeed;
                dst.CookieScale = light.CookieScale;
                dst.Kind = light.Kind;
                dst.CookiePath = light.CookiePath;
                dst.Cookie = light.Cookie;
                dst.Color = light.Color;
                dst.Intensity = light.Intensity;
                dst.Range = light.Range;
                dst.InnerAngle = light.InnerAngle;
                dst.OuterAngle = light.OuterAngle;
                dst.CastShadows = light.CastShadows;
                break;
            case (LocalLightComponent light, LocalLightComponent dst) when light.GetType() == dst.GetType():
                dst.LightingChannels = light.LightingChannels;
                dst.AffectTranslucent = light.AffectTranslucent;
                dst.VolumetricScattering = light.VolumetricScattering;
                dst.CastVolumetricShadow = light.CastVolumetricShadow;
                dst.TemperatureKelvin = light.TemperatureKelvin;
                dst.IntensityUnit = light.IntensityUnit;
                dst.SourceRadius = light.SourceRadius;
                dst.ShadowPriority = light.ShadowPriority;
                dst.BakeMode = light.BakeMode;
                dst.IesPath = light.IesPath;
                dst.LightGroup = light.LightGroup;
                if (light is RectLightComponent rect && dst is RectLightComponent targetRect)
                {
                    targetRect.Width=rect.Width;
                    targetRect.Height=rect.Height;
                    targetRect.BarnDoorAngle=rect.BarnDoorAngle;
                    targetRect.BarnDoorLength=rect.BarnDoorLength;
                }
                dst.Color = light.Color;
                dst.Intensity = light.Intensity;
                dst.Range = light.Range;
                dst.CastShadows = light.CastShadows;
                if (light is SpotLightComponent spot && dst is SpotLightComponent cone)
                {
                    cone.CookiePath = spot.CookiePath;
                    cone.CookieRotationSpeed = spot.CookieRotationSpeed;
                    cone.CookieScale = spot.CookieScale;
                    cone.Cookie = spot.Cookie;
                    cone.InnerAngle = spot.InnerAngle;
                    cone.OuterAngle = spot.OuterAngle;
                }
                break;
            case (CameraComponent camera, CameraComponent dst):
                dst.CullingMask = camera.CullingMask;
                dst.FieldOfView = camera.FieldOfView;
                dst.NearPlane = camera.NearPlane;
                dst.FarPlane = camera.FarPlane;
                dst.Orthographic = camera.Orthographic;
                dst.OrthographicSize = camera.OrthographicSize;
                dst.Depth = camera.Depth;
                dst.ClearColor = camera.ClearColor;
                dst.SolidBackground = camera.SolidBackground;
                dst.IsMain = camera.IsMain;
                break;
            default:
                return source.Clone();
        }
        cached.CopySnapshotState(source);
        return cached;
    }
}

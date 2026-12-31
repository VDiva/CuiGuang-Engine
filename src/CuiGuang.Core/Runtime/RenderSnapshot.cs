namespace CuiGuang.Core;

public sealed partial class Physics
{
    internal void CopyLayerMasks(int[] destination) => layerMasks.CopyTo(destination,0);
}

public partial class Scene
{
    // The render thread has no access to the live session's scene ownership map.
    internal (GameObject? Camera, GameObject? Sun)? CapturedView;
    internal int[]? CapturedLayerMasks;
    internal bool WaterLayersInteract(int first,int second) => CapturedLayerMasks != null
        ? (CapturedLayerMasks[first] & (1 << second)) == 0
        : PlaySession.Current is not { } game || game.Scene != this || game.Physics.GetLayerCollision(first,second);
}

/// <summary>Mutable frame storage with one owner at a time. Meshes and texture pixels are immutable.</summary>
public sealed class RenderSnapshot
{
    public Scene Scene { get; } = new();
    Dictionary<GameObject,GameObject> copies = [], previous = [];
    public void Capture(Scene source)
    {
        if (ReferenceEquals(source, Scene)) throw new ArgumentException("Cannot capture a snapshot into itself.", nameof(source));
        (copies, previous) = (previous, copies);
        copies.Clear();
        Scene.Objects.Clear();
        Scene.Shadows = source.Shadows;
        Scene.SunIntensity = source.SunIntensity;
        if (source.CapturedLayerMasks is { } masks)
            masks.CopyTo(Scene.CapturedLayerMasks ??= new int[32],0);
        else if (PlaySession.Current is { } session && session.Scene == source)
            session.Physics.CopyLayerMasks(Scene.CapturedLayerMasks ??= new int[32]);
        else Scene.CapturedLayerMasks = null;
        bool hasPersistentRoots = false;
        foreach (var o in source.Objects)
        {
            if (o.Persistent && o.Parent == null) hasPersistentRoots = true;
            if (!previous.Remove(o, out var copy)) copy = new GameObject(o.Name);
            copies.Add(o, copy);
            copy.Name = o.Name;
            copy.Source = o.Source;
            copy.Layer = o.Layer;
            copy.Position = o.Position; copy.Scale = o.Scale;
            if (copy.LocalRotation != o.LocalRotation) copy.LocalRotation = o.LocalRotation;
            copy.Enabled = o.Enabled; copy.Tint = o.Tint;
            copy.Metallic = o.Metallic; copy.Roughness = o.Roughness;
            CopyMaterials(o, copy);
            copy.Meshes.Clear();
            foreach (var mesh in o.Meshes)
            {
                mesh.FreezeForRender();
                copy.Meshes.Add(mesh);
            }
            CopyComponents(source, o, copy);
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
            if (source.Objects[i].Parent is { } parent) Scene.Objects[i].Parent = copies[parent];
        Scene.CapturedView = null;
        if (source.CapturedView.HasValue || PlaySession.Current is { Scenes: { } scenes } play &&
            play.Scene == source && (hasPersistentRoots || scenes.LoadedScenes.Count > 1))
        {
            var camera = World.FindMainCamera(source);
            var sun = World.FindPrimaryLight(source);
            Scene.CapturedView = (camera == null ? null : copies[camera], sun == null ? null : copies[sun]);
        }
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
            if (component is Graphic2DComponent { Enabled: true } graphic)
                next = graphic.RenderCopy();
            // Resolve additive ownership before leaving the play session.
            else if (component is ClimateComponent { Enabled: true } climate && ClimateComponent.InActiveScene(scene, owner))
                next = climate.RenderCopy();
            else if (component is MeshRendererComponent or ColliderComponent or LodGroupComponent)
                next = CopySimpleComponent(component, cached);
            else if (component is BakedSurfaceComponent or BakedProbesComponent or EnvironmentComponent or LocalLightComponent or LightComponent
                or CameraComponent or RopeComponent or CameraProjectionComponent or WaterFlowComponent)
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
            else target[count] = next;
            count++;
        }
        if (count < target.Count) target.RemoveRange(count, target.Count - count);
    }

    static Component CopySimpleComponent(Component source, Component? cached)
    {
        switch (source, cached)
        {
            case (MeshRendererComponent renderer, MeshRendererComponent dst):
                dst.CastShadows = renderer.CastShadows;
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
            default:
                return source.Clone();
        }
        cached.CopySnapshotState(source);
        return cached;
    }
}

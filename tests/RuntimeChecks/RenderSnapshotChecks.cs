using System.Numerics;
using CuiGuang.Core;

static class RenderSnapshotChecks
{
    public static void Run(Action<bool, string> check)
    {
        var scene = new Scene();
        var owner = new GameObject("renderable");
        scene.Objects.Add(owner);
        owner.Components = [new MeshRendererComponent(), new ColliderComponent(), new LodGroupComponent()];
        owner.MaterialSlots[0] = new();
        var shot = new RenderSnapshot();
        shot.Capture(scene);
        var copy = shot.Scene.Objects.Single();
        var components = copy.Components.ToArray();
        var slot = copy.MaterialSlots[0];

        var renderer = new MeshRendererComponent { CastShadows = false };
        var collider = new ColliderComponent { Shape = CollisionShape.Sphere, Size = new(2), Center = Vector3.UnitZ,
            Static = true, Trigger = true, Bounce = .7f };
        var lod = new LodGroupComponent { VirtualGeometry = true, PixelError = 2, MediumDistance = 12,
            FarDistance = 35, CullDistance = 120 };
        Component[] visible = [renderer, collider, lod];
        foreach (var component in visible)
        {
            component.Enabled = false;
            typeof(Component).GetProperty(nameof(Component.ScriptId))!.SetValue(component, "id");
            typeof(Component).GetProperty(nameof(Component.CollaborationId))!.SetValue(component, Guid.NewGuid());
            typeof(Component).GetProperty(nameof(Component.PrefabComponentId))!.SetValue(component, Guid.NewGuid());
        }
        owner.Components = [new RotateComponent(), .. visible];
        var original = new TextureMap("orm", 1, 1, [10, 20, 30, 255]);
        var graph = new SurfaceGraph { Nodes = [new() { Id = 1 }], TintOutput = true, Output = 1, MetallicInput = 1 };
        var material = owner.MaterialSlots[0] = graph.BuildSlot(new()
        {
            Surface = new() { Model = SurfaceModel.Stone }, AlphaMode = MaterialAlphaMode.Mask, AlphaCutoff = .2f,
            DoubleSided = false, Tiling = new(2), Offset = new(.1f), NormalStrength = .6f, Orm = original,
            Albedo = original with { Name = "color" }, Normal = original with { Name = "normal" }
        });
        shot.Capture(scene);
        check(slot == copy.MaterialSlots[0] && components.SequenceEqual(copy.Components) &&
            Refreshed(material, slot) && visible.Zip(components).All(pair => Refreshed(pair.First, pair.Second)),
            "render snapshot updates every material and component property in reused storage");
        graph.MetallicInput = 0;
        check(ReferenceEquals(graph.BuildSlot(slot).Orm, original), "snapshot preserves the original material graph texture");

        collider.Bounce = .1f;
        material.Tint = null;
        check(((ColliderComponent)components[1]).Bounce == .7f && slot.Tint != null, "snapshot isolates live edits");
        slot.Roughness = .99f;
        owner.Components = [lod, collider, new ColliderComponent { Bounce = .3f }];
        shot.Capture(scene);
        check(copy.Components is [LodGroupComponent, ColliderComponent { Bounce: .1f }, ColliderComponent { Bounce: .3f }]
            && slot.Tint == null && slot.Roughness == material.Roughness && slot.Roughness != .99f,
            "same-length component replacement, duplicate types and mutable slot refresh");
        owner.Components = [renderer];
        owner.MaterialSlots = new() { [2] = material };
        shot.Capture(scene);
        check(copy.Components is [MeshRendererComponent] && copy.MaterialSlots.Count == 1 &&
            copy.MaterialSlots[2] != material, "removed components and replaced slot keys leave no stale entries");
    }

    // Keep the fixture exhaustive when new writable properties are introduced.
    static bool Refreshed(object source, object copy)
    {
        var defaults = Activator.CreateInstance(source.GetType());
        foreach (var p in source.GetType().GetProperties().Where(p => p.CanWrite))
        {
            var value = p.GetValue(source);
            if (Equals(value, p.GetValue(defaults))) throw new Exception($"Exercise {source.GetType().Name}.{p.Name} in snapshot checks");
            if (!Equals(value, p.GetValue(copy))) return false;
        }
        return !ReferenceEquals(source, copy);
    }
}

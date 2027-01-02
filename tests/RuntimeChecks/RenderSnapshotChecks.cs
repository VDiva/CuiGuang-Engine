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

        var renderer = new MeshRendererComponent { CastShadows = false, ReceiveShadows = false,
            LightingChannels = 5, BakeMode = LightBakeMode.Movable };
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
        var finish = new MaterialFinish(ClearCoat:.7f, CoatRoughness:.25f, Sheen:.4f, Anisotropy:-.3f,
            Subsurface:.2f, HeightScale:.02f, Wetness:.3f, Snow:.1f, Height:original with { Name = "height" })
            { FiberScatter = .6f };
        var graph = new SurfaceGraph { Nodes = [new() { Id = 1 }], TintOutput = true, Output = 1, MetallicInput = 1 };
        var material = owner.MaterialSlots[0] = graph.BuildSlot(new()
        {
            Surface = new() { Model = SurfaceModel.Stone }, AlphaMode = MaterialAlphaMode.Mask, AlphaCutoff = .2f,
            Toon = new(ToonMaterialKind.Metal, Step: .7f), Finish = finish,
            DoubleSided = false, Tiling = new(2), Offset = new(.1f), NormalStrength = .6f, Orm = original,
            Albedo = original with { Name = "color" }, Normal = original with { Name = "normal" }
        });
        material.Shader = graph.CompileShader();
        material.SecondaryUV = [Vector2.UnitX];
        material.UseSecondaryUV = MaterialSlot.SecondaryMaps.Occlusion;
        material.Animation = new SurfaceAnimation(Vector2.UnitY);
        material.EmissionMap = original with { Name = "emission" };
        material.Emission = .3f;
        shot.Capture(scene);
        check(slot == copy.MaterialSlots[0] && components.SequenceEqual(copy.Components) &&
            Refreshed(material, slot) && visible.Zip(components).All(pair => Refreshed(pair.First, pair.Second)),
            "render snapshot updates every material and component property in reused storage");
        graph.MetallicInput = 0;
        check(ReferenceEquals(graph.BuildSlot(slot).Orm, original), "snapshot preserves the original material graph texture");

        collider.Bounce = .1f;
        material.Tint = null;
        material.Finish = null;
        check(((ColliderComponent)components[1]).Bounce == .7f && slot.Tint != null &&
            slot.Finish == finish && ReferenceEquals(slot.Finish.Height, finish.Height), "snapshot isolates live edits");
        slot.Roughness = .99f;
        owner.Components = [lod, collider, new ColliderComponent { Bounce = .3f }];
        shot.Capture(scene);
        check(copy.Components is [LodGroupComponent, ColliderComponent { Bounce: .1f }, ColliderComponent { Bounce: .3f }]
            && slot.Tint == null && slot.Finish == null && slot.Roughness == material.Roughness && slot.Roughness != .99f,
            "same-length component replacement, duplicate types and mutable slot refresh");
        owner.Components = [renderer];
        owner.MaterialSlots = new() { [2] = material };
        shot.Capture(scene);
        check(copy.Components is [MeshRendererComponent] && copy.MaterialSlots.Count == 1 &&
            copy.MaterialSlots[2] != material, "removed components and replaced slot keys leave no stale entries");

        owner.Components = [new CameraComponent(), new LightComponent(), new PointLightComponent(), new SpotLightComponent(),
            new RectLightComponent()];
        shot.Capture(scene);
        var lightCopies = copy.Components.ToArray();
        owner.Components = [
            new CameraComponent { CullingMask=7, FieldOfView=35, NearPlane=.1f, FarPlane=500,
                Orthographic=true, OrthographicSize=10, Depth=2, ClearColor=Vector4.One, SolidBackground=true, IsMain=false },
            new LightComponent { Kind=LightKind.Spot, Color=Vector3.UnitX, Range=6, Intensity=3,
                InnerAngle=12, OuterAngle=33, CastShadows=false, CookiePath="cookie", Cookie=original,
                LightingChannels=2, AffectTranslucent=false, VolumetricScattering=.3f,
                CastVolumetricShadow=false, CookieRotationSpeed=15, CookieScale=2 },
            new PointLightComponent { Color=Vector3.UnitY, Range=7, Intensity=3, CastShadows=true },
            new SpotLightComponent { Color=Vector3.UnitZ, Range=6, Intensity=5, InnerAngle=18, OuterAngle=32,
                CastShadows=true, CookiePath="spot", Cookie=original, CookieRotationSpeed=-20, CookieScale=.5f },
            new RectLightComponent { Color=Vector3.One, Range=14, Intensity=6, CastShadows=true,
                Width=3, Height=2, BarnDoorAngle=35, BarnDoorLength=.4f }
        ];
        foreach (var component in owner.Components)
        {
            if (component is LocalLightComponent light)
            {
                light.LightingChannels = 6;
                light.AffectTranslucent = false;
                light.VolumetricScattering = .5f;
                light.CastVolumetricShadow = false;
                light.TemperatureKelvin = 4800;
                light.IntensityUnit = LightIntensityUnit.Lumen;
                light.SourceRadius = .2f;
                light.ShadowPriority = 3;
                light.BakeMode = LightBakeMode.Stationary;
                light.IesPath = "profile.ies";
                light.LightGroup = "stage";
            }
            component.Enabled = false;
            typeof(Component).GetProperty(nameof(Component.ScriptId))!.SetValue(component, "id");
            typeof(Component).GetProperty(nameof(Component.CollaborationId))!.SetValue(component, Guid.NewGuid());
            typeof(Component).GetProperty(nameof(Component.PrefabComponentId))!.SetValue(component, Guid.NewGuid());
        }
        shot.Capture(scene);
        check(lightCopies.SequenceEqual(copy.Components) &&
            owner.Components.Zip(lightCopies).All(pair => Refreshed(pair.First,pair.Second)),
            "snapshot reuses lights and cameras while refreshing all properties");
        ((CameraComponent)owner.Components[0]).SolidBackground = false;
        ((RectLightComponent)owner.Components[4]).Width = 4;
        check(((RectLightComponent)lightCopies[4]).Width == 3, "rectangular light snapshot isolates edits");
        (owner.Components[2],owner.Components[3]) = (owner.Components[3],owner.Components[2]);
        shot.Capture(scene);
        check(copy.Components is [CameraComponent { SolidBackground:false }, LightComponent, SpotLightComponent,
            PointLightComponent, RectLightComponent { Width: 4 }] && copy.Components[4] == lightCopies[4],
            "snapshot respects camera clear overrides and light type changes");

        owner.Components = [new SpriteRendererComponent()];
        shot.Capture(scene);
        var spriteCopy = (SpriteRendererComponent)copy.Components.Single();
        var sprite = new SpriteRendererComponent
        {
            Texture="frame", NormalTexture="normal", Unlit=true, AtlasColumns=4, AtlasRows=2, SortingOrder=5,
            Tint=Vector4.UnitY, Width=4, Height=2, FlipX=true, FlipY=true, Frame=2, FrameCount=3,
            FramesPerSecond=10, Loop=false, FrameSequence="1:0.1,7:0.1,3"
        };
        owner.Components = [sprite];
        sprite.Update(owner,.14f);
        shot.Capture(scene);
        check(copy.Components.Single()==spriteCopy && spriteCopy.CurrentFrame==7 &&
            typeof(SpriteRendererComponent).GetProperties().All(p => Equals(p.GetValue(sprite),p.GetValue(spriteCopy))),
            "reused sprite snapshot keeps animation cursor and all public fields");
        sprite.FrameSequence = "2,3";
        spriteCopy.Update(copy,.07f);
        check(spriteCopy.CurrentFrame==3 && sprite.CurrentFrame==2, "sprite snapshot retains elapsed time and an isolated sequence");
        shot.Capture(scene);
        check(spriteCopy.CurrentFrame==2 && spriteCopy.FrameSequence=="2,3", "sprite snapshot notices sequence edits");
        sprite.Enabled=false;
        shot.Capture(scene);
        check(copy.Components.Count==0,"snapshot drops disabled sprites");

        var a = new GameObject("Parent A");
        var b = new GameObject("Parent B");
        scene.Objects.AddRange([a,b]);
        check(scene.Reparent(owner,a,keepWorld:false), "attach source parent");
        var mesh = World.Primitive("立方体").Meshes[0];
        owner.Meshes.Add(mesh);
        shot.Capture(scene);
        var ca = shot.Scene.Objects[1];
        var cb = shot.Scene.Objects[2];
        check(copy.Parent == ca && ca.Children.Single() == copy && copy.Meshes.Single() == mesh, "snapshot maps parents and meshes");
        check(scene.Reparent(owner,b,keepWorld:false), "change source parent");
        shot.Capture(scene);
        check(copy.Parent == cb && cb.Children.Single() == copy && ca.Children.Count == 0,
            "snapshot notices reparenting with unchanged object order");
        check(shot.Scene.Reparent(copy,ca,keepWorld:false), "edit copied hierarchy");
        check(owner.Parent == b && b.Children.Single() == owner && a.Children.Count == 0,
            "editing the snapshot hierarchy keeps source child lists isolated");
        shot.Capture(scene);
        check(copy.Parent == cb && cb.Children.Single() == copy && ca.Children.Count == 0,
            "snapshot restores edited copy parent links");
        var other = World.Primitive("立方体").Meshes[0];
        owner.Meshes[0] = other;
        a.Position = Vector3.UnitZ;
        shot.Capture(scene);
        check(copy.Meshes.Single() == other && ca.Position == a.Position, "stable hierarchy still refreshes meshes and transforms");
        (scene.Objects[1],scene.Objects[2]) = (b,a);
        shot.Capture(scene);
        check(shot.Scene.Objects.SequenceEqual([copy,cb,ca]), "snapshot preserves identities on same-size owner reorder");
        shot.Scene.Objects.Clear();
        shot.Capture(scene);
        check(shot.Scene.Objects.SequenceEqual([copy,cb,ca]), "snapshot restores an independently changed output list");
        scene.Objects[0] = new GameObject("Replacement");
        check(scene.Reparent(scene.Objects[0],a,keepWorld:false), "attach replacement parent");
        shot.Capture(scene);
        check(copy.Parent == null && cb.Children.Count == 0 && shot.Scene.Objects[0] != copy &&
            shot.Scene.Objects[0].Parent == ca, "same-size owner replacement detaches retired snapshot children");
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

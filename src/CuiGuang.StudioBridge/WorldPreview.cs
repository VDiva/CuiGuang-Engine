using System.Numerics;
using CuiGuang.Core;
using CuiGuang.Rendering;

namespace CuiGuang.StudioBridge;

internal sealed partial class WorldBrush
{
    Scene? source, preview;
    Matrix4x4 previewTransform;
    BrushOptions? ghostShape;
    GameObject? ghost;
    Mesh? temporaryGround;
    readonly Dictionary<(Foliage,int,int),(Plant[] Plants, Mesh Mesh)> tiles = [];

    void ResetPreview()
    {
        source = preview = null;
        ghostShape = null;
        ghost = null;
        temporaryGround = null;
        tiles.Clear();
        refreshPreview = true;
    }

    public void DrawOverlay(Renderer.ViewHandles handles, RenderFrame frame, float dpi)
    {
        WorldBlock? block = null;
        if (Mode == "blocks" && Cursor is {} center)
        {
            if (Options.Tool != "erase") block = Options.Block(center);
            else if (BlockAt(center) is int index && index >= 0) block = Plan.Blocks[index];
        }
        Vector4 ink = Options.Tool switch
        {
            "erase" or "lower" => new(1,.32f,.22f,1),
            "grass" or "fir" or "turf" => new(.41f,1,.49f,1),
            "raise" or "sand" => new(1,.76f,.23f,1),
            _ => new(.21f,.8f,1,1)
        };
        handles.WorldBrushOverlay(frame,dpi,Transform,Preview,Cursor,Mode is "foliage" or "terrain" ? Options.Radius : 0,
            ink,Mode == "spline" ? points : null,block);
    }

    // A transient view references the original scene objects. Its preview
    // nodes belong to a separate transform hierarchy, never the real root.
    public Scene View(Scene visible)
    {
        bool sculpt = stroke != null && Mode == "terrain";
        bool planting = stroke != null && Mode == "foliage";
        bool ground = sculpt || Root == null || !Plan.IncludeTerrain && Mode == "terrain";
        BrushOptions? shape = Mode == "blocks" && Cursor != null && Options.Tool != "erase" ? Options : null;
        if (!ground && !planting && shape == null && EditingLine < 0) return visible;
        if (refreshPreview || visible != source || previewTransform != Transform || ghostShape != shape)
        {
            var overlay = new Scene();
            var anchor = new GameObject("草图预览");
            overlay.Objects.Add(anchor);
            if (Root == null) anchor.Position = newPosition;
            else
            {
                // Copy local transforms up the chain to preserve shear under
                // rotated parents with non-uniform scales.
                var node = anchor;
                for (var original = Root; original != null; original = original.Parent)
                {
                    node.Position = original.Position;
                    node.Rotation = original.Rotation;
                    node.Scale = original.Scale;
                    if (original.Parent == null) break;
                    var parent = new GameObject("预览父级");
                    overlay.Objects.Add(parent);
                    overlay.Reparent(node,parent,false);
                    node = parent;
                }
            }
            var skip = new HashSet<GameObject>();
            if (Root != null)
            {
                var generated = visible.ChildrenOf(Root).Where(o => o.Source == "world.generated").ToArray();
                if (sculpt && Plan.IncludeTerrain && generated.Length > 0) skip.Add(generated[0]);
                int vegetation = Plan.IncludeTerrain ? 1 : 0;
                // WorldBuilder emits terrain, vegetation, then one node per
                // path in authoring order. Hide only the path being redrawn.
                int path = vegetation + (Plan.Plants.Count > 0 ? 1 : 0) + EditingLine;
                if (EditingLine >= 0 && path < generated.Length) skip.Add(generated[path]);
                if (planting && Plan.Plants.Count > 0 && generated.Length > vegetation)
                {
                    var group = generated[vegetation];
                    skip.Add(group);
                    skip.UnionWith(visible.DescendantsOf(group));
                }
            }
            if (ground) anchor.Meshes.Add(sculpt ? WorldBuilder.Terrain(Preview) :
                temporaryGround ??= WorldBuilder.Terrain(Plan));
            if (planting) AddPlants(overlay,anchor);
            ghost = null;
            if (shape is {} placement)
            {
                var ghostRoot = WorldBuilder.Bake(overlay,new WorldPlan
                {
                    IncludeTerrain = false, Blocks = [placement.Block(default)]
                });
                overlay.Reparent(ghostRoot,anchor,false);
                ghost = overlay.ChildrenOf(ghostRoot).First();
                foreach (var part in overlay.DescendantsOf(ghost)) part.Tint = new(.34f,.73f,1,1);
            }
            preview = new Scene { Name = visible.Name, SunIntensity = visible.SunIntensity, Shadows = visible.Shadows };
            preview.SetDocumentPath(visible.SourcePath);
            preview.Objects.AddRange(visible.Objects.Where(o => !skip.Contains(o)));
            preview.Objects.AddRange(overlay.Objects);
            source = visible;
            previewTransform = Transform;
            ghostShape = shape;
            refreshPreview = false;
        }
        if (ghost != null && Cursor is {} p) ghost.Position = Plan.Point(p);
        return preview!;
    }

    void AddPlants(Scene overlay, GameObject anchor)
    {
        // Match WorldBuilder's batches so a stroke through a dense world only
        // rebuilds the tiles it touches. Cache lifetime is one gesture.
        foreach (var group in Preview.Plants.GroupBy(p => (p.Kind,
            (int)((p.At.X+WorldPlan.Half)/12),(int)((p.At.Y+WorldPlan.Half)/12))))
        {
            if (!tiles.TryGetValue(group.Key,out var tile) || !group.SequenceEqual(tile.Plants))
            {
                var batch = new Scene();
                WorldBuilder.Bake(batch,new WorldPlan { IncludeTerrain=false, Heights=Plan.Heights, Plants=[..group] });
                tile = ([..group],batch.Objects.SelectMany(o => o.Meshes).Single());
                tiles[group.Key] = tile;
            }
            var node = new GameObject("植被预览");
            node.Meshes.Add(tile.Mesh);
            node.Add(new LodGroupComponent { MediumDistance=35, FarDistance=70, CullDistance=140 });
            overlay.Objects.Add(node);
            overlay.Reparent(node,anchor,false);
        }
    }
}

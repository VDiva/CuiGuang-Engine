using CuiGuang.Core;
using System.Numerics;

internal static class SurfaceAuthoringChecks
{
    public static void Run()
    {
        static void Check(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException(detail);
        }
        var source = SurfaceGraph.Create();
        source.BakeSize = 64;
        source.Nodes.Add(new() { Id = 4, Kind = SurfaceNodeKind.Scalar, Value = 1 });
        var baseLayer = source.WithLayer("油漆", 0xFF0000, .6f, .2f, 4);
        var layer = baseLayer.Layers.Single();
        var opacity = baseLayer.Nodes.Single(n => n.Id == layer.Opacity);
        opacity.Control = new(0, 1, .1f, "油漆");
        opacity.Value = 1;
        baseLayer.CaptureVariant("覆盖");
        var wet = baseLayer.WithLayer("尘土", 0x0000FF, .1f, .9f, 4);
        wet.Nodes.Single(n => n.Id == wet.Layers[1].Opacity).Value = 1;
        Check(source.Nodes.Count == 4 && wet.Bake(1).Bgra[0] == 255 && wet.ReorderLayer(1,0).Bake(1).Bgra[2] == 255,
            "layer order controls all connected channels");
        var stripped = wet.ReorderLayer(1,-1);
        Check(stripped.Layers.Count == 1 && stripped.Bake(1).Bgra[2] == 255, "layer removal preserves the lower branch");
        opacity.Value = .1f;
        Check(baseLayer.ApplyVariant(baseLayer.Variants[0]) == 0 && opacity.Value == 1, "named variant restores parameter");
        var parent = new MaterialAsset(Vector4.One, 0, .5f, new() { [0] = baseLayer.BuildSlot(null) })
        { Graphs = new() { [0] = baseLayer } };
        var instance = new MaterialInstanceAsset().WithSlot(0, new() { Scalars = new() { [opacity.Parameter!] = .633f } });
        var resolved = instance.ResolveFrom(parent, 8);
        Check(resolved.Graphs[0].Nodes.Single(n => n.Id == opacity.Id).Value == .6f && opacity.Value == 1 &&
            resolved.Slots[0].Albedo?.Width == 8, "instance snap and temporary preview resolution do not change the parent");
        var draft = baseLayer.Copy();
        draft.Nodes.Add(new() { Id = 56 });
        draft.Nodes.Add(new() { Id = 57, Pinned = true });
        Check(draft.RemoveUnused() == 1 && draft.Nodes.Any(n => n.Id == 57), "unused cleanup protects pinned parameters");

        var animated = baseLayer.WithMotion(opacity.Id, 2, false);
        var material = parent with { Graphs = new() { [0] = animated }, Slots = new() { [0] = animated.BuildSlot(null) } };
        var start = SurfaceGraph.ExportPbr(material, 0, 4, 0);
        var end = SurfaceGraph.ExportPbr(material, 0, 4, 1);
        Check(start.BaseColor.Bgra[2] == 255 && start.Orm.Bgra[0] == 153 && start.Orm.Bgra[1] == 51 &&
            start.Files(true).Count() == 8 && start.Files(false).Count() == 4, "PNG group includes linear ORM and split maps");
        Check(!start.BaseColor.Bgra.SequenceEqual(end.BaseColor.Bgra), "dynamic export evaluates requested time");
        var image = new TextureMap("seam", 5, 4, Enumerable.Range(0,80).Select(n => (byte)n).ToArray());
        var tile = SurfaceMaps.FeatherEdges(image, .2f).Bgra;
        Check(tile.AsSpan(0,20).SequenceEqual(tile.AsSpan(60,20)) && tile.AsSpan(20,4).SequenceEqual(tile.AsSpan(36,4))
            && tile[28] == 28 && image.Bgra[0] == 0, "periodic edges without modifying the source or tile center");
        var map = new TextureMap("hdr", 1, 1, [255,0,128,255]);
        var inherited = SurfaceGraph.FromSlot(new(Vector4.One, .1f, .5f, new()), 0);
        var fading = inherited.WithMotion(1, 2, false, map);
        Check(fading.Bake(1).Bgra.SequenceEqual(map.Bgra), "animated tint keeps the original image");
        var plain = new MaterialAsset(Vector4.One, .2f, .4f, new() { [1] = new() { Emission = 4, EmissionMap = map, Normal = map } });
        var hdr = SurfaceGraph.ExportPbr(plain, 1, 1, flipGreen:true);
        Check(hdr.EmissionScale == 4 && hdr.Emission.Bgra[2] == 128 && hdr.Normal.Bgra[1] > 127, "HDR scale and flipped normal export");
        string path = Path.Combine(Path.GetTempPath(), "cg-layers-" + Guid.NewGuid().ToString("N") + ".cgmat");
        try
        {
            animated.Surface = new() { Model = SurfaceModel.Wood, GrainStrength = .25f };
            animated.DoubleSided = true;
            material.Save(path);
            var loaded = MaterialAsset.Load(path).Graphs[0];
            Check(loaded.Layers.SequenceEqual(animated.Layers) && loaded.Variants.Single().Name == "覆盖" &&
                loaded.Nodes.Single(n => n.Id == opacity.Id).Control == opacity.Control && loaded.BuildSlot(null).Surface == animated.Surface
                && loaded.BuildSlot(null).DoubleSided == true, "controls, layers, variants and advanced shading round-trip");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        Console.WriteLine("PASS  Surface layers, controls, variants, motion, cleanup, periodic edge blending and PBR packing");
    }
}

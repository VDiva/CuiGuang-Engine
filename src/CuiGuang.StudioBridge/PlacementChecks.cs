using System.Numerics;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static void CheckPlacement(string output)
    {
        static void Require(bool pass, string message)
        {
            if (!pass) throw new InvalidDataException("Viewport placement: " + message);
        }
        var db = ProjectDatabase.Create(Path.Combine(output, "Placement"));
        var model = Path.Combine(db.AssetRoot, "模型.obj");
        File.WriteAllText(model, "v -0.5 0.25 0\nv 0.5 0.25 0\nv 0 1.25 0\nf 1 2 3\n");
        var prefab = Path.Combine(db.AssetRoot, "层级.prefab");
        var tree = new Scene();
        var group = new GameObject("group") { Scale = new(1, 1.5f, 1) };
        var child = World.Primitive("立方体");
        child.Position = new(.5f, 1.2f, 0);
        child.Rotation = new(0, 0, 30);
        tree.Objects.AddRange([group, child]);
        tree.Reparent(child, group, false);
        PrefabAsset.Save(tree, group, prefab);
        db.Refresh(); // The two fixture files were written outside the asset database.
        var material = ResourceFiles.Create(db, db.AssetRoot, "陶瓷", ".cgmat", null);
        var instance = ResourceFiles.Create(db, db.AssetRoot, "陶瓷实例", ".cgmi", material);
        var doc = new StudioDocument();
        doc.Open(db.ProjectFile);
        int initial = doc.Scene.Objects.Count;
        var camera = new FlyCamera { Orthographic = true, Position = new(.28f, 10, .22f), Pitch = -MathF.PI / 2 };
        var preview = doc.PreviewPlacement(model);
        preview.Move(camera, .5f, .5f, 1, .5f, false);
        Require(Vector3.Distance(preview.Root!.Position, new(.5f, -.25f, 0)) < .001f, "ground + grid");
        preview.Move(camera, .625f, .5f, 1, .5f, false);
        Require(preview.Root.Position.X == 1.5f && preview.View.Objects.Count == initial + 1 &&
            doc.Scene.Objects.Count == initial && !doc.CanUndo && !doc.Dirty, "transient hover");
        doc.Place(preview, camera);
        Require(doc.Object.Position == preview.Root.Position && doc.Object.AssetId == db.At(model)!.Id,
            "model and resource ID");
        doc.History(false);
        Require(!doc.Dirty && !doc.CanUndo && doc.Scene.Objects.Count == initial, "single model undo");
        doc.History(true);
        Require(doc.Object.Position == preview.Root.Position, "model redo");
        doc.History(false);

        var slab = World.Primitive("立方体");
        slab.Scale = new(4, 2, 4);
        doc.Scene.AddObject(slab);
        preview = doc.PreviewPlacement(prefab);
        preview.Move(camera, .5f, .5f, 1, .5f, false);
        doc.Place(preview, camera);
        var placed = doc.Object.Children.Single();
        float bottom = placed.Meshes.Single().Vertices.Min(v => Vector3.Transform(v.Position, placed.World).Y);
        Require(Math.Abs(bottom - 1) < .001f && doc.Object.Position == preview.Root!.Position &&
            doc.Object.PrefabId == db.At(prefab)!.Id, "rotated child seated on surface");
        doc.History(false);
        Require(!doc.Dirty && !doc.CanUndo && doc.Scene.Objects.Count == initial + 1, "single prefab undo");
        var point = new Vector3(.32f, .78f, -.43f);
        var slope = Vector3.Normalize(new Vector3(.4f, 1, -.1f));
        var snapped = AssetPlacement.Snap(point, slope, .5f);
        Require(snapped.X == .5f && snapped.Z == -.5f && Math.Abs(Vector3.Dot(snapped - point, slope)) < .0001f,
            "sloped surface keeps contact");

        int selection = doc.Selected;
        foreach (var path in new[] { material, instance })
        {
            preview = doc.PreviewPlacement(path);
            preview.Move(camera, .5f, .5f, 1, 0, false);
            Require(preview.Highlight.Single() == doc.Scene.Objects[^1] && doc.Selected == selection &&
                doc.Scene.Objects[^1].MaterialId == "" && !doc.CanUndo, "highlight only");
            preview.Move(camera, 1, 1, 1, 0, false);
            try { doc.Place(preview, camera); throw new InvalidDataException("Material missed the surface"); }
            catch (InvalidOperationException) { }
            Require(preview.Highlight.Length == 0 && !doc.CanUndo && !doc.Dirty && doc.CanRedo,
                "miss preserves history");
            preview.Move(camera, .5f, .5f, 1, 0, false);
            doc.Place(preview, camera);
            Require(doc.Object == doc.Scene.Objects[^1] && doc.Object.MaterialId == db.At(path)!.Id,
                "apply to hit mesh");
            doc.History(false);
            Require(!doc.CanUndo && !doc.Dirty && doc.Selected == selection && doc.Scene.Objects[^1].MaterialId == "",
                "single material undo");
        }
        Console.WriteLine("PASS viewport model, prefab, material + instance, hover, snapping, surface and undo");
    }
}

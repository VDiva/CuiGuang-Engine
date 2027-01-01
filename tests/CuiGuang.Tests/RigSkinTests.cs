using System.Numerics;
using CuiGuang.Core;

internal static class RigSkinTests
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void Reject(Action operation)
    {
        try { operation(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid mesh or brush was accepted.");
    }

    static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < .001f;

    static void Shapes()
    {
        var rig = Rig2D.Blank();
        rig.Bones[0].ScaleY = -2;
        rig.Bones.Add(new() { Name = "elbow", Parent = "root", X = 80, Rotation = 37, ScaleX = 1.5f });
        var bind = rig.Pose(null, 0);
        foreach (string shape in new[] { "ellipse", "triangle", "rect", "image" })
        {
            var slot = new RigSlot2D { Name = shape, Bone = "elbow", Shape = shape, Width = 90, Height = 30,
                X = -12, Y = 23, Rotation = 17, Texture = shape == "image" ? "Assets/test.png" : "" };
            rig.Slots.Add(slot);
            rig.AutoBind(slot, [], 4, 3);
            rig.Validate();
            var mesh = slot.Mesh!;
            Check(mesh.Vertices.Count == (shape == "triangle" ? 16 : 20), "Grid vertices");
            Check(mesh.Triangles.Length == (shape == "triangle" ? 60 : 72), "Grid triangles");
            var points = mesh.Deform(rig, bind);
            var world = slot.World(rig, bind);
            for (int i = 0; i < points.Length; i++)
            {
                var v = mesh.Vertices[i];
                var unit = new Vector2(v.U - .5f, .5f - v.V);
                Check(Near(points[i], Vector2.Transform(unit, world)), "Binding changed rest pose");
                if (shape == "ellipse") Check(unit.Length() <= .50001f, "Ellipse grid");
                if (shape == "triangle") Check(Math.Abs(unit.X) <= .5f * v.V + .00001f, "Triangle grid");
            }
            for (int i = 0; i < mesh.Triangles.Length; i += 3)
            {
                var a = mesh.Vertices[mesh.Triangles[i]];
                var b = mesh.Vertices[mesh.Triangles[i + 1]];
                var c = mesh.Vertices[mesh.Triangles[i + 2]];
                Check((b.U - a.U) * (c.V - a.V) > (b.V - a.V) * (c.U - a.U), "Grid winding");
            }
        }
    }

    static void Brush(string root)
    {
        var rig = Rig2D.Blank();
        rig.Bones[0].Rotation = 0;
        rig.Bones.Add(new() { Name = "arm", Parent = "root", X = 80, Length = 80 });
        var slot = new RigSlot2D { Name = "sleeve", Bone = "root", X = 80, Width = 160, Height = 20 };
        rig.Slots.Add(slot);
        Reject(() => rig.PaintWeights(slot, "root", 0, 0, 10, 1));
        rig.AutoBind(slot, [], 2, 2);
        var mesh = slot.Mesh!;
        var bind = rig.Pose(null, 0);
        var rest = mesh.Deform(rig, bind);
        var center = mesh.Vertices[^1];
        float Arm() => center.Weights.Find(w => w.Bone == "arm")?.Weight ?? 0;
        Check(Near(rest[^1], new(80, 0)) && Arm() == .5f, "Elbow blend");
        Check(mesh.Vertices[0].Weights[0].Bone == "root" && mesh.Vertices[2].Weights[0].Bone == "arm",
            "Nearest segment must dominate the weights");
        var clip = rig.Clips[0];
        clip.Keys = [new() { Bone = "arm", X = 20, Y = -4 }];
        Vector2 Animated() => mesh.Deform(rig, rig.Pose(clip, 0))[^1];
        Check(Near(Animated(), new(90, -2)), "Weighted pose");
        Check(rig.PaintWeights(slot, "arm", 80, 0, 8, .25f) == 1 && Arm() == .75f &&
            Near(Animated(), new(95, -3)), "Local paint stroke");
        Check(rig.PaintWeights(slot, "arm", 80, 0, 8, -1) == 1 && Arm() == 0 &&
            center.Weights.Count == 1, "Erase stroke");
        Check(rig.PaintWeights(slot, "root", 80, 0, 8, -.5f) == 1 && Arm() == .5f,
            "Redistribute a removed sole influence");
        Check(rig.PaintWeights(slot, "root", 80, 4, 8, .5f) == 2 && Arm() == .25f, "Brush falloff");
        Check(rig.PaintWeights(slot, "root", 400, 0, 8, 1) == 0, "Out of range brush");
        rig.Validate();
        string path = Path.Combine(root, "weights.cgrig2d");
        rig.Save(path);
        var loaded = Rig2D.Load(path);
        var saved = loaded.Slots[0].Mesh!;
        Check(Near(saved.Deform(loaded, loaded.Pose(loaded.Clips[0], 0))[^1], Animated()), "Saved animation");
        // Change the UV independently from the vertex position, as in an imported mesh.
        saved.Vertices[0].U = .23f;
        loaded.AutoBind(loaded.Slots[0], ["root"], 7, 9);
        var rebound = loaded.Slots[0].Mesh!;
        Check(rebound.Triangles.SequenceEqual(mesh.Triangles) && rebound.Vertices[0].U == .23f &&
            rebound.Vertices.All(v => v.Weights is [{ Bone: "root", Weight: 1 }]), "Rebinding preserves topology");
        Check(rebound.Deform(loaded, bind).Zip(rest, Near).All(value => value), "Rebinding changed rest pose");

        // Some imported meshes have a separate bind anchor per influence.
        center.Weights.Single(w => w.Bone == "root").X = 78;
        center.Weights.Single(w => w.Bone == "arm").X = 6;
        rig.PaintWeights(slot, "arm", 80, 0, 8, .25f);
        Check(Near(mesh.Deform(rig, bind)[^1], new(80, 0)) &&
            center.Weights.Single(w => w.Bone == "root").X == 76 &&
            center.Weights.Single(w => w.Bone == "arm").X == 4, "Preserve relative bind anchor offsets");
    }

    static void Validation()
    {
        var rig = Rig2D.Blank();
        var slot = new RigSlot2D { Name = "piece", Bone = "root" };
        rig.Slots.Add(slot);
        for (int i = 0; i < 8; i++) rig.Bones.Add(new() { Name = "extra" + i });
        rig.AutoBind(slot, [], 1, 1, 8);
        var mesh = slot.Mesh!;
        var v = mesh.Vertices[0];
        Check(v.Weights.Count == 8, "Eight weights");
        var point = mesh.Deform(rig, rig.Pose(null, 0))[0];
        string ninth = rig.Bones.Single(b => !v.Weights.Exists(w => w.Bone == b.Name)).Name;
        Check(rig.PaintWeights(slot, ninth, point.X, point.Y, 1, .5f) == 1 && v.Weights.Count == 8,
            "Adding a ninth influence must replace the weakest");
        rig.Validate();
        Reject(() => rig.AutoBind(slot, ["root", "root"]));
        Reject(() => rig.AutoBind(slot, ["unknown"]));
        Reject(() => rig.AutoBind(slot, [], 64));
        Reject(() => rig.AutoBind(slot, [], falloff: float.NaN));
        Reject(() => rig.PaintWeights(slot, ninth, 0, 0, 0, 1));
        Reject(() => rig.PaintWeights(slot, ninth, 0, 0, 10, float.NaN));
        var w = v.Weights[0];
        w.Bone = "unknown";
        Reject(rig.Validate);
        w.Bone = v.Weights[1].Bone;
        Reject(rig.Validate);
        w.Bone = ninth;
        w.Weight = .3f;
        Reject(rig.Validate);
        w.Weight = .5f;
        v.U = float.NaN;
        Reject(rig.Validate);
        v.U = 0;
        rig.Validate();
        mesh.Triangles = [0, 1, 9];
        Reject(rig.Validate);
        mesh.Triangles = [0, 1, 1];
        Reject(rig.Validate);
        mesh.Triangles = [0, 1, 2];
        v.Weights = null!;
        Reject(rig.Validate);
    }

    public static void Run(string root)
    {
        Shapes();
        Brush(root);
        Validation();
        Console.WriteLine("PASS 2D skinned shapes, weighted deformation, brush normalization and mesh persistence");
    }
}

using System.IO.Compression;
using System.Numerics;
using CuiGuang.Core;

internal static class HierarchyTests
{
    static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static bool Near(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < 1e-8f;
    static bool SamePose(Matrix4x4 a, Matrix4x4 b) =>
        new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }
            .All(p => Near(Vector3.Transform(p, a), Vector3.Transform(p, b)));

    internal static void Run()
    {
        var scene = World.Create(false);
        var cube = World.Primitive("立方体");
        cube.Position = new(1, 2, -3);
        cube.Rotation = new(22, 11, 66);
        cube.Scale = new(-1.1f, 2, .5f);
        cube.Components.Add(new RotateComponent());
        var root = new GameObject("庭院") { Position = new(5, 4, 0), Rotation = new(12, 30, 20), Scale = new(2) };
        var branch = new GameObject("灯架") { Position = new(0, .4f, 1) };
        var sibling = new GameObject("灯架");
        scene.Objects.AddRange([cube, branch, sibling, root]); // Children precede their parents on disk.
        var pose = cube.World;
        Require(scene.Reparent(branch, root, false) && scene.Reparent(sibling, root), "Attach branches");
        Require(scene.Reparent(cube, branch) && SamePose(pose, cube.World), "Preserve mirrored world transform");
        Require(scene.ChildrenOf(root).SequenceEqual([branch, sibling]) && scene.DescendantsOf(root).Count() == 3,
            "Sibling order and traversal");
        Require(!scene.Reparent(root, cube) && !scene.Reparent(cube, cube)
            && !scene.CanReparent(root, new GameObject("foreign")), "Reject cycles and foreign parents");
        var rig = new GameObject("相机支架") {Position = new(1,2,3)};
        scene.Objects.Insert(2,rig);
        var camera = scene.Objects[0];
        var light = scene.Objects[1];
        var originalCamera = camera.World;
        var originalLight = light.World;
        Require(scene.Reparent(camera, rig) && scene.Reparent(light, rig)
            && SamePose(camera.World, originalCamera) && SamePose(light.World, originalLight)
            && !scene.RemoveTree(camera), "Parent camera and light while preserving their world transforms");
        Require(cube.Clone().Parent == null, "Detached object clone");

        root.Position += Vector3.UnitY;
        Require(Near(cube.WorldPosition, new(1, 3, -3)), "Moving ancestor propagates");
        cube.WorldPosition = new(0, 1, 0);
        Require(Near(cube.WorldPosition, new(0, 1, 0)) && Near(scene.BoundsOf(root).Center, cube.WorldPosition),
            "World position setter and subtree bounds");
        var rotation = cube.Rotation;
        root.Enabled = false;
        scene.Start(); scene.Update(.5f);
        Require(!cube.ActiveInHierarchy && cube.Enabled && cube.Rotation == rotation, "Disabled ancestor");
        Require(World.Pick(scene, new(0, 1, 3), -Vector3.UnitZ) == null, "Do not pick hidden descendants");
        root.Enabled = true;
        scene.Update(.5f);
        Require(cube.ActiveInHierarchy && cube.Rotation != rotation
            && World.Pick(scene, new(0, 1, 3), -Vector3.UnitZ) == cube, "Reactivate descendants and picking");

        var clone = scene.Clone();
        var clonedCube = clone.Objects[scene.Objects.IndexOf(cube)];
        Require(clonedCube.Parent?.Parent == clone.Objects.Last() && clonedCube.Parent != branch
            && clonedCube.World == cube.World, "Clone remaps parents");
        var copy = scene.DuplicateTree(branch);
        var copyChild = scene.ChildrenOf(copy).Single();
        Require(copy.Parent == root && copy.Name != branch.Name && copyChild.World == cube.World
            && copyChild.Components[0] != cube.Components[0] && copyChild.Meshes[0] == cube.Meshes[0], "Duplicate subtree");
        Require(scene.RemoveTree(copy) && !scene.Objects.Contains(copyChild) && scene.Objects.Contains(cube),
            "Remove only the copied tree");
        CheckFiles(scene, cube);

        var parent = new GameObject("临时") { Scale = new(3, 1, 1), Rotation = new(0, 33, 0) };
        var child = new GameObject("测试对象");
        scene.Objects.AddRange([parent, child]);
        Require(!scene.Reparent(child, parent) && child.Parent == null && child.World == Matrix4x4.Identity,
            "Unrepresentable shear must not mutate state");
        parent.Scale = Vector3.Zero;
        Require(!scene.Reparent(child, parent) && scene.Reparent(child, parent, false)
            && !child.TrySetWorldPosition(Vector3.One), "Singular parent");
        parent.Scale = Vector3.One;
        parent.Rotation = new(90, 45, 35);
        pose = child.World;
        Require(scene.Reparent(child, null) && SamePose(pose, child.World), "Detach at Euler pole");

        // Snapshot rendering and simulation can walk independent trees at the
        // same time. Resolve only one branch before invalidating the root again.
        Parallel.For(0, 4, worker =>
        {
            var top = new GameObject("root");
            var leaf = top;
            for (int i = 0; i < 256; i++)
                leaf = new GameObject("link") { Parent = leaf, Position = Vector3.UnitY };
            var side = new GameObject("side") { Parent = top };
            for (int i = 0; i < 40; i++)
            {
                top.Position = new(worker, 0, i);
                top.Enabled = i % 2 == 0;
                Require(leaf.WorldPosition == top.Position + new Vector3(0, 256, 0) &&
                    leaf.ActiveInHierarchy == top.Enabled, "Independent deep transform and activation walks");
                if (i % 3 == 0)
                    Require(side.WorldPosition == top.Position && side.ActiveInHierarchy == top.Enabled,
                        "Unvisited sibling must inherit the latest root state");
            }
        });

        var garden = Garden.Create();
        Require(garden.Objects.Any(o => o.Parent?.Parent != null)
            && Near(garden.Objects.Single(o => o.Name == "朱漆山门").WorldPosition, new(0, .63f, -1.5f)), "Garden layout");
        Console.WriteLine("PASS  Hierarchy / world transforms / activation / subtree editing / persistence");
    }

    static void CheckFiles(Scene scene, GameObject cube)
    {
        var directory = Directory.CreateTempSubdirectory("CuiGuangHierarchy-");
        string path = Path.Combine(directory.FullName, "hierarchy.cgs");
        try
        {
            SceneFile.Save(scene, path);
            var loaded = SceneFile.Load(path);
            Require(loaded.Objects[0].Parent == loaded.Objects[2] && loaded.Objects[1].Parent == loaded.Objects[2], "Camera rig persisted");
            var restored = loaded.Objects[scene.Objects.IndexOf(cube)];
            Require(restored.World == cube.World && restored.Parent == loaded.Objects[scene.Objects.IndexOf(cube.Parent!)]
                && restored.Parent?.Parent == loaded.Objects.Last(), "Forward parent references and duplicate names");
            foreach (var (camera, first, second) in new[] { (-1, 3, 2), (-1, 2, 1), (-1, 4, 1), (2, 0, 1) })
            {
                using (var file = File.Create(path))
                using (var packed = new GZipStream(file, CompressionLevel.Fastest))
                using (var writer = new BinaryWriter(packed))
                {
                    writer.Write(0x31534743); writer.Write("invalid"); writer.Write(1f); writer.Write(true); writer.Write(4);
                    void Write(string source, int parent)
                    {
                        string link = parent < 0 ? "" : $",\"ParentIndex\":{parent}";
                        writer.Write($"{{\"Name\":\"test\",\"Source\":\"{source}\"{link}}}");
                        writer.Write(0);
                    }
                    Write(World.Camera, camera); Write(World.Light, -1); Write("", first); Write("", second);
                }
                try { SceneFile.Load(path); throw new InvalidOperationException("Invalid hierarchy accepted"); }
                catch (InvalidDataException) { }
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}

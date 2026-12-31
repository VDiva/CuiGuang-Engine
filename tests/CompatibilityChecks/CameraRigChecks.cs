using CuiGuang.Core;
using CuiGuang.Runtime;
using System.Numerics;

static class CameraRigChecks
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static bool Near(Vector3 a, Vector3 b) => Vector3.DistanceSquared(a, b) < 1e-8f;

    internal static void Run(string folder)
    {
        var root = Directory.CreateDirectory(Path.Combine(folder, "camera-project")).FullName;
        var scenes = Directory.CreateDirectory(Path.Combine(root, "Assets", "Levels")).FullName;
        var scene = new Scene { Name = "Tower" };
        var rig = new GameObject("rig") { Position = new(1, 2, 3), Rotation = new(12, 43, 26), Scale = new(2) };
        scene.AddObject(rig);
        var camera = SceneObjectFactory.Create(scene, "camera", rig);
        var sun = SceneObjectFactory.Create(scene, "sun", rig);
        camera.Rotation = new(25, -62, -31);
        var view = new FlyCamera();
        view.Match(camera);
        Check(Near(view.Forward, Vector3.Transform(-Vector3.UnitZ, camera.WorldRotation)) &&
              Near(view.Up, Vector3.Transform(Vector3.UnitY, camera.WorldRotation)) &&
              Near(World.Sun(sun), Vector3.Transform(-Vector3.UnitZ, sun.WorldRotation)), "parented quaternion orientation");
        var expected = new FlyCamera { Position = new(8, 4, -2), Yaw = .38f, Pitch = -.72f, Roll = .12f,
            Orthographic = true, OrthoHeight = 4, FieldOfView = 1.2f, NearPlane = .4f, FarPlane = 83 };
        expected.Align(camera);
        view.Match(camera);
        Check(Near(view.Position, expected.Position) && Near(view.Forward, expected.Forward) &&
              Near(view.Up, expected.Up) && view.Orthographic && view.OrthoHeight == 4 &&
              MathF.Abs(view.FieldOfView - expected.FieldOfView) < 1e-5f && view.NearPlane == .4f && view.FarPlane == 83,
            "round trip parented camera and projection");
        var auxiliary = SceneObjectFactory.Create(scene, "camera");
        var auxLens = auxiliary.Get<CameraComponent>()!;
        auxLens.Depth = 12;
        Check(World.FindMainCamera(scene) == auxiliary, "depth order");
        auxLens.IsMain = false;
        Check(World.FindMainCamera(scene) == camera && World.FindPrimaryLight(scene) == sun, "main camera flag");
        rig.Enabled = false;
        Check(World.FindMainCamera(scene) == auxiliary && World.FindPrimaryLight(scene) == null, "inactive ancestor");
        rig.Enabled = true;
        var path = Path.Combine(scenes, "Tower.cgs");
        SceneFile.Save(scene, path);
        var loaded = SceneFile.Load(path);
        Check(World.FindMainCamera(loaded)?.Parent?.Name == "rig" &&
              World.FindPrimaryLight(loaded)?.Parent?.Name == "rig", "native-only scene roundtrip");

        string archive = Path.Combine(root, "tower.cgpack");
        WorldArchive.BakeAsync(scene, archive).GetAwaiter().GetResult();
        var stream = new WorldArchive(archive).OpenAsync().GetAwaiter().GetResult();
        Check(World.FindMainCamera(stream.Scene)?.Parent?.Name == "rig" &&
              World.FindPrimaryLight(stream.Scene)?.Parent?.Name == "rig", "resident rigs in world archive");

        var initial = World.Create(true);
        var oldCamera = World.FindMainCamera(initial)!;
        var oldSun = World.FindPrimaryLight(initial)!;
        var pivot = new GameObject("old rig") { Position = new(-2, 1, 0), Rotation = new(12, 39, 28) };
        initial.AddObject(pivot);
        Check(initial.Reparent(oldSun, pivot, false) && initial.Reparent(oldCamera, pivot, false), "legacy parenting");
        expected.Align(oldCamera);
        view.Match(oldCamera);
        Check(Near(view.Position, expected.Position) && Near(view.Forward, expected.Forward) && Near(view.Up, expected.Up)
              && view.Orthographic, "legacy camera inverse under parent");
        var copy = initial.Clone();
        Check(copy.Objects.Last().Children.SequenceEqual([copy.Objects[1], copy.Objects[0]]), "clone sibling order");
        var twin = initial.DuplicateTree(pivot);
        Check(twin.Children.Count == 2 && twin.Children.All(child => child.Source == "") &&
              World.FindMainCamera(initial) == oldCamera && World.FindPrimaryLight(initial) == oldSun,
              "duplicate rig does not duplicate source anchors");
        Check(initial.RemoveTree(twin), "remove duplicate");
        var oldPosition = oldCamera.WorldPosition;
        Check(initial.RemoveObject(pivot) && pivot.Children.Count == 0 && oldCamera.Parent == null &&
              oldSun.Parent == null && Near(oldCamera.WorldPosition, oldPosition), "promote children on single removal");
        Check(initial.Clone().Objects.Count == initial.Objects.Count, "clone after removal");

        using var play = new PlaySession(initial);
        play.Start(projectRoot: root);
        SceneManager.LoadScene("Tower", LoadSceneMode.Additive);
        play.Step(.02f);
        Check(World.FindMainCamera(initial) == oldCamera && World.FindPrimaryLight(initial) == oldSun,
              "additive components cannot steal active scene view");
        var snapshot = new RenderSnapshot();
        snapshot.Capture(initial);
        Check(World.FindMainCamera(snapshot.Scene)?.Source == World.Camera &&
              World.FindPrimaryLight(snapshot.Scene)?.Source == World.Light, "render snapshot retains current scene");
        var tower = SceneManager.GetSceneByName("Tower");
        Check(SceneManager.SetActiveScene(tower) && World.FindMainCamera(initial)?.Parent?.Name == "rig" &&
              World.FindPrimaryLight(initial)?.Parent?.Name == "rig" && oldCamera.Source == World.Camera &&
              oldSun.Source == World.Light, "active scene switch without rewriting source");
        snapshot.Capture(initial);
        Check(World.FindMainCamera(snapshot.Scene)?.Parent?.Name == "rig" &&
              World.FindPrimaryLight(snapshot.Scene)?.Parent?.Name == "rig", "snapshot follows scene change");
        var follow = World.FindMainCamera(initial)!;
        var target = new GameObject("target") { Position = new(-6, 3, 9) };
        initial.AddObject(target);
        follow.Add(new CameraFollowComponent { Target = target.Name });
        play.Step(.02f);
        view.Match(follow);
        Check(Near(view.Forward, Vector3.Normalize(target.WorldPosition - follow.WorldPosition)), "parented follow target");
        var operation = SceneManager.UnloadSceneAsync(tower);
        play.Step(.02f);
        Check(operation.isDone && operation.error == null && World.FindMainCamera(initial) == oldCamera &&
              World.FindPrimaryLight(initial) == oldSun && !initial.Objects.Contains(target), "restore previous rig after unload");
        Console.WriteLine("PASS  camera and light rigs, projection, clone, removal, world archive, additive ownership and follow");
    }
}

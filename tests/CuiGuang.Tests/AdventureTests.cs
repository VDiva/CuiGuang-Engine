using System.Numerics;
using System.Text.Json.Nodes;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Rendering;
using CuiGuang.Runtime;

internal static class AdventureTests
{
    static void Check(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    public static void Run(string temp, Func<string, bool, string> triangle)
    {
        CheckModel(temp, triangle);
        foreach (bool bepu in new[] { false, true }) CheckCamera(bepu);
        if (OperatingSystem.IsWindows()) CheckRope();
        Console.WriteLine("PASS  glTF direction repair, shared textures, orbit, collision, aim, timeline and rope rendering");
    }

    static void CheckModel(string temp, Func<string, bool, string> triangle)
    {
        var db = ProjectDatabase.Create(Path.Combine(temp, "Adventure"));
        var path = triangle(db.Folder("Models"), false);
        var document = JsonNode.Parse(File.ReadAllText(path))!;
        var attributes = document["meshes"]![0]!["primitives"]![0]!["attributes"]!;
        var vectors = new float[] { 0,0,1, 0,0,1, 0,0,1, 0,0,0,1, 1,0,0,1, 1,0,0,1 };
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(vectors.AsSpan());
        document["buffers"]!.AsArray().Add(new JsonObject {
            ["byteLength"] = bytes.Length, ["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(bytes)
        });
        foreach (var (name, offset, stride, type) in new[] { ("NORMAL",0,12,"VEC3"), ("TANGENT",36,16,"VEC4") })
        {
            var views = document["bufferViews"]!.AsArray();
            views.Add(new JsonObject { ["buffer"]=1, ["byteOffset"]=offset, ["byteLength"]=3*stride });
            var accessors = document["accessors"]!.AsArray();
            attributes[name] = accessors.Count;
            accessors.Add(new JsonObject { ["bufferView"]=views.Count-1, ["componentType"]=5126, ["count"]=3, ["type"]=type });
        }
        document["materials"]![0]!["normalTexture"] = new JsonObject { ["index"]=0 };
        string original = document.ToJsonString();
        File.WriteAllText(path, original);
        db.Refresh();
        var model = ModelLoader.Load(path, out var report);
        Check(report is { RepairedDirections:true, Triangles:1, Vertices:3 } && File.ReadAllText(path) == original,
            "Repair must validate in memory without rewriting the model");
        if (OperatingSystem.IsWindows())
            Check(report is { NormalMaps:1, MissingImages:0 } && model.Meshes[0].BaseColorBgra?.Length == 4,
                $"Built-in texture import failed {report}");
        model.AssetId = db.At(path)!.Id;
        var scene = World.CreateEditorScene(true);
        scene.AddObject(model);
        var clone = model.Clone();
        scene.AddObject(clone);
        var rig = World.FindMainCamera(scene)!.Add(new ThirdPersonCameraComponent { Target = model.Name });
        model.Add(new RopeComponent { Length = 3 });
        var file = Path.Combine(db.Folder("Scenes"), "Adventure.cgs");
        SceneFile.Save(scene, file);
        string text = File.ReadAllText(file);
        Check(text.Contains("ExternalModelSlots") && !text.Contains("Bgra"), "Embedded unchanged model textures");
        var loaded = SceneFile.Load(file);
        Check(World.FindMainCamera(loaded)!.Get<ThirdPersonCameraComponent>()?.Target == rig.Target &&
            loaded.Objects[^2].Get<RopeComponent>()?.Length == 3, "New components must survive CGS2");
        var slot = loaded.Objects[^2].MaterialSlots[0];
        var other = loaded.Objects[^1].MaterialSlots[0];
        Check(!ReferenceEquals(slot, other) && ReferenceEquals(slot.Normal, other.Normal) &&
            (slot.Normal != null) == (report.NormalMaps > 0), "Clones share textures but retain independent slots");
        slot.NormalStrength = .35f;
        SceneFile.Save(loaded, file);
        if (report.NormalMaps > 0)
            Check(File.ReadAllText(file).Contains("ExternalModelMaps") && !File.ReadAllText(file).Contains("Bgra"),
                "Scalar edit copied embedded images");
        var edited = SceneFile.Load(file);
        Check(edited.Objects[^2].MaterialSlots[0].NormalStrength == .35f &&
            edited.Objects[^1].MaterialSlots[0].NormalStrength != .35f, "Lost edited model slot");
        attributes["POSITION"] = 999;
        File.WriteAllText(path, document.ToJsonString());
        try { ModelLoader.Load(path); }
        catch (SharpGLTF.Validation.ModelException) { return; }
        throw new InvalidOperationException("Corrupt POSITION reference accepted");
    }

    static void CheckCamera(bool bepu)
    {
        var scene = World.CreateEditorScene(true);
        var owner = World.FindMainCamera(scene)!;
        var camera = owner.Get<CameraComponent>()!;
        var rig = owner.Add(new ThirdPersonCameraComponent { Pitch = 0, PivotOffset = default, CollisionRadius = .2f });
        var player = new GameObject("玩家");
        player.Add(new ColliderComponent { Static = true });
        var trigger = new GameObject("trigger") { Position = new(0,0,.9f) };
        trigger.Add(new ColliderComponent { Trigger = true, Static = true });
        var wall = new GameObject("wall") { Position = new(0,0,3), Layer = 2 };
        wall.Add(new ColliderComponent { Static = true });
        scene.Objects.AddRange([player, trigger, wall]);
        using var game = new PlaySession(scene);
        game.Start();
        game.Physics.UseBepu3D = bepu;
        Input.Sample([], default, []);
        game.Step(Time.fixedDeltaTime);
        float near = owner.WorldPosition.Z;
        Check(rig.Obstructed && near is > 2.2f and < 2.31f, $"Sphere sweep on {bepu} returned {near}");
        rig.CollisionMask = 1;
        game.Step(Time.fixedDeltaTime);
        Check(!rig.Obstructed && owner.WorldPosition.Z > near && owner.WorldPosition.Z < 5, "Camera recovery and mask");
        Input.Sample(["Mouse1"], new(100,0), []);
        game.Step(Time.fixedDeltaTime);
        Check(MathF.Abs(rig.Yaw - 15) < .01f && owner.WorldPosition.X < 0 && camera.FieldOfView < rig.FieldOfView,
            "Mouse orbit and aim");
        rig.UseLocalInput = false;
        Input.Sample([], default, []);
        var timeline = owner.Add(new TimelineComponent { Rig = CameraRig.Follow, Target = "玩家", Offset = new(1,5,5) });
        game.Step(Time.fixedDeltaTime);
        Check(owner.WorldPosition == timeline.Offset && Math.Abs(rig.Yaw - 15) < .01f, $"Timeline priority {owner.WorldPosition} yaw {rig.Yaw}");
        timeline.Enabled = false;
        rig.LockTarget = "wall";
        game.Step(Time.fixedDeltaTime);
        Check(owner.WorldPosition.Z > 0, "Timeline should blend back before the lock takes over");
        for (int i = 0; i < 20; i++) game.Step(Time.fixedDeltaTime);
        Check(Math.Abs(Math.Abs(rig.Yaw) - 180) < .01f && owner.WorldPosition.Z < 0, "Lock target");
        var zone = new GameObject("Close-up");
        zone.Add(new CameraZoneComponent { CameraOffset = Vector3.UnitX * 2, BlendSeconds = .1f });
        scene.AddObject(zone);
        for (int i = 0; i < 12; i++) game.Step(Time.fixedDeltaTime);
        Check(rig.ActiveZone == zone.Name && Vector3.Distance(owner.WorldPosition, Vector3.UnitX * 2) < .01f,
            $"Camera zone {owner.WorldPosition}");
        zone.Enabled = false;
        game.Step(Time.fixedDeltaTime);
        Check(rig.ActiveZone == null && owner.WorldPosition.X > 0, "Camera zone exit blend");
        Check(((ThirdPersonCameraComponent)rig.Clone()).CurrentDistance == 0, "Cloned camera retained live state");
    }

    static void CheckRope()
    {
        var scene = World.Create(true);
        var owner = new GameObject("Rider") { Position = new(-1,0,0) };
        var rope = owner.Add(new RopeComponent { AnchorOffset = Vector3.UnitX, Length = 2, RopeRadius = .08f });
        scene.AddObject(owner);
        var snapshot = new RenderSnapshot();
        snapshot.Capture(scene);
        rope.Release();
        using var renderer = new Renderer();
        var cam = new FlyCamera { Position = new(0,0,4) };
        cam.Look(0,0);
        var frame = new RenderFrame(160,120,cam.View,cam.Projection(4f/3),cam.Position,World.Sun(scene.Objects[1]),1,0,false,false,false,null);
        var attached = renderer.Render(snapshot.Scene,frame).ToArray();
        Check(renderer.VisibleTriangleCount > 0 && scene.Objects.Count == 3, "Rope missing from threaded snapshot");
        snapshot.Capture(scene);
        Check(!renderer.Render(snapshot.Scene,frame).SequenceEqual(attached) && renderer.VisibleTriangleCount == 0,
            "Release did not hide rope geometry");
    }
}

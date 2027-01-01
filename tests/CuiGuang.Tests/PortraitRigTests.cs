using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Runtime;

internal static class PortraitRigTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    static void Reject<T>(Action operation) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new InvalidOperationException("Invalid portrait rig input accepted.");
    }

    static bool Near(Vector2 a, Vector2 b, float tolerance = .002f) => Vector2.Distance(a, b) < tolerance;

    internal static void Run(string scratch)
    {
        var joints = new Dictionary<string, Vector2>
        {
            ["head"] = new(125, 32), ["neck"] = new(130, 69), ["pelvis"] = new(130, 153)
        };
        var parts = new List<PortraitPiece>();
        void Part(string name, int x, int y, int width, int height)
        {
            byte[] pixels = new byte[width * height * 4];
            Array.Fill(pixels, (byte)255, 0, width * (height - 2) * 4);
            parts.Add(new(name, x, y, width, height, pixels, 0));
        }
        foreach (int side in new[] { -1, 1 })
        {
            string s = side == 1 ? ".L" : ".R";
            void Joint(string name, int x, int y) => joints[name + s] = new(130 + side * x, y);
            Joint("shoulder", 27, 80);
            Joint("elbow", 40, 129);
            Joint("wrist", 63, 173);
            Joint("hand", 72, 195);
            Joint("hip", 16, 157);
            Joint("knee", 23, 232);
            Joint("ankle", 34, 318);
            Joint("foot", 44, 342);
            Part("foot" + s, 111 + side * 39, 307, 38, 43);
            Part("shin" + s, 112 + side * 29, 214, 36, 117);
            Part("thigh" + s, 109 + side * 19, 140, 42, 110);
            Part("arm" + s, 114 + side * 33, 67, 32, 78);
            Part("forearm" + s, 112 + side * 52, 116, 36, 67);
            Part("hand" + s, 116 + side * 67, 163, 28, 41);
        }
        Part("hips", 87, 137, 86, 49);
        Part("body", 90, 67, 80, 78);
        Part("head", 84, -3, 90, 79);
        var rig = PortraitRig.Create(joints, parts, "Assets/角色.parts");
        Check(rig.Bones.Count == 20 && rig.Ik.Count == 4 && rig.Slots.Select(s => s.Name).SequenceEqual(parts.Select(p => p.Name)),
            "Portrait hierarchy, IK and painter order");
        var rest = rig.Pose(null, 0);
        var idle = rig.Pose(rig.Clips[0], 0);
        Check(rest.Zip(idle).All(p => Near(p.First.Translation, p.Second.Translation, .01f)), "Entering idle preserves the setup pose");
        foreach (var (part, slot) in parts.Zip(rig.Slots))
        {
            var mesh = slot.Mesh!;
            Check(mesh.Vertices.Any(v => v.Weights.Count > 1), "Missing soft seam " + part.Name);
            Check(slot.Texture == "Assets/角色.parts/" + part.Name + ".png", "Texture mapping");
            Check(mesh.Vertices.All(v => v.Weights.All(w => !w.Bone.EndsWith(".target"))), "Targets drive IK only");
            var points = mesh.Deform(rig, rest);
            for (int j = 0; j < points.Length; j++)
            {
                var v = mesh.Vertices[j];
                var pixel = new Vector2(part.X + part.Width * v.U - 130, 348 - part.Y - part.Height * v.V);
                Check(Near(points[j], pixel), "Portrait rest-pose alignment");
                Check(Near(Vector2.Transform(new Vector2(v.U - .5f, .5f - v.V), slot.World(rig, rest)), pixel), "Rigid fallback alignment");
            }
        }
        foreach (var clip in rig.Clips)
        {
            var start = rig.Pose(clip, 0);
            var end = rig.Pose(clip, clip.Duration);
            Check(start.Zip(end).All(p => Near(p.First.Translation, p.Second.Translation)), "Clip seam " + clip.Name);
            for (int frame = 0; frame <= 40; frame++)
            {
                var pose = rig.Pose(clip, clip.Duration * frame / 40);
                foreach (var ik in rig.Ik)
                {
                    int endBone = rig.BoneIndex(ik.Bones[^1]);
                    var tip = Vector2.Transform(new Vector2(rig.Bones[endBone].Length, 0), pose[endBone]);
                    var goal = pose[rig.BoneIndex(ik.Target)].Translation;
                    Check(Near(tip, goal, .15f), "IK misses reachable goal " + clip.Name + " " + ik.Name);
                    if (clip.Name != "行走" && ik.Target.StartsWith("foot"))
                        Check(Near(goal, rest[rig.BoneIndex(ik.Target)].Translation), "Support foot drift");
                }
            }
        }

        var db = ProjectDatabase.Create(Path.Combine(scratch, "PortraitRig"), "2d");
        string file = Path.Combine(db.AssetRoot, "角色.cgrig2d");
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=");
        Directory.CreateDirectory(Path.Combine(db.AssetRoot, "角色.parts"));
        foreach (var slot in rig.Slots) File.WriteAllBytes(Path.Combine(db.Root, slot.Texture), png);
        rig.Save(file, false);
        db.Refresh();
        Check(new FileInfo(file).Length < 1_500_000, "Oversized generated rig");
        ExerciseRuntime(db, file, rig);
        string packed = Directory.CreateDirectory(Path.Combine(scratch, "PackedPortrait")).FullName;
        GameFiles.Build(World.Create(true), db.Root, packed, null);
        using (GameFiles.Mount(packed))
        using (var game = new PlaySession(SceneFile.Load(Path.Combine(packed, "Game.cgs"))))
        {
            game.Start(projectRoot: packed);
            var actor = new Skeleton2DComponent();
            actor.Load(db.At(file)!.Id, "行走");
            actor.Seek(.25f);
            Check(actor.Parts.Length == parts.Count && Resources.Load<byte[]>(actor.Parts[0].Texture)!.SequenceEqual(png),
                "Loading a generated portrait with texture from a game archive");
        }
        Check(PortraitRig.Create(joints, parts.Take(5).ToList(), "Assets/partial").Slots.Count == 5,
            "Partial segmentation should not fabricate missing slots");
        joints.Remove("head");
        Reject<InvalidDataException>(() => PortraitRig.Create(joints, parts, "Assets/partial"));
        Console.WriteLine("PASS  Portrait skinning, grounded motion, IK, resource loading, independent targets and snapshots");
    }

    static void ExerciseRuntime(ProjectDatabase db, string file, Rig2D shared)
    {
        var scene = new Scene();
        var actor = new GameObject("A");
        var first = actor.Add(new Skeleton2DComponent());
        var second = new Skeleton2DComponent();
        scene.AddObject(actor);
        using var session = new PlaySession(scene);
        session.Start(projectRoot: db.Root);
        first.Load("Assets/角色.cgrig2d", "挥手", play: false);
        second.Load(db.At(file)!.Id);
        Check(!first.Playing && second.Playing && first.IkTargets.Count == 4 &&
            first.ClipNames.SequenceEqual(["待机", "行走", "挥手", "攻击"]), "Path and GUID loading");
        first.Seek(first.CurrentDuration * .5f);
        Check(!first.Playing && first.GetBonePosition("hand.L").Y > first.GetBonePosition("arm.L").Y, "Seek to raised hand");
        first.Seek(100);
        Check(first.CurrentTime == first.CurrentDuration, "Clamped seek");
        Reject<ArgumentException>(() => first.Load("Assets/角色.cgrig2d", "unknown"));
        Check(first.Clip == "挥手" && first.CurrentTime == first.CurrentDuration, "Failed load replaced the active character");

        first.Bind(shared);
        second.Bind(shared);
        first.Play("待机");
        first.Seek(.75f);
        second.Seek(.75f);
        var old = second.GetBonePosition("hand.L");
        Vector2 aim = first.GetBonePosition("arm.L") + new Vector2(43, 17);
        first.SetIkTarget("hand.L.target", aim);
        Check(Near(first.GetBonePosition("forearm.L", 1), aim), "Absolute target under animated parent");
        var snapshot = (Skeleton2DComponent)first.RenderCopy();
        first.SetIkTarget("hand.L.target", aim + Vector2.One);
        Check(Near(snapshot.GetBonePosition("hand.L"), aim) && Near(second.GetBonePosition("hand.L"), old), "Isolated IK controls");
        Check(!ReferenceEquals(first.Parts[^1].Mesh, snapshot.Parts[^1].Mesh), "Mutable runtime mesh reused");
        first.ClearIkTarget("hand.L.target");
        Check(Near(first.GetBonePosition("hand.L"), old), "Clear a target");
        first.SetIkTarget("hand.L.target", aim);
        first.Play("攻击");
        Check(Near(first.GetBonePosition("hand.L.target"), aim), "Retain override across motions");
        first.Update(actor, 2);
        Check(!first.Playing && first.CurrentTime == first.CurrentDuration, "Attack finishes once");
        first.Stop();
        Check(!Near(first.GetBonePosition("hand.L.target"), aim), "Stop clears overrides");
        Reject<ArgumentException>(() => first.SetIkTarget("hand.L", default));
        Reject<ArgumentOutOfRangeException>(() => first.Seek(float.PositiveInfinity));
    }
}

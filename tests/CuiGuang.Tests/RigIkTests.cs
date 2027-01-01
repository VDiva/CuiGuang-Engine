using System.Numerics;
using CuiGuang.Core;

internal static class RigIkTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid IK or authoring operation accepted");
    }

    static void Near(Vector2 actual, Vector2 expected, string label) =>
        Check(Vector2.Distance(actual, expected) < .002f, $"{label}: expected {expected}, got {actual}");

    static Vector2 Tip(Rig2D rig, Matrix3x2[] pose, int i) =>
        Vector2.Transform(new(rig.Bones[i].Length, 0), pose[i]);

    static void SingleBone()
    {
        var rig = Rig2D.Blank();
        rig.Bones[0].Rotation = 0;
        rig.Bones.Add(new() { Name = "finger", Parent = "root", X = 80, Length = 12 });
        var ik = rig.AddIk("root", 1);
        int target = rig.BoneIndex(ik.Target);
        var clip = rig.Clips[0];
        clip.Keys = [new() { Bone = ik.Target }, new() { Bone = ik.Target, Time = 1, X = -80, Y = 160 }];
        Near(Tip(rig, rig.Pose(null, 0), 0), new(80, 0), "Setup pose");
        var pose = rig.Pose(clip, 1);
        Near(Tip(rig, pose, 0), new(0, 80), "One bone aims at distant animated target");
        Near(Tip(rig, pose, 1), new(0, 92), "Descendant inherits IK");
        Near(pose[target].Translation, new(0, 160), "Independent target");
        ik.Mix = .5f;
        Near(Tip(rig, rig.Pose(clip, 1), 0), Vector2.One * (80 / MathF.Sqrt(2)), "IK partial blend");
        ik.Mix = 0;
        Near(Tip(rig, rig.Pose(clip, 1), 0), new(80, 0), "IK disabled");
        ik.Mix = 1;
        rig.Bones[target].X = 0;
        Near(Tip(rig, rig.Pose(clip, 0), 0), new(80, 0), "Coincident target leaves rotation finite");
        rig.Bones[target].Y = 80;
        Near(Tip(rig, rig.Pose(null, 0), 0), new(80, 0), "Setup bypasses constraints");
        Near(Tip(rig, rig.Pose(clip, 0), 0), new(0, 80), "Target position in setup");
    }

    static Rig2D Chain()
    {
        var rig = Rig2D.Blank();
        rig.Bones[0].Rotation = 0;
        rig.Bones.Add(new() { Name = "lower", Parent = "root", X = 80, Length = 60 });
        rig.AddIk("lower");
        return rig;
    }

    static void TwoBones(string root)
    {
        var rig = Chain();
        var ik = rig.Ik[0];
        var clip = rig.Clips[0];
        var target = rig.Bones[rig.BoneIndex(ik.Target)];
        target.X = 80;
        target.Y = 60;
        var pose = rig.Pose(clip, 0);
        Near(Tip(rig, pose, 1), new(80, 60), "Positive bend endpoint");
        Near(pose[1].Translation, new(80, 0), "Positive bend elbow");
        ik.BendPositive = false;
        pose = rig.Pose(clip, 0);
        Near(Tip(rig, pose, 1), new(80, 60), "Negative bend endpoint");
        Check(pose[1].Translation.Y > 70, "Opposite elbow branch");
        target.X = 300;
        target.Y = 400;
        Near(Tip(rig, rig.Pose(clip, 0), 1), new(84, 112), "Out of reach extension");
        target.X = 0;
        target.Y = 1;
        Near(Tip(rig, rig.Pose(clip, 0), 1), new(0, 20), "Out of reach fold");
        target.X = 80;
        target.Y = 60;
        clip.Keys = [new() { Bone = ik.Target }, new() { Bone = ik.Target, Time = 1, X = -120, Y = 20 }];
        rig.Slots.Add(new() { Name = "sleeve", Bone = "lower", Width = 60, X = 30, Height = 20 });
        rig.AutoBind(rig.Slots[0], [], 2, 2);
        var mesh = rig.Slots[0].Mesh!;
        Check(mesh.Vertices.All(v => v.Weights.All(w => w.Bone != ik.Target)), "IK targets are not automatic influences");
        rig.AutoBind(rig.Slots[0], ["lower"]);
        string path = Path.Combine(root, "ik.cgrig2d");
        rig.Save(path);
        var loaded = Rig2D.Load(path);
        var restored = loaded.Slots[0].Mesh!;
        for (int i = 0; i <= 10; i++)
        {
            float time = i * .1f;
            var p = loaded.Pose(loaded.Clips[0], time);
            Vector2 goal = new(80 - 120 * time, 60 + 20 * time);
            Near(Tip(loaded, p, 1), goal, "Saved IK target animation");
            // Grid vertices are ordered along the perimeter, starting at top left.
            Near(restored.Deform(loaded, p)[3], goal, "Skinned right edge follows IK");
        }
    }

    static void ScaledParent()
    {
        var rig = Rig2D.Blank();
        var root = rig.Bones[0];
        root.X = 21; root.Y = -32; root.Rotation = 43; root.ScaleX = -1.7f; root.ScaleY = .8f;
        rig.Bones.Add(new() { Name = "arm", Parent = "root", X = 12, Y = -5, Length = 80,
            Rotation = 31, ScaleX = 1.5f, ScaleY = .65f });
        rig.Bones.Add(new() { Name = "forearm", Parent = "arm", X = 80, Y = 4, Length = 60,
            Rotation = -20, ScaleX = -.85f });
        var ik = rig.AddIk("forearm");
        int target = rig.BoneIndex(ik.Target);
        Check(rig.Bones[target].Parent == "root", "Target should live in the chain parent frame");
        var setup = rig.Pose(null, 0);
        Near(setup[target].Translation, Tip(rig, setup, 2), "Target created at mirrored setup endpoint");
        rig.Bones[target].X = 100;
        rig.Bones[target].Y = 65;
        var clip = rig.Clips[0];
        clip.Keys = [new() { Bone = "root", Rotation = 26, ScaleX = .65f, ScaleY = 2 }];
        foreach (float sx in new[] { 1.5f, -1.5f })
            foreach (bool bend in new[] { true, false })
            {
                rig.Bones[1].ScaleX = sx;
                ik.BendPositive = bend;
                rig.Validate();
                var pose = rig.Pose(clip, 0);
                Near(Tip(rig, pose, 2), pose[target].Translation, "IK under animated mirror and nonuniform scale");
            }
    }

    static void Invalid()
    {
        var rig = Chain();
        Reject(() => rig.AddIk("root"));
        Reject(() => rig.AddIk("missing", 1));
        var ik = rig.Ik[0];
        string target = ik.Target;
        ik.Target = "lower";
        Reject(rig.Validate);
        ik.Target = "missing";
        Reject(rig.Validate);
        ik.Target = target;
        ik.Bones = ["lower", "root"];
        Reject(rig.Validate);
        ik.Bones = ["root", "lower"];
        ik.Mix = float.NaN;
        Reject(rig.Validate);
        ik.Mix = 1;
        rig.Ik.Add(ik);
        Reject(rig.Validate);
        rig.Ik.RemoveAt(1);
        rig.Validate();
    }

    static void Authoring()
    {
        var rig = Rig2D.Blank();
        rig.Bones[0].ScaleX = -1.1f;
        var slot = new RigSlot2D { Name = "art", Bone = "root", Shape = "image", Texture = "Assets/art.png",
            Width = 100, Height = 180, X = 24, Y = 30, Rotation = 35 };
        rig.Slots.Add(slot);
        var names = rig.AutoRig(slot, "chain", 3);
        Check(names.SequenceEqual(["chain1", "chain2", "chain3"]), "Automatic chain names");
        var pose = rig.Pose(null, 0);
        var world = slot.World(rig, pose);
        Near(pose[1].Translation, Vector2.Transform(new(0, -.5f), world), "Automatic tall chain start");
        Near(Tip(rig, pose, 3), Vector2.Transform(new(0, .5f), world), "Automatic tall chain end");
        for (int i = 1; i < 3; i++) Near(Tip(rig, pose, i), pose[i + 1].Translation, "Connected chain");
        var across = rig.AutoRig(slot, "across", 2, "x");
        pose = rig.Pose(null, 0);
        Near(Tip(rig, pose, rig.BoneIndex(across[1])), Vector2.Transform(new(.5f, 0), world), "Manual chain axis");
        int before = rig.Bones.Count;
        Reject(() => rig.AutoRig(slot, "chain"));
        Reject(() => rig.AutoRig(slot, "bad\nprefix"));
        Reject(() => rig.AutoRig(slot, "too_long", 33));
        Check(rig.Bones.Count == before, "Failed auto-rig should roll back");
        var human = rig.AutoRig(slot, "person.", axis: "humanoid");
        Check(human.Length == 15 && rig.Bones[rig.BoneIndex("person.forearm.L")].Parent == "person.arm.L" &&
            rig.Bones[rig.BoneIndex("person.foot.R")].Parent == "person.shin.R", "Humanoid hierarchy");
        rig.AutoBind(slot, human);
        var wave = rig.GenerateMotion(names, "wave", "wave", 2, 15);
        Check(wave.Sample(names[1], 0).Rotation < -1, "Wave applies a phase delay");
        var sway = rig.GenerateMotion(names, "sway", "sway", 2, 20);
        Check(names.All(b => Math.Abs(sway.Sample(b, .5f).Rotation - 20) < .001f), "Sway amplitude");
        var bounce = rig.GenerateMotion(["person.hips"], "bounce", "bounce", 1, 6);
        var mesh = slot.Mesh!;
        pose = rig.Pose(bounce, 0);
        var rest = mesh.Deform(rig, pose);
        var animated = mesh.Deform(rig, rig.Pose(bounce, .5f));
        var end = mesh.Deform(rig, rig.Pose(bounce, 1));
        Vector2 offset = Vector2.TransformNormal(new(0, 6), pose[0]);
        for (int i = 0; i < rest.Length; i++)
        {
            Near(animated[i], rest[i] + offset, "Generated motion moves weighted humanoid");
            Near(end[i], rest[i], "Loop closure");
        }
        int clips = rig.Clips.Count;
        Reject(() => rig.GenerateMotion(names, "wave", "wave", 0, 20));
        Check(rig.Clips.Contains(wave), "Failed motion replacement should roll back");
        var updated = rig.GenerateMotion(names, "wave", "wave", 1, 20);
        Check(rig.Clips.Count == clips && rig.Clips.Contains(updated) && !rig.Clips.Contains(wave), "Motion replacement");
        Reject(() => rig.GenerateMotion(["missing"], "invalid", "sway", 1, 1));
        Reject(() => rig.GenerateMotion(["root", "root"], "invalid", "wave", 1, 1));
        Reject(() => rig.GenerateMotion(names, "invalid", "unknown", 1, 1));
        rig.Validate();
    }

    public static void Run(string root)
    {
        SingleBone();
        TwoBones(root);
        ScaledParent();
        Invalid();
        Authoring();
        Console.WriteLine("PASS 2D single and two-bone IK, reach limits, mirrored hierarchy, auto-rig and generated motion");
    }
}

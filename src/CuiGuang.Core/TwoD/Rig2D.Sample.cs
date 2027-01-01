using System.Numerics;

namespace CuiGuang.Core;

public sealed partial class Rig2D
{
    public static Rig2D RiggedSample()
    {
        var rig = Sample();
        foreach (var s in rig.Slots.Where(s => s.Bone is "scarf" or "tail"))
            rig.AutoBind(s, ["scarf", "tail"], 10, 4, 2, 3);
        // Transfer the existing hand path from the authored FK curves into a
        // goal attached to the torso. Remove redundant rotations afterwards.
        var ik = rig.AddIk("forearm.R");
        var goal = rig.Bones[^1];
        var hand = rig.BoneIndex("forearm.R");
        int parent = rig.BoneIndex(goal.Parent);
        ik.Mix = 0;
        foreach (var clip in rig.Clips)
        {
            var keys = new List<RigKey2D>();
            int steps = (int)Math.Ceiling(clip.Duration * 12);
            for (int i = 0; i <= steps; i++)
            {
                float t = clip.Duration * ((float)i / steps);
                var pose = rig.Pose(clip, t);
                Matrix3x2.Invert(pose[parent], out var inverse);
                var tip = Vector2.Transform(new Vector2(rig.Bones[hand].Length, 0), pose[hand] * inverse);
                keys.Add(new() { Bone = goal.Name, Time = t, X = tip.X - goal.X, Y = tip.Y - goal.Y });
            }
            clip.Keys.RemoveAll(k => k.Bone == "forearm.R");
            foreach (var key in clip.Keys.Where(k => k.Bone == "arm.R")) key.Rotation = 0;
            clip.Keys.AddRange(keys);
        }
        ik.Mix = 1;
        rig.Validate();
        return rig;
    }

    /// <summary>星灯 · A clockwork courier. All parts and motion tracks are ordinary editable rig data.</summary>
    public static Rig2D Sample()
    {
        var rig = new Rig2D();
        void Bone(string name, string parent, float x, float y, float angle, float length) =>
            rig.Bones.Add(new RigBone2D
            {
                Name = name, Parent = parent, X = x, Y = y, Rotation = angle, Length = length
            });

        Bone("hips", "", 0, 78, 0, 14);
        Bone("body", "hips", 0, 0, 90, 52);
        Bone("head", "body", 52, 0, 0, 71);
        Bone("eyes", "head", 33, -7, -90, 13);
        Bone("lamp", "head", 71, 16, 18, 27);
        Bone("scarf", "body", 46, 20, 119, 44);
        Bone("tail", "scarf", 44, 0, -26, 36);
        foreach (var side in new[] { "L", "R" })
        {
            int sign = side == "L" ? -1 : 1;
            Bone("arm." + side, "body", 31, -27 * sign, -180 + 21 * sign, 28);
            Bone("forearm." + side, "arm." + side, 28, 0, -6 * sign, 26);
            Bone("thigh." + side, "hips", 17 * sign, 0, -90, 35);
            Bone("shin." + side, "thigh." + side, 35, 0, 0, 31);
            Bone("foot." + side, "shin." + side, 31, 0, 90, 20);
        }

        const string ink = "#162638", steel = "#384962", rim = "#8CAABD", shell = "#ECF3E8",
            white = "#FFFCEE", orange = "#FF6938", red = "#C63832", gold = "#FFB634",
            light = "#FFF59C", blue = "#49EBD7", glass = "#123347";

        void Part(string bone, string name, string shape, string color, float x, float y,
            float w, float h, float angle) =>
            rig.Slots.Add(new RigSlot2D
            {
                Name = bone + "." + name, Bone = bone, Shape = shape, Color = color,
                X = x, Y = y, Rotation = angle, Width = w, Height = h
            });
        void Oval(string bone, string name, string color, float x, float y, float w, float h, float angle = 0) =>
            Part(bone, name, "ellipse", color, x, y, w, h, angle);
        void Box(string bone, string name, string color, float x, float y, float w, float h, float angle = 0) =>
            Part(bone, name, "rect", color, x, y, w, h, angle);
        void Point(string bone, string name, string color, float x, float y, float w, float h, float angle) =>
            Part(bone, name, "triangle", color, x, y, w, h, angle);

        void Arm(string side, string paint)
        {
            string arm = "arm." + side, glove = "forearm." + side;
            Box(arm, "joint", ink, 15, 0, 29, 15);
            Oval(arm, "rim", ink, 5, 0, 31, 25);
            Oval(arm, "shell", paint, 4, 0, 26, 21);
            Oval(arm, "stud", gold, 5, 0, 7, 7);
            Oval(glove, "joint", steel, 0, 0, 16, 16);
            Oval(glove, "hand", ink, 26, 0, 24, 23);
            Oval(glove, "palm", steel, 25, 0, 18, 17);
            Oval(glove, "rim", ink, 11, 0, 26, 25);
            Oval(glove, "cuff", paint, 10, 0, 21, 21);
            Box(glove, "stripe", gold, 16, 0, 5, 20);
        }

        void Leg(string side, string paint)
        {
            string thigh = "thigh." + side, shin = "shin." + side, boot = "foot." + side;
            Box(thigh, "strut", ink, 18, 0, 36, 17);
            Oval(thigh, "shell", steel, 19, 0, 29, 20);
            Box(shin, "strut", ink, 15, 0, 31, 17);
            Oval(shin, "joint", ink, 0, 0, 21, 21);
            Oval(shin, "stud", gold, 0, 0, 12, 12);
            Oval(shin, "rim", ink, 19, 0, 29, 26);
            Oval(shin, "shell", paint, 18, 0, 25, 21);
            Box(shin, "stripe", orange, 22, 0, 6, 21);
            Oval(boot, "rim", ink, 5, -2, 36, 21);
            Oval(boot, "toe", paint, 5, 0, 31, 15);
            Box(boot, "sole", ink, 5, -9, 32, 6);
            Box(boot, "tread", steel, 5, -8, 29, 3);
        }

        // The scarf trails behind both arms. Its two pieces overlap at the hinge.
        Point("tail", "tip", red, 17, 5, 13, 43, -90);
        Point("tail", "fork", orange, 14, -3, 16, 43, -95);
        Oval("scarf", "fold", red, 24, 0, 57, 20);
        Oval("scarf", "ribbon", orange, 24, -4, 57, 15);
        Box("scarf", "band", gold, 40, -1, 5, 17, 10);
        Arm("R", rim);
        Leg("R", rim);
        Leg("L", shell);
        Oval("hips", "belt", ink, 0, 0, 54, 29);
        Oval("hips", "plate", steel, 0, 1, 48, 19);

        // +X points up on the torso and head. The visor and medallion face slightly right.
        Oval("body", "rim", ink, 24, 0, 62, 66);
        Oval("body", "shadow", rim, 24, 0, 57, 61);
        Oval("body", "shell", shell, 28, -2, 49, 56);
        Oval("body", "dial", ink, 21, -5, 28, 28);
        Oval("body", "brass", gold, 21, -5, 23, 23);
        Oval("body", "glass", glass, 21, -5, 18, 18);
        Box("body", "spark", blue, 21, -5, 9, 9, 45);
        Arm("L", shell);
        Oval("body", "collar", red, 45, 0, 23, 71, 5);
        Oval("body", "scarf", orange, 49, 0, 22, 74, -4);
        Oval("body", "knot", gold, 46, 24, 14, 16);

        Box("lamp", "stem", steel, 12, 0, 26, 5);
        Oval("lamp", "socket", ink, 2, 0, 14, 17);
        Oval("lamp", "amber", gold, 27, 0, 20, 20);
        Point("lamp", "top", light, 34, 0, 11, 14, -90);
        Point("lamp", "bottom", light, 20, 0, 11, 14, 90);
        Point("lamp", "left", light, 27, 7, 11, 14, 0);
        Point("lamp", "right", light, 27, -7, 11, 14, 180);
        Oval("lamp", "core", white, 27, 0, 9, 9);
        Oval("head", "ear.R", gold, 31, -49, 30, 18);
        Oval("head", "rim", ink, 35, 0, 83, 106);
        Oval("head", "shadow", rim, 35, 0, 77, 100);
        Oval("head", "shell", shell, 39, 0, 70, 98);
        Oval("head", "shine", white, 64, 14, 9, 30, -15);
        Oval("head", "bezel", ink, 32, -6, 56, 85);
        Oval("head", "visor", glass, 33, -7, 49, 78);
        Oval("head", "reflection", "#255069", 49, 3, 7, 37, -9);
        Oval("head", "ear.L", ink, 31, 45, 39, 28);
        Oval("head", "band", gold, 31, 46, 33, 23);
        Oval("head", "speaker", orange, 31, 47, 22, 15);
        Oval("head", "screw", light, 33, 48, 11, 7);
        Oval("eyes", "L", blue, -14, 0, 11, 20);
        Oval("eyes", "R", blue, 14, 0, 11, 20);
        Oval("eyes", "glint.L", white, -15, 4, 6, 8);
        Oval("eyes", "glint.R", white, 13, 4, 6, 8);

        RigClip2D Clip(string name, float duration)
        {
            var clip = new RigClip2D { Name = name, Duration = duration };
            rig.Clips.Add(clip);
            return clip;
        }
        static void Key(RigClip2D clip, string bone, float time, float angle = 0,
            float x = 0, float y = 0, float scaleY = 1, string curve = "smooth") =>
            clip.Keys.Add(new RigKey2D
            {
                Bone = bone, Time = time, Rotation = angle, X = x, Y = y, ScaleY = scaleY, Curve = curve
            });
        static void Blink(RigClip2D clip, float time)
        {
            Key(clip, "eyes", time);
            Key(clip, "eyes", time + .08f, scaleY: .09f);
            Key(clip, "eyes", time + .16f);
        }

        var idle = Clip("待机", 2.4f);
        Key(idle, "body", 0, -2);
        Key(idle, "body", 1.2f, 1, y: 3);
        Key(idle, "head", .2f, -3);
        Key(idle, "head", 1.4f, 5);
        Key(idle, "arm.L", 0, 3);
        Key(idle, "arm.L", 1.2f, -6);
        Key(idle, "arm.R", 0, -3);
        Key(idle, "arm.R", 1.2f, 5);
        Key(idle, "lamp", .4f, 10);
        Key(idle, "lamp", 1.6f, -12);
        Key(idle, "scarf", 0, 4);
        Key(idle, "scarf", 1.2f, -7);
        Key(idle, "tail", .3f, 11);
        Key(idle, "tail", 1.5f, -13);
        Blink(idle, 1.8f);

        var walk = Clip("行走", 1);
        // Contact, down, passing, up. Offset the far limbs by half a cycle.
        float[] lift = [-3, -6, 0, -1];
        float[] thigh = [26, 30, 0, -12, -16, -6, 25, 36];
        float[] knee = [-8, -36, 0, -5, -16, -52, -65, -40];
        float[] sole = [12, 0, 0, 0, -15, -35, -28, -3];
        float[] swing = [-25, -19, 0, 19, 25, 19, 0, -19];
        for (int i = 0; i < 8; ++i)
        {
            float t = i / 8f;
            Key(walk, "hips", t, y: lift[i % 4], curve: "linear");
            foreach (var side in new[] { "L", "R" })
            {
                int j = side == "L" ? i : (i + 4) % 8;
                Key(walk, "thigh." + side, t, thigh[j], x: side == "L" ? 13 : -13, curve: "linear");
                Key(walk, "shin." + side, t, knee[j], curve: "linear");
                Key(walk, "foot." + side, t, sole[j] - thigh[j] - knee[j], curve: "linear");
                Key(walk, "arm." + side, t, swing[j], curve: "linear");
                Key(walk, "forearm." + side, t, 12 + swing[j] * .45f, curve: "linear");
            }
        }
        for (float t = 0; t < 1; t += .5f)
        {
            Key(walk, "body", t, -4);
            Key(walk, "body", t + .25f, -7);
            Key(walk, "head", t + .1f, 2);
            Key(walk, "head", t + .35f, 8);
            Key(walk, "scarf", t, -28);
            Key(walk, "scarf", t + .25f, -15);
            Key(walk, "tail", t + .1f, 22);
            Key(walk, "tail", t + .35f, 4);
        }

        var wave = Clip("挥手", 2);
        Key(wave, "body", 0);
        Key(wave, "body", .4f, 7);
        Key(wave, "body", 1.5f, 4);
        Key(wave, "head", 0);
        Key(wave, "head", .5f, -5);
        Key(wave, "head", 1.35f, -7);
        Key(wave, "arm.R", 0);
        Key(wave, "arm.R", .42f, 75, y: -5);
        Key(wave, "arm.R", 1.48f, 77, y: -5);
        Key(wave, "forearm.R", 0);
        for (int i = 0; i <= 5; ++i)
            Key(wave, "forearm.R", .44f + i * .2f, i % 2 == 0 ? 53 : 82);
        Key(wave, "arm.L", 0);
        Key(wave, "arm.L", .55f, -18);
        Key(wave, "arm.L", 1.4f, -11);
        Blink(wave, .19f);
        return rig;
    }
}

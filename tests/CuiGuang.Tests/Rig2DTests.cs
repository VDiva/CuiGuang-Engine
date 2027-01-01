using System.Numerics;
using System.Text;
using System.Text.Json;
using CuiGuang.Core;

internal static class Rig2DTests
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }

    static void Reject<T>(Action action, string label) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException(label);
    }

    static void Transforms()
    {
        var rig = Rig2D.Blank();
        rig.Bones[0].X = 3;
        rig.Bones[0].Y = 4;
        rig.Bones.Add(new() { Name = "child", Parent = "root", X = 6, Y = 2, Rotation = -90 });
        rig.Slots.Add(new()
        {
            Name = "badge", Bone = "child", X = 1, Y = 2, Width = 8, Height = 6, Rotation = 90
        });
        var clip = rig.Clips[0];
        clip.Keys.Add(new() { Bone = "root", X = 7, Y = 6, ScaleX = 2, ScaleY = 3 });
        rig.Validate();
        static bool Near(Vector2 a, Vector2 b) => Vector2.Distance(a, b) < .0001f;
        Check(Near(rig.Pose(null, 0)[1].Translation, new(1, 10)), "Child offset follows rotated parent");
        var pose = rig.Pose(clip, .75f);
        Check(Near(pose[1].Translation, new(4, 22)), "Unkeyed child inherits animated parent TRS");
        var slot = rig.Slots[0].World(rig, pose);
        Check(Near(slot.Translation, new(7, 26)) &&
            Near(Vector2.Transform(new Vector2(.5f, .5f), slot), new(-2, 34)),
            "Slot size, rotation and offset precede both bone transforms");
    }

    static void Curves()
    {
        var rig = Rig2D.Blank();
        var clip = rig.Clips[0];
        clip.Keys = [
            new() { Bone = "root", Time = .75f, X = 8, Rotation = 360, ScaleX = 2, ScaleY = .5f },
            new() { Bone = "root", Time = .25f }
        ];
        rig.Validate();
        Check(clip.Sample("root", .5f) is { Rotation: 180, ScaleX: 1.5f, ScaleY: .75f },
            "Unsorted keys preserve full turns and interpolate nonuniform scale");
        Check(rig.Pose(clip, 0)[0].Translation.X == 4 && rig.Pose(clip, 1)[0].Translation.X == 4 &&
            rig.Pose(clip, 2.375f)[0].Translation.X == 2, "Wrap across both ends of a sparse looping track");
        clip.Loop = false;
        Check(rig.Pose(clip, 0)[0].Translation.X == 0 && rig.Pose(clip, 2)[0].Translation.X == 8,
            "One-shot tracks hold the first and last keyed values");
        clip.Keys[1].Curve = "smooth";
        Check(clip.Sample("root", .375f).X == 1.25f, "Smoothstep on outgoing key");
        clip.Keys[1].Curve = "step";
        Check(clip.Sample("root", .74f).X == 0 && clip.Sample("root", .75f).X == 8,
            "Step switches exactly at next key");
    }

    static void InvalidData()
    {
        static void Invalid(Action<Rig2D> edit, string label)
        {
            var rig = Rig2D.Blank();
            edit(rig);
            Reject<InvalidDataException>(rig.Validate, label);
        }
        Invalid(r => r.Bones[0].Parent = "root", "Self parent");
        Invalid(r => r.Bones.Add(new() { Name = "root" }), "Duplicate bone");
        Invalid(r => r.Bones[0].Length = float.NaN, "Nonfinite bone");
        Invalid(r => r.Slots.Add(new() { Name = "badge", Bone = "missing" }), "Dangling slot");
        Invalid(r => r.Slots.Add(new() { Name = "badge", Bone = "root", Color = "#ZZZZZZ" }), "Invalid color");
        foreach (string path in new[] { "Assets/../escape.png", "Assets/a\\b.png", "Assets/a.jpg", "C:/a.png" })
            Invalid(r => r.Slots.Add(new() { Name = "a", Bone = "root", Shape = "image", Texture = path }), path);
        Invalid(r => r.Clips[0].Keys = [new() { Bone = "root" }, new() { Bone = "root" }], "Duplicate key");
        Invalid(r => r.Clips[0].Keys.Add(new() { Bone = "root", Time = 2 }), "Out-of-range time");
        Invalid(r => r.Bones[0].ScaleX = 0, "Singular bind transform");
        Invalid(r => r.Clips[0].Keys.Add(new() { Bone = "root", ScaleX = float.NaN }), "Invalid scale");
        Invalid(r =>
        {
            for (int i = 0; i < 6; i++)
            {
                string name = $"link{i}";
                r.Bones.Add(new() { Name = name, Parent = r.Bones[^1].Name });
                r.Clips[0].Keys.Add(new() { Bone = name, ScaleX = 5 });
            }
        }, "Excessive accumulated transform");
        foreach (string json in new[] { """{"version":1,"version":2}""", """{"unknown":1}""" })
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            Reject<JsonException>(() => Rig2D.Read(stream), "Reject ambiguous or unknown fields");
        }
    }

    static void Storage(string root)
    {
        string path = Path.Combine(root, "星灯.cgrig2d");
        var sample = Rig2D.Sample();
        sample.Save(path, overwrite: false);
        var a = Rig2D.Load(path);
        var b = Rig2D.Load(path);
        Check(a.Revision.Length > 0 && a.Revision == sample.Revision &&
            a.Clips.Select(c => c.Name).SequenceEqual(["待机", "行走", "挥手"]) &&
            a.Slots.Select(s => s.Name).SequenceEqual(sample.Slots.Select(s => s.Name)),
            "Sample clips, draw order and revision round trip");
        Reject<IOException>(() => Rig2D.Blank().Save(path, overwrite: false), "Exclusive create");
        a.Clips[0].Name = "A";
        b.Clips[0].Name = "B";
        static bool Edit(Rig2D rig, string path)
        {
            try { rig.Save(path, expectedRevision: rig.Revision); return true; }
            catch (IOException) { return false; }
        }
        var one = Task.Run(() => Edit(a, path));
        var two = Task.Run(() => Edit(b, path));
        Task.WaitAll(one, two);
        var saved = Rig2D.Load(path);
        Check(one.Result != two.Result && saved.Revision == (one.Result ? a : b).Revision &&
            saved.Clips[0].Name == (one.Result ? "A" : "B"), "One writer wins for the same base revision");
        Reject<IOException>(() => sample.Save(path, expectedRevision: sample.Revision), "Reject stale update");
        Check(Rig2D.Load(path).Revision == saved.Revision &&
            !Directory.EnumerateFiles(root, "星灯.cgrig2d.*.tmp").Any(), "Conflicts preserve disk state without leftovers");
    }

    internal static void Run(string root)
    {
        Transforms();
        Curves();
        InvalidData();
        Storage(root);
        Console.WriteLine("PASS  2D skeletal poses / slot transforms / curves / validation / revision conflicts");
    }
}

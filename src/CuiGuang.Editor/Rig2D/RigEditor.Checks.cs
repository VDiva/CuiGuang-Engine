using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;

namespace CuiGuang.Editor;

internal sealed partial class RigEditor
{
    // Optional integration check. Requires an activated local Spine installation.
    internal static void CheckSpine(string output)
    {
        var db = ProjectDatabase.Create(Path.Combine(output, "SpineTest"), "2d");
        string path = Path.Combine(db.AssetRoot, "星灯 IK.spine");
        var rig = Rig2D.RiggedSample();
        RigSpineProject.Export(rig, db.Root, path);
        var loaded = RigSpineProject.Import(db.Root, path, out var notes);
        loaded.Save(Path.ChangeExtension(path, ".cgrig2d"), false);
        File.WriteAllLines(Path.Combine(output, "notes.txt"), notes);
        if (loaded.Ik.Count != 1 || loaded.Slots.Count(s => s.Mesh != null) != 5 ||
            loaded.Clips.Count != 3 || !loaded.Clips.All(c => c.Keys.Exists(k => k.Bone == loaded.Ik[0].Target)))
            throw new InvalidDataException("Spine project lost animation data.");
        foreach (var clip in rig.Clips)
        {
            var copy = loaded.Clips.Single(c => c.Name == clip.Name);
            foreach (float t in new[] { 0, clip.Duration * .35f, clip.Duration * .75f })
            {
                var pose = rig.Pose(clip, t);
                var actual = loaded.Pose(copy, t);
                foreach (var slot in rig.Slots.Where(s => s.Mesh != null))
                {
                    var a = slot.Mesh!.Deform(rig, pose);
                    var b = loaded.Slots.Single(s => s.Name == slot.Name).Mesh!.Deform(loaded, actual);
                    if (a.Any(p => !b.Any(q => System.Numerics.Vector2.Distance(p, q) < 1)))
                        throw new InvalidDataException($"Spine mesh drift in {clip.Name} / {slot.Name} at {t}.");
                }
            }
        }
    }

    // Exercise the same editor, coordinate conversion, history and render paths offscreen.
    internal static void Check(string output)
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        var db = ProjectDatabase.Create(Path.Combine(output, "Rig2D"), "2d");
        string path = Path.Combine(db.AssetRoot, "星灯.cgrig2d");
        Rig2D.Sample().Save(path, false);
        using var editor = new RigEditor(db.Root, path) { UseLayoutRounding = true };
        System.Windows.Documents.TextElement.SetFontFamily(editor, new("Microsoft YaHei UI"));
        void Capture(string name, int w = 1290, int h = 790)
        {
            editor.Measure(new(w, h));
            editor.Arrange(new Rect(0, 0, w, h));
            editor.UpdateLayout();
            editor.board.Fit();
            editor.UpdateLayout();
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(editor);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, name + ".png"));
            png.Save(stream);
        }

        editor.clip = 2;
        int elbow = editor.rig.BoneIndex("forearm.R");
        editor.Seek(elbow, editor.CurrentClip.Keys.First(k => k.Bone == "forearm.R" && k.Time > .5f).Time);
        Capture("rig2d");
        Require(!editor.Dirty && editor.KeyAtTime != null, "Opening a clip dirtied the character.");
        var board = editor.board;
        var start = board.Joint(elbow, .7f);
        var axis = board.Joint(elbow, 0);
        var end = axis + new System.Windows.Vector(-(start.Y - axis.Y), start.X - axis.X);
        float angle = editor.KeyAtTime!.Rotation;
        board.Begin(start);
        board.Drag(end);
        board.Finish();
        Require(editor.Dirty && editor.bone == elbow && Math.Abs(editor.KeyAtTime!.Rotation - angle + 90) < .01f,
            "An arm drag must rotate in parent coordinates.");
        editor.Undo();
        Require(!editor.Dirty && editor.KeyAtTime!.Rotation == angle, "One undo per drag.");
        editor.Redo();
        editor.MoveKey(elbow, editor.time, .57f);
        Require(editor.KeyAtTime?.Time == .57f, "Retime a key.");
        editor.DeleteKey();
        Require(editor.KeyAtTime == null, "Remove a key.");
        editor.InsertKey();
        editor.DuplicateClip();
        editor.AddClip();
        editor.DeleteClip();
        editor.Mode(true);
        editor.AddBone();
        editor.Edit(() => editor.RenameBone("手指"));
        editor.AddSlot();
        editor.Order(-1);
        editor.Save(path);
        Require(!editor.Dirty && Rig2D.Load(path).Slots[^2].Bone == "手指", "Save a newly attached part.");
        Capture("layers", 920, 510);
        editor.Template(Rig2D.Blank());
        Capture("blank", 920, 510);
        editor.DrawTool();
        var tip = board.Joint(0, 1);
        board.Begin(tip);
        board.Drag(new Point(tip.X + 70, tip.Y));
        board.Finish();
        Require(editor.Bone.Parent == "root" && editor.Bone.X == 80 &&
            Math.Abs(editor.Bone.Rotation + 90) < .01f, "Draw in the rotated parent's space.");
        editor.AddSlot();
        editor.Mode(false);
        editor.InsertKey();
        editor.Save(Path.Combine(db.AssetRoot, "空白.cgrig2d"));
        Require(editor.KeyAtTime != null && editor.rig.Bones.Count == 2, "Build from scratch.");
        editor.Template(Rig2D.RiggedSample());
        editor.clip = 2;
        var ik = editor.rig.Ik.Single();
        int target = editor.rig.BoneIndex(ik.Target);
        editor.Seek(target, .75f);
        Capture("rig2d-ik");
        var point = board.Joint(target, 0);
        var original = editor.Encode();
        board.Begin(point);
        board.Drag(new Point(point.X + 22, point.Y - 8));
        board.Finish();
        Require(editor.bone == target && editor.KeyAtTime != null && !original.SequenceEqual(editor.Encode()),
            "Drag an IK target in the rotation tool.");
        editor.Undo();
        Require(original.SequenceEqual(editor.Encode()), "IK drag history.");
        editor.Mode(true);
        editor.Edit(() => editor.RenameBone("手腕目标"));
        Require(editor.rig.Ik.Single().Target == "手腕目标", "IK references after rename.");
        editor.Undo();
        int scarf = editor.rig.BoneIndex("scarf");
        editor.SelectPart(scarf, editor.rig.Slots.FindIndex(s => s.Name == "scarf.ribbon"));
        editor.Brush();
        editor.radius = 17;
        Capture("rig2d-weights");
        original = editor.Encode();
        board.Begin(board.Joint(scarf, .8f));
        board.Drag(board.Joint(scarf, 1));
        board.Finish();
        Require(!original.SequenceEqual(editor.Encode()), "Weight brush changed the mesh.");
        editor.Undo();
        Require(original.SequenceEqual(editor.Encode()), "One undo per weight stroke.");
        editor.Save(Path.Combine(db.AssetRoot, "星灯 IK.cgrig2d"));
        editor.Template(Rig2D.Blank());
        editor.AddSlot();
        editor.Bind("auto");
        Require(editor.brushing && editor.rig.Bones.Count == 4 && editor.rig.Slots.Single().Mesh != null, "Automatic chain.");
        Capture("rig2d-chain", 1060, 670);
        var chain = editor.rig;
        var mesh = chain.Slots.Single().Mesh!;
        var positions = mesh.Deform(chain, chain.Pose(null, 0));
        editor.SelectPart(2);
        editor.Edit(() => editor.PlaceJoint(() => editor.Bone.Y += 10));
        var corrected = mesh.Deform(chain, chain.Pose(null, 0));
        Require(positions.Zip(corrected).All(p => System.Numerics.Vector2.Distance(p.First, p.Second) < .001f),
            "Correcting a joint must keep the painted mesh in place.");
        RigSpine.Check(output);
    }
}

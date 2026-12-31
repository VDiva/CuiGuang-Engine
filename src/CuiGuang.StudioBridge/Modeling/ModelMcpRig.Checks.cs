using System.Numerics;
using System.Text.Json;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    // Run on the initial (untouched) workbench window, before opening project files.
    void CheckMcpRig()
    {
        static void Require(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("工作台 MCP 骨架检查失败 · " + label);
        }
        void Run(string tool, object args, bool edit = true)
        {
            int count = undo.Count;
            McpRig(tool, new Program.McpInput(JsonSerializer.SerializeToElement(args)));
            Require(undo.Count == count + (edit ? 1 : 0), tool + " undo count");
        }
        void Reject(string tool, object args)
        {
            long previous = version;
            int count = undo.Count;
            try { McpRig(tool, new Program.McpInput(JsonSerializer.SerializeToElement(args))); }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
            {
                Require(previous == version && count == undo.Count, tool + " rejected without an edit");
                return;
            }
            throw new InvalidOperationException(tool + " 未拒绝错误参数。");
        }

        var original = model;
        string oldStem = stem;
        double oldRadius = radius;
        try
        {
            var mesh = new ModelDocument();
            mesh.AddPrimitive("cube", Vector3.Zero);
            int face = mesh.AddPrimitive("cube", new(3,0,0));
            Replace(mesh, "MCP 绑骨测试");
            Run("model_bind", new { mode = "quick" });
            Require(model.Bones.Count == 2 && model.Bones[1].Parent == 0, "quick rig");
            History(false);
            Require(model.Bones.Count == 0, "undo quick rig");

            int[] origin = [0,0,0], elbow = [0,1,0], tip = [0,2,0];
            Reject("model_bone_add", new { parent = 0, head = origin, tail = elbow });
            Run("model_bone_add", new { parent = -1, head = origin, tail = elbow, name = "Base" });
            Run("model_bone_add", new { parent = 0, head = elbow, tail = tip });
            Reject("model_bone_edit", new { bone = 1, name = "base" });
            Reject("model_bone_edit", new { bone = 1, tail = elbow });
            Run("model_bone_edit", new { bone = 1, name = "Arm", tail = new[] {0,3,0} });
            Require(model.Bones[1].Name == "Arm" && model.Bones[1].Tail.Y == 3, "bone edit");
            Run("model_bind", new { mode = "auto" });
            Run("model_bind", new { mode = "rigid", bone = 0 });
            Reject("model_bind", new { mode = "part", bone = 1, face = model.FaceCount });
            Run("model_bind", new { mode = "part", bone = 1, face });
            Require(model.Weights[0] == ModelWeight.Rigid(0) && model.Weights[^1] == ModelWeight.Rigid(1), "connected part");
            int[] p = [-1,-1,-1], q = [1,-1,-1];
            Reject("model_weight", new { bone = 2, center = p, radius = 1, strength = .5 });
            Reject("model_weight", new { bone = 1, center = p, radius = 1, strength = 1.1 });
            Run("model_weight", new { bone = 1, points = new[] { p,q }, radius = .25, strength = .5 });
            Require(model.Weights[0].Weight0 == .5f && model.Weights[1].Weight0 == .5f, "paint stroke");
            Run("model_weight", new { bone = 1, center = p, radius = .25, strength = -.5 });
            Require(model.Weights[0] == ModelWeight.Rigid(0), "subtract weight");
            History(false);
            Require(model.Weights[0].Weight0 == .5f, "undo weight");

            Run("model_animation", new { action = "settings", fps = 30, endFrame = 60 });
            History(false);
            Require(endFrame == 48 && model.Fps == 24, "undo time settings");
            History(true);
            Require(endFrame == 60 && model.Fps == 30, "redo time settings");
            Reject("model_animation", new { action = "seek", frame = 61 });
            Reject("model_animation", new { action = "pause", fps = 30 });
            Reject("model_keyframe", new { action = "set", frame = ModelDocument.MaxFrame + 1 });
            Reject("model_keyframe", new { action = "set", frame = 1, rotation = origin });
            Run("model_keyframe", new { action = "set", frame = 0 });
            Run("model_keyframe", new { action = "set", frame = 24, bone = 1, rotation = new[] {0,0,30} });
            Run("model_keyframe", new { action = "set", frame = 24, bone = 1, rotation = new[] {0,0,90} });
            Require(Vector3.Distance(Vector3.Transform(Vector3.UnitY, model.Sample(24)[1]), -Vector3.UnitX) < 1e-5f,
                "absolute local rotation");
            Run("model_animation", new { action = "seek", frame = 12 }, false);
            var half = model.Sample(12)[1];
            Run("model_keyframe", new { action = "set", frame = 36 });
            Require(Quaternion.Dot(half, model.Sample(36)[1]) > .99999f, "copy interpolated pose");
            Reject("model_animation", new { action = "settings", endFrame = 24 });
            Run("model_keyframe", new { action = "delete", frame = 36 });
            Require(model.Keys.Count == 2, "remove pose");
            Run("model_animation", new { action = "play", frame = 0 }, false);
            Require(Playing, "play animation");
            Run("model_animation", new { action = "pause" }, false);
            Require(!Playing, "pause animation");
            Console.WriteLine("PASS workbench MCP bones, binding, weight strokes and pose keys");
        }
        finally
        {
            radius = oldRadius;
            Replace(original, oldStem);
        }
    }
}

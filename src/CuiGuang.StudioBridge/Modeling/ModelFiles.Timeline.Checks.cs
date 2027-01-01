using System.Numerics;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelFiles
{
    static void CheckTimelineData(ModelDocument model, string root)
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("时间轴自检失败 · " + message);
        }
        var action = model.Clips[0];
        action.EndFrame = 30;
        var pose = model.SamplePose(15);
        pose.Translations[0] = new(1,0,2);
        model.SetPose(15, pose);
        action.Events.AddRange([new(0, "Start"), new(15, "Footstep", "Assets/Audio/step.wav"), new(24, "Other", "Assets/Fx/dust.cgfx")]);
        action.SetExpression("眨眼", 0, 0);
        action.SetExpression("眨眼", 15, 1);
        action.SetExpression("眨眼", 30, 0);
        var track = action.Track(0, PropertyPath.translation);
        track.Mode = AnimationInterpolationMode.CUBICSPLINE;
        track.Tangents[15] = (Vector4.UnitX, Vector4.UnitZ);
        model.Poses.Add(new("挥手", model.SamplePose(15)));
        var snapshot = model.Clone();
        var block = action.CopyFrames(new HashSet<int> { 0,15 });
        action.PasteFrames(block, 2, .5, true, model.Bones.Count);
        Require(action.Frames.SequenceEqual([2,10,30]) && track.Tangents[10].Out == Vector4.UnitZ &&
            action.Events.Any(e => e.Frame == 10 && e.Name == "Footstep") && action.Expression("眨眼",10) == 1,
            "批量移动、缩放并保留切线、事件和表情");
        action.PasteFrames(block, 40, 1, false, model.Bones.Count);
        Require(action.EndFrame == 55 && action.Frames.SequenceEqual([2,10,30,40,55]), "批量粘贴扩展时间范围");
        bool rejected = false;
        try { action.PasteFrames(block, 30, 1, false, model.Bones.Count); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected && action.Frames.SequenceEqual([2,10,30,40,55]), "禁止覆盖已有帧");
        action.DeleteFrames(new HashSet<int> { 40,55 });
        model.Poses[0].Pose.Translations[0] = default;
        model.Validate();
        model = snapshot;
        action = model.Clips[0];
        Require(action.Frames.SequenceEqual([0,15,30]) && model.Poses[0].Pose.Translations[0] == new Vector3(1,0,2),
            "撤销快照隔离");
        var section = action.Extract("裁剪", 6, 21, 2);
        Require(section.Events is [{ Frame:9, Name:"Footstep" }] &&
            Math.Abs(section.Expression("眨眼",0) - .4f) < .001f &&
            Math.Abs(section.Expression("眨眼",15) - .6f) < .001f, "裁剪辅助轨道与插值边界");
        var rest = ModelPose.Rest(2);
        var goal = new Vector3(1,1,0);
        model.SolveIk(rest, 1, goal, 2);
        Require(Vector3.Distance(model.Tip(rest,1), goal) < .001f, "两骨 IK 抓取");
        var mirrored = model.MirrorPose(model.MirrorPose(pose));
        Require(mirrored.Rotations.SequenceEqual(pose.Rotations) &&
            mirrored.Translations.SequenceEqual(pose.Translations), "镜像两次复原");
        var loop = model.CloseLoop("循环");
        Require(Vector3.Distance(loop.Translations[0][0],loop.Translations[30][0]) < 1e-5f &&
            Math.Abs(Quaternion.Dot(loop.Keys[0][1], loop.Keys[30][1])) > .9999f, "首尾旋转位移闭合");
        var plant = model.PlantFoot("锁脚",1,0,15);
        for (int f = 0; f <= 15; f++)
        {
            var tip = model.Tip(plant.At(f),1);
            Require(new Vector2(tip.X,tip.Z).Length() < 1e-4f, "接触期间消除水平滑移");
        }
        var layer = new ModelAction { Fps = 60, EndFrame = 30 };
        layer.Store(0,ModelPose.Rest(2));
        var target = ModelPose.Rest(2);
        target.Translations[1] = target.Translations[0] = Vector3.One;
        layer.Store(30,target);
        var mixed = model.Combine("分层",layer,.5f,1,true,-1,0);
        Require(mixed.Translations[15][0] == pose.Translations[0] &&
            mixed.Translations[15][1] == Vector3.One*.5f, "子树叠加保留根动画");
        var transition = model.Combine("过渡",layer,1,-1,false,15,6);
        Require(transition.EndFrame == 30 && transition.Translations[30][1] == Vector3.One &&
            transition.Translations[15][0] == pose.Translations[0], "跨帧率过渡");
        string file = Path.Combine(root,"时间轴.glb");
        Save(model,file);
        var loaded = Load(file);
        Require(loaded.Poses is [{ Name:"挥手" }] && loaded.Poses[0].Pose.Translations[0] == pose.Translations[0] &&
            loaded.Clips[0].Events.SequenceEqual(action.Events) && loaded.Clips[0].Expression("眨眼",15) == 1, "GLB 辅助轨道与姿势库往返");
        var actor = ModelLoader.Load(file);
        string trimmed = Path.Combine(root,"时间轴裁剪.glb");
        File.WriteAllBytes(trimmed,ModelClipExporter.Trim(ReadSource(file),0,.25f,.75f,"动作裁剪"));
        var take = Load(trimmed).Clips[0];
        Require(take.Fps == 120 && take.EndFrame == 60 && take.Events is [{ Name:"Footstep",Frame:30,Asset:"Assets/Audio/step.wav" }],
            "重新打开高采样率样条裁剪片段及事件");
        var animator = actor.Get<AnimatorComponent>()!;
        var calls = new List<string>();
        var paths = new List<string>();
        animator.ClipAssetEvent += (_, asset) => paths.Add(asset);
        animator.ClipEvent += calls.Add;
        animator.Start(actor);
        animator.Update(actor,.6f);
        animator.Update(actor,.5f);
        Require(calls.SequenceEqual(["Start","Footstep","Other","Start"]), "运行时事件顺序与循环");
        Require(paths.SequenceEqual(["Assets/Audio/step.wav","Assets/Fx/dust.cgfx"]) &&
            !AnimatorComponent.IsClipAsset("Assets/../outside.wav") && !AnimatorComponent.IsClipAsset("Assets/logic.cs"),
            "音效与特效相对路径绑定及过滤");
        Console.WriteLine("PASS timeline retiming, IK, layers, clip events and pose library");
    }
}

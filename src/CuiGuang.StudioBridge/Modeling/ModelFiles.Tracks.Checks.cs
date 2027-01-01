using System.Numerics;
using CuiGuang.Core;
using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal static partial class ModelFiles
{
    static void CheckTracks(ModelDocument model, string root)
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("骨骼动作测试失败 · " + message);
        }
        var eight = ModelWeight.From([0,1,2,3,4,5,6,7], [1,1,1,1,1,1,1,1]);
        Require(eight.Count == 8 && eight.Influence(7) == .125f, "保留八组影响");
        var mixed = ModelWeight.Midpoint(ModelWeight.From([0,1,2,3], [1,1,1,1]),
            ModelWeight.From([4,5,6,7], [1,1,1,1]));
        Require(mixed == eight, "细分插值");
        for (int i = 2; i < 8; ++i) model.AddBone(0, Vector3.UnitY, Vector3.UnitY * 2);
        model.Bones[7] = model.Bones[7] with
        {
            Name = "Head", RestRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, .35f),
            RestScale = new Vector3(.75f,1.5f,.5f)
        };
        model.Weights[0] = model.Weights[1] = eight;
        model.Materials[0] = model.Materials[0] with { Name = "肤色与面容" };
        model.PaintWeight(7, Vector3.Zero, .1f, .25f, new HashSet<int> { 6 });
        Require(model.Weights[0].Influence(7) == .375f && model.Weights[0].Influence(6) == .125f,
            "绘制第八骨不改动锁定权重");
        var pose = model.SamplePose(30);
        pose.Translations[7] = new Vector3(4,0,0);
        pose.Scales[7] = new Vector3(1,2,3);
        pose.Rotations[7] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -.65f);
        model.SetPose(30, pose);
        var action = model.Clips[0];
        action.Track(7, PropertyPath.scale).Mode = AnimationInterpolationMode.STEP;
        var curve = action.Track(7, PropertyPath.translation);
        curve.Mode = AnimationInterpolationMode.CUBICSPLINE;
        curve.Frames = [0,30];
        curve.Tangents[0] = (default, Vector4.UnitX);
        var before = model.SamplePose(15);
        Require(before.Scales[7] == Vector3.One && Math.Abs(before.Translations[7].X - 2.125f) < 1e-6f,
            "各轨道独立插值");
        var crop = action.Extract("局部片段", 6, 24, 8);
        Require(Vector3.Distance(crop.Sample(9,8).Translations[7], before.Translations[7]) < 1e-5f &&
            crop.Sample(9,8).Scales[7] == Vector3.One, "裁剪三次样条和阶梯轨道");
        var path = Path.Combine(root, "八骨与TRS.glb");
        Save(model, path);
        var loaded = Load(path);
        Require(loaded.Weights[1] == eight && loaded.Clips[0].Track(7, PropertyPath.scale).Mode == AnimationInterpolationMode.STEP,
            "重开八骨蒙皮和阶梯轨道");
        var sampled = loaded.SamplePose(15);
        Require(Vector3.Distance(sampled.Translations[7], before.Translations[7]) < 1e-5f &&
            sampled.Scales[7] == Vector3.One && loaded.SamplePose(30).Scales[7] == pose.Scales[7], "TRS 采样往返");
        var actor = ModelLoader.Load(path);
        Require(actor.Meshes[0].ToonHeadWeights is [96,32,0], "第二组头部权重");
        var animator = actor.Get<AnimatorComponent>()!;
        animator.Loop = false;
        animator.Start(actor);
        animator.Update(actor, .5f);
        var expected = model.Deform(before);
        var reopened = loaded.Deform(sampled);
        for (int i = 0; i < expected.Length; i++)
            Require(Vector3.Distance(expected[i], reopened[i]) < 1e-5f &&
                Vector3.Distance(expected[i], actor.Meshes[0].Vertices[i].Position) < 1e-5f,
                "引擎、重开与工作台八骨蒙皮一致");
        var clone = loaded.Clone();
        clone.Clips[0].Translations[30][7] = Vector3.Zero;
        clone.Clips[0].Tracks[(7,PropertyPath.translation)].Tangents.Clear();
        Require(loaded.SamplePose(15).Translations[7] == sampled.Translations[7], "撤销副本隔离轨道与切线");
        loaded.SetKey(12, loaded.Sample(12));
        var second = Path.Combine(root, "八骨编辑.glb");
        Save(loaded, second);
        var saved = ReadSource(second);
        var track = saved.LogicalSkins[0].Joints[7].GetCurveSamplers(saved.LogicalAnimations[0]).Translation;
        Require(track.InterpolationMode == AnimationInterpolationMode.CUBICSPLINE &&
            track.GetCubicKeys().Select(k => k.Item1).SequenceEqual([0f,1f]), "插入旋转帧不重采样其他轨道");
        loaded.RemoveKey(12);
        loaded.Validate();

        // A transform above the skinned joints can provide root motion.
        // Re-exporting this layer must not key every unrelated joint.
        var sparse = BuildGlb(model);
        var helper = sparse.LogicalSkins[0].Joints[0].VisualParent!;
        helper.Name = "Armature";
        var layer = sparse.CreateAnimation("仅位移");
        layer.CreateTranslationChannel(helper, new Dictionary<float,Vector3>
            { [0] = Vector3.Zero, [1] = Vector3.UnitZ }, true);
        var source = Path.Combine(root, "辅助节点.glb");
        sparse.SaveGLB(source);
        var edited = Load(source);
        edited.ActiveClip = 1;
        Require(edited.Bones.Count == 9 && edited.Bones[0].Parent == 8 &&
                edited.SamplePose(15).Translations[8] == .5f * Vector3.UnitZ,
            "保留驱动骨架的动画辅助节点");
        edited.SetPose(15, edited.SamplePose(15));
        var result = BuildGlb(edited).LogicalAnimations[1];
        Require(result.Channels.Count == 1 && result.Channels[0].TargetNodePath == PropertyPath.translation &&
            result.Channels[0].GetTranslationSampler().GetLinearKeys().Count() == 3, "仅位移层与显式插帧");
        var automatic = model.Clone();
        automatic.AutoWeights(4);
        Require(automatic.Weights[1].Count == 4, "自动绑定四骨");
        automatic.AutoWeights(8);
        Require(automatic.Weights[1].Count == 8, "自动绑定八骨");
    }
}

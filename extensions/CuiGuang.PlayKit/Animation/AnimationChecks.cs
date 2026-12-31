using System.Numerics;

namespace CuiGuang.PlayKit.Animation;

public static class AnimationChecks
{
    public static void Run()
    {
        static void Check(bool ok, string name)
        {
            if (!ok) throw new InvalidOperationException("动作检查失败 · " + name);
        }
        static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a,b) < .00025f;
        var rig = new Skeleton([
            new("base", -1, new JointPose(Vector3.Zero)),
            new("mid", 0, new JointPose(Vector3.UnitY)),
            new("end", 1, new JointPose(Vector3.UnitY))]);
        var pose = new Pose(rig);
        Vector3 goal = new(.6f, 1, .25f);
        Check(pose.SolveTwoBone("end", goal, Vector3.UnitX) < .0001f, "三维 IK 定点");
        Check(Math.Abs(pose.SolveTwoBone("end", new Vector3(0, -5, 0), -Vector3.UnitY) - 3) < .001f, "超距与共线极点");
        pose.Reset();
        var idle = new MotionClip("idle", rig, 1, Vector3.Zero, new Dictionary<string,MotionKey[]>());
        var motion = new MotionClip("run", rig, .5f, Vector3.UnitZ,
            new Dictionary<string,MotionKey[]> { ["base"] = [new(0, new(Vector3.Zero)), new(1, new(Vector3.UnitX))] },
            [new(0, "a"), new(.5f, "b")]);
        var tree = new MotionTree((0, idle), (2, motion));
        Check(Near(tree.Advance(pose, 1, .375f), new(0,0,.375f)) && Near(pose.World[0].Position, new(.25f,0,0)), "步幅、根位移与混合");
        var received = new List<string>();
        motion.Notify(.5, 2.5, received.Add);
        Check(string.Concat(received) == "abab", "跨循环事件去重");
        var longer = new Pose(new Skeleton([
            new("root", -1, new JointPose(Vector3.Zero)),
            new("mid", 0, new JointPose(Vector3.UnitY * 2)),
            new("end", 1, new JointPose(Vector3.UnitY * 2))]));
        longer.Retarget(pose, 2, new Dictionary<string,string> { ["root"] = "base" });
        Check(Near(longer.World[2].Position, new(.5f,4,0)), "骨长与命名映射");
        var overlay = new Pose(rig);
        overlay.Local[1] = new(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
        pose.Layer(overlay, rig.Branch("mid"), 1);
        Check(Near(pose.World[2].Position, new(-.75f,1,0)), "局部遮罩分层");
        var gear = new AttachmentSet([new Socket("grip", "end", new JointPose(Vector3.UnitY))]);
        gear.Equip(new("weapon", "knife", "grip", new JointPose(Vector3.Zero)));
        gear.Equip(new("weapon", "dagger", "grip", new JointPose(Vector3.Zero)));
        var hand = gear.Get(pose, "weapon");
        Check(hand.HasValue && hand.Value.Item == "dagger" && Near(hand.Value.World.Position, new(-1.75f,1,0)) &&
            gear.Remove("weapon") && gear.Get(pose, "weapon") == null, "挂点跟随与替换");
        var trainer = new TrainingRig { Speed = 0, StepHeight = .18f, Tall = true };
        trainer.Advance(.012f);
        Check(Math.Abs(trainer.Point("LFoot").Y - .285f) < .001f, "脚底贴台阶");
        trainer.Speed = 3.6f;
        trainer.Attack();
        for (int i = 0; i < 60; i++) trainer.Advance(1f / 60);
        Check(trainer.EventCount >= 5 && trainer.Travel.Z > 4, "奔跑叠加挥刃");
        trainer.Fall();
        for (int i = 0; i < 250; i++) trainer.Advance(1f / 60);
        Check(trainer.Point("Head").Y < .55f, "重力倒地");
        var positions = trainer.Fallen!.Positions;
        for (int i = 1; i < positions.Length; i++)
        {
            var bone = trainer.Body.Rig[i];
            var length = Vector3.Distance(positions[i], positions[bone.Parent]);
            Check(positions[i].Y >= .04f && Math.Abs(length - bone.Bind.Position.Length()) < .024f, "布娃娃约束 " + bone.Name);
        }
        trainer.Rise();
        Check(trainer.Fallen == null && trainer.Point("Head").Y > 1.5f, "恢复动画");
        var model = SharpGLTF.Schema2.ModelRoot.CreateModel();
        var scene = model.UseScene(0);
        var root = scene.CreateNode("Pivot");
        root.LocalMatrix = Matrix4x4.CreateScale(2);
        var tip = root.CreateNode("Marker");
        tip.LocalMatrix = Matrix4x4.CreateTranslation(Vector3.UnitY);
        model.CreateAnimation("move").CreateTranslationChannel(tip,
            new Dictionary<float,Vector3> { [0] = Vector3.UnitY, [1] = Vector3.UnitY + Vector3.UnitX }, true);
        var clips = new GlbClips(model.WriteGLB().ToArray());
        var playback = new GlbPlayback(clips.Bake(0));
        playback.Advance(.5f, trainer.Body);
        Check(!playback.CanMap && Near(playback.Original.World[clips.Rig["Marker"]].Position, new(1, 2, 0)), "GLB 层级缩放、轨道采样和骨线回退");

        var human = SharpGLTF.Schema2.ModelRoot.CreateModel();
        var scene2 = human.UseScene(0);
        var body = TrainingRig.MakeBody(false);
        var joints = new SharpGLTF.Schema2.Node[body.Count];
        for (int i = 0; i < body.Count; i++)
        {
            var bone = body[i];
            joints[i] = i == 0 ? scene2.CreateNode(bone.Name) : joints[bone.Parent].CreateNode(bone.Name);
            joints[i].LocalMatrix = Matrix4x4.CreateTranslation(bone.Bind.Position);
        }
        human.CreateSkin("Body").BindJoints(Matrix4x4.Identity, joints);
        int elbow = body["RElbow"];
        human.CreateAnimation("reach").CreateTranslationChannel(joints[elbow],
            new Dictionary<float,Vector3> { [0] = body[elbow].Bind.Position, [1] = new(.3f, 0, 0) }, true);
        var retarget = new GlbPlayback(new GlbClips(human.WriteGLB().ToArray()).Bake(0));
        retarget.Advance(.9f, trainer.Body);
        Check(retarget.CanMap && trainer.Point("RElbow").X > trainer.Point("RShoulder").X + .24f, "GLB 人形重定向");
    }
}

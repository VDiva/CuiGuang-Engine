using System.Numerics;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    void CheckPhysics(string folder)
    {
        static void Require(bool success, string test)
        {
            if (!success) throw new InvalidOperationException("模型运动测试失败 · "+test);
        }
        Replace(Demo(), "物理与动作");
        SetStage(Stage.Physics);
        ChooseBone(1);
        var original = model.Vertices.ToArray();
        Edit(() =>
        {
            model.GenerateColliders(CollisionShape.Box,true);
            model.SetupJoints();
            model.SetupJoints(new ModelJoint(1, .095f, 28, ModelJointMode.Strand));
            model.Physics.Dynamic = true;
            model.Physics.Mass = 1.5f;
            model.Physics.Bounce = .2f;
        }, "物理测试");
        Require(model.Physics.Colliders.Count == model.Parts().Length && model.Physics.Colliders.Count > 1, "复合碰撞");
        var frames = Physics.PreviewDrop(model.Physics,.7f,Vector3.Zero);
        Require(Math.Abs(frames[0].Translation.Y-.7f)<1e-4f && frames[90].Translation.Y < .35f &&
            frames.All(x => float.IsFinite(x.Translation.LengthSquared())), "Bepu 复合刚体落地");
        foreach (var shape in new[]{ CollisionShape.Sphere, CollisionShape.Capsule })
        {
            var copy = model.Clone();
            copy.GenerateColliders(shape,false);
            copy.Validate();
            Require(copy.Physics.Colliders.Count == 1 && model.Physics.Colliders.Count > 1, "克隆隔离");
        }
        var file = Path.Combine(folder,$"运动与碰撞-{Guid.NewGuid():N}.glb");
        ModelFiles.Save(model,file);
        var read = ModelFiles.Load(file);
        Require(read.Physics.Colliders.SequenceEqual(model.Physics.Colliders) && read.Physics.Joints.SequenceEqual(model.Physics.Joints), "物理 GLB 往返");
        var actor = ModelLoader.Load(file);
        var animator = actor.Get<AnimatorComponent>()!;
        Require(actor.Get<RigidBodyComponent>()?.Mass == 1.5f && actor.Components.OfType<ColliderComponent>().Count() == read.Physics.Colliders.Count &&
            animator.Tracks?.Dynamics?.Springs is [{ Bone: "前臂", LocalTail: not null }], "场景组件");
        animator.Start(actor);
        for (int i=0; i<30; i++) animator.Update(actor,1f/60);
        var projectFile = Path.ChangeExtension(file, ".cgmodel");
        ProjectSnapshot().Write(projectFile, File.GetLastWriteTimeUtc(projectFile));
        Require(ModelProject.Read(projectFile).Mesh.Physics.Joints.SequenceEqual(model.Physics.Joints), "工程设置");
        var originalClip = model.Clips[0];
        foreach (var mode in Enum.GetValues<ModelSimulation>())
        {
            Simulate(mode,6,new(1.4f,0,2));
            Stop();
            Seek(12);
            var action = simulation!;
            Require(Playing == false && action.Keys.Count == endFrame+1 && action.Keys.Values.All(v =>
                v.All(q => Math.Abs(q.LengthSquared()-1)<1e-3f)) && model.Vertices.SequenceEqual(original), mode.ToString());
            Require(Math.Abs(Quaternion.Dot(action.Keys[12][1],model.Sample(12)[1]))<.99999f || mode == ModelSimulation.Ragdoll,
                "动态响应 "+mode);
            if (mode == ModelSimulation.Impact)
                Require(action.Keys[1][1] == model.Sample(1)[1] && Math.Abs(Quaternion.Dot(action.Keys[18][0],model.Sample(18)[0]))>.99999f,
                    "局部受击范围");
            if (mode == ModelSimulation.Ragdoll)
                Require(action.Translations.Values.Any(v=>v[0].LengthSquared()>.0001f),"布娃娃根位移");
        }
        var fabric = model.Clone();
        fabric.SetupJoints(new ModelJoint(0,.1f,15,ModelJointMode.Cloth),true);
        var cloth = fabric.Simulate("布料",ModelSimulation.Dynamics,1,0,Vector3.Zero);
        Require(cloth.Keys.All(k => Math.Abs(Quaternion.Dot(k.Value[1],fabric.Sample(k.Key)[1])) >= MathF.Cos(7.51f*Rad)), "布料摆角限制");
        bool rejected = false;
        try { model.Simulate("无效",ModelSimulation.Impact,1,0,new(float.PositiveInfinity)); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "非有限冲量拦截");
        BakeSimulation();
        Require(model.Clips.Count == 2 && model.Clips[0] == originalClip && stage == Stage.Pose && simulation == null, "物理烘焙副本");
        History(false);
        Require(model.Clips.Count == 1, "物理单步撤销");
        CheckChoreography(folder);
        Console.WriteLine("PASS physics, drop, springs, cloth, ragdoll, hit, GLB, project and runtime");
    }

    void CheckChoreography(string folder)
    {
        static void Require(bool success, string test)
        {
            if (!success) throw new InvalidOperationException("动作编排测试失败 · "+test);
        }
        Replace(Demo(), "动作编排");
        ChooseBone(1);
        Scrub(12);
        var target = model.Tip(model.SamplePose(24),1);
        var goal = new ModelEffector(1,target,1);
        motionTab = 5;
        effectors[1] = goal;
        showBody = true;
        Refresh();
        var origin = view.Project(target);
        long before = version;
        Begin(origin, System.Windows.Input.MouseButton.Left, capture:false);
        Move(origin + new System.Windows.Vector(20,0));
        Finish(false);
        Require(effectors[1].Target != target && version == before, "拖动目标不修改源关键帧");
        effectors.Clear();
        showBody = false;
        var aim = goal with { Aim = true };
        var result = model.SamplePose(12);
        model.SolveBodyPose(result,[new(0,model.Tip(result,0),1),goal],0);
        Require(Vector3.Distance(model.Tip(result,1),target)<.002f, "多目标 IK");
        var aimed = model.ConstrainMotion("瞄准",10,15,[aim],0);
        Require(Vector3.Distance(model.Tip(aimed.At(12),1),target)<.002f &&
            Math.Abs(Quaternion.Dot(aimed.At(9).Rotations[1],model.Sample(9)[1]))>.99999f,"定向瞄准");
        var warp = model.Warp("扭曲",1,5,24,new(2,0,1),90);
        Require(Vector3.Distance(warp.At(24).Translations[0]+model.Bones[0].Head,new(2,0,1))<.0001f &&
            warp.At(5).Translations[0] == Vector3.Zero, "轨迹终点");
        model.Clips.Add(warp);
        var other = CurrentAction.Clone();
        other.Name = "双人回应";
        other.Fps = 48;
        other.Events.Add(new(24,"回应"));
        other.SetExpression("眨眼",24,1);
        model.Clips.Add(other);
        var matches = model.MatchMotion(12,1,4,default,0);
        Require(matches.Length == 2 && matches[0].Cost <= matches[1].Cost, "姿态与速度匹配");
        var join = model.JoinMatch("衔接",matches[0],12,4);
        Require(join.EndFrame >= 16 && join.At(12).Translations[0]==model.SamplePose(12).Translations[0],"衔接根位移");
        var pair = new ModelPair(2,1,1,16,24,6,Vector3.UnitX,180,true);
        motionTab = 7;
        SavePair(pair);
        var (a,b) = (CurrentAction,model.Clips[^1]);
        Require(a.EndFrame == b.EndFrame && a.Fps == b.Fps && b.Events.Contains(new(16,"回应")) &&
            a.Events.Contains(new(16,"PairSync")) && b.Expression("眨眼",16)==1 && view.PartnerPose?.Length == 2 &&
            Vector3.Distance(model.Tip(a.At(16),1),model.Tip(b.At(16),1))<.001f, "双人同步与接触");
        foreach (int tab in new[]{4,5,6,7,1})
        {
            motionTab = tab;
            Refresh();
        }
        if (projectRoot != null)
        {
            var directory = Path.Combine(projectRoot,"Assets");
            string name = $"预览测试-{Guid.NewGuid():N}";
            var effect = Path.Combine(directory,name+".cgfx");
            FxPresets.Create(1).Save(effect);
            var wave = Path.Combine(directory,name+".wav");
            // Three windows of silence, non-musical test signal and silence. Never sent to an output device.
            using (var writer = new NAudio.Wave.WaveFileWriter(wave,new NAudio.Wave.WaveFormat(8000,16,1)))
            {
                for (int i=0;i<8000;i++) writer.WriteSample(i is >=2000 and <4000 ? .35f : 0);
            }
            CurrentAction.Events.Add(new(2,"对白","Assets/"+Path.GetFileName(wave)));
            CurrentAction.Events.Add(new(2,"火花","Assets/"+Path.GetFileName(effect)));
            string path = ResolveCue(CurrentAction.Events[^2].Asset!);
            int last = CurrentAction.GenerateMouth("张嘴",2,path,1,.03f);
            Require(last==26 && CurrentAction.Expression("张嘴",2)==0 && CurrentAction.Expression("张嘴",11)>.95f &&
                CurrentAction.Expression("张嘴",26)==0, "音量口型");
            eventPreview = true;
            Scrub(5);
            Require(view.Cue != null && view.CueParticles.Length > 0, "事件与粒子窗口");
            ReleaseEventPreview();
        }
        model.Validate();
        SetStage(Stage.Physics);
        model.GenerateColliders(CollisionShape.Capsule,false);
        model.SetupJoints();
        Refresh();
        Console.WriteLine("PASS motion matching, warp, full-body IK, aim, synchronized actors, mouth and effect cues");
    }
}

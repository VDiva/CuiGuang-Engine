using System.Numerics;
using System.Windows.Controls;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    ModelAction? simulation;
    Matrix4x4[]? drop;
    int dropIndex, colliderIndex;
    long physicsVersion = -1;
    bool showVolumes = true;

    void ClearSimulation()
    {
        simulation = null;
        drop = null;
        dropIndex = 0;
        physicsVersion = -1;
    }

    ModelPose? PreviewMotion()
    {
        if (stage != Stage.Physics || physicsVersion != version) ClearSimulation();
        view.DropTransform = drop?[dropIndex];
        view.PhysicsGuides = stage == Stage.Physics && showVolumes;
        view.ActiveVolume = colliderIndex;
        if (stage == Stage.Pose && model.Bones.Count > 0) return ChoreographyPose();
        if (stage != Stage.Physics || model.Bones.Count == 0) return null;
        view.ExpressionVertices = expressions?.SampleExpressions(model, CurrentAction, frame);
        return simulation?.Sample(frame, model.Bones.Count) ?? model.SamplePose(frame);
    }

    bool AdvancePhysics()
    {
        if (drop != null)
        {
            dropIndex = Math.Min(drop.Length - 1, firstFrame + (int)(playTime.Elapsed.TotalSeconds * 120));
            Render();
            if (dropIndex >= drop.Length - 1) Stop();
        }
        else if (simulation != null)
        {
            int f = firstFrame + (int)(playTime.Elapsed.TotalSeconds * model.Fps);
            if (f != frame) Seek(f);
            if (f >= endFrame) Stop();
        }
        else return false;
        return true;
    }

    bool PlaySimulation()
    {
        if (drop == null && simulation == null) return false;
        if (drop != null) firstFrame = dropIndex < drop.Length - 1 ? dropIndex : 0;
        else firstFrame = frame < endFrame ? frame : 0;
        playTime.Restart();
        timer.Start();
        play.Content = Caption("pause", "暂停");
        return true;
    }

    void Simulate(ModelSimulation mode, int hit, Vector3 velocity)
    {
        Stop();
        string suffix = mode switch
        {
            ModelSimulation.Impact => "受击", ModelSimulation.Ragdoll => "布娃娃", _ => "动力学"
        };
        string prefix = CurrentAction.Name + "_" + suffix, name = prefix;
        for (int i = 2; model.Clips.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++) name = prefix + i;
        var take = model.Simulate(name, mode, CurveBone, hit, velocity);
        ClearSimulation();
        physicsVersion = version;
        simulation = take;
        frame = mode == ModelSimulation.Dynamics ? 0 : hit;
        Refresh();
        PlaySimulation();
        Tell($"预览 {suffix}  ·  片段尚未写入，可拖动时间轴检查。");
    }

    void BakeSimulation()
    {
        if (physicsVersion != version || simulation is not {} take)
            throw new InvalidOperationException("请先预览骨骼物理，再烘焙动作。");
        Edit(() =>
        {
            model.Clips.Add(take);
            model.ActiveClip = model.Clips.Count - 1;
            frame = 0;
        }, "已烘焙新的动作。");
        SetStage(Stage.Pose);
        Tell($"已生成「{take.Name}」，原动作保留。");
    }

    partial void PhysicsPanel()
    {
        var state = model.Physics;
        string scope = $"phys.{version}.";
        var colliders = state.Colliders;
        colliderIndex = Math.Clamp(colliderIndex, 0, Math.Max(0, colliders.Count - 1));
        Section(actions, "自动碰撞体");
        void Fit(CollisionShape shape, bool parts = false) => Edit(() =>
        {
            model.GenerateColliders(shape, parts);
            colliderIndex = 0;
        }, "已重新生成碰撞体与预览地面。");
        Duo(actions, Wrap("整体盒", () => Fit(CollisionShape.Box)), Wrap("分件盒", () => Fit(CollisionShape.Box, true)));
        Duo(actions, Wrap("包围球", () => Fit(CollisionShape.Sphere)), Wrap("胶囊", () => Fit(CollisionShape.Capsule)));
        actions.Children.Add(Wrap(showVolumes ? "隐藏碰撞轮廓" : "显示碰撞轮廓",
            () => { showVolumes = !showVolumes; Refresh(); }, showVolumes));
        Section(actions, "物理预览");
        var velocity = Triplet(actions, "初速", new(1.6f, .5f, .2f), "test.velocity");
        if (colliders.Count > 0)
        {
            var height = Numeric(actions, "下落高度", .5f, "test.height");
            actions.Children.Add(Wrap("模拟刚体下落 · 3 秒", () =>
            {
                Stop();
                var frames = Physics.PreviewDrop(model.Physics, height(), velocity());
                ClearSimulation();
                drop = frames;
                physicsVersion = version;
                Refresh();
                PlaySimulation();
                Tell("按动态刚体预览，场景中的静态设置不受影响。");
            }));
        }
        if (model.Bones.Count > 0)
        {
            var hit = Integer(actions, "受击帧", Math.Min(frame, endFrame - 1), "test.hit");
            Duo(actions, Wrap("局部受击", () => Simulate(ModelSimulation.Impact, hit(), velocity())),
                Wrap("布娃娃", () => Simulate(ModelSimulation.Ragdoll, hit(), velocity())));
            actions.Children.Add(Wrap("模拟头发与布料", () => Simulate(ModelSimulation.Dynamics, 0, Vector3.Zero)));
        }
        Duo(actions, Wrap("播放/暂停", () =>
        {
            if (Playing) Stop();
            else if (!PlaySimulation()) throw new InvalidOperationException("请先选择一种模拟。");
        }), Wrap("退出预览", () => { Stop(); ClearSimulation(); Refresh(); }));
        if (model.Bones.Count > 0)
        {
            var bake = Wrap("烘焙为新动作", BakeSimulation);
            bake.IsEnabled = simulation != null;
            actions.Children.Add(bake);
            actions.Children.Add(Note("初速作用于选中骨骼或整个刚体。受击沿用原动画，布娃娃自受击帧开始自由落体。"));
        }

        Section(inspector, $"场景碰撞  ·  {colliders.Count} 个");
        if (colliders.Count == 0)
            inspector.Children.Add(Note("左侧生成碰撞体。整体包围所有面，分件按连通区域各建一盒。重新生成会替换已有碰撞体。"));
        else
        {
            var choose = new ComboBox
            {
                ItemsSource = colliders.Select((item,i) => $"{i+1}  ·  " + (item.Shape switch
                { CollisionShape.Sphere => "球体", CollisionShape.Capsule => "胶囊", _ => "盒体" })).ToArray(),
                SelectedIndex = colliderIndex
            };
            choose.SelectionChanged += (_,_) => { if (choose.SelectedIndex >= 0) { colliderIndex = choose.SelectedIndex; Refresh(); } };
            inspector.Children.Add(choose);
            var c = colliders[colliderIndex];
            var center = Triplet(inspector, "中心", c.Center, scope + $"origin{colliderIndex}.");
            var size = Triplet(inspector, c.Shape == CollisionShape.Box ? "全尺寸" : "X 直径   ·   Y 总高", c.Size, scope + $"size{colliderIndex}.");
            Duo(inspector, Wrap("应用轮廓", () => Edit(() =>
            {
                var v = size();
                if (c.Shape == CollisionShape.Sphere) v = new(v.X);
                else if (c.Shape == CollisionShape.Capsule) v.Z = v.X;
                colliders[colliderIndex] = c with { Center = center(), Size = v };
            }, "已更新碰撞轮廓。")), Wrap("移除此体", () => Edit(() => colliders.RemoveAt(colliderIndex), "已移除碰撞体。")));
            Duo(inspector, Wrap("静态", () => Edit(() => state.Dynamic = false, "已切换为静态碰撞。"), !state.Dynamic),
                Wrap("动态刚体", () => Edit(() => state.Dynamic = true, "已启用刚体重力。"), state.Dynamic));
        }
        var mass = Numeric(inspector, "质量 kg", state.Mass, scope + "mass");
        var bounce = Numeric(inspector, "弹性", state.Bounce, scope + "bounce");
        var drag = Numeric(inspector, "阻力", state.Drag, scope + "drag");
        var floor = Numeric(inspector, "地面 Y", state.Floor, scope + "floor");
        inspector.Children.Add(Wrap("应用物理参数", () => Edit(() =>
        {
            state.Mass = mass(); state.Bounce = bounce(); state.Drag = drag(); state.Floor = floor();
        }, "已更新刚体与模拟地面。")));
        if (model.Bones.Count == 0)
        {
            inspector.Children.Add(Note("有骨架的模型还可配置关节限制、动态发束与布料。"));
            return;
        }

        Section(inspector, $"骨骼物理  ·  {state.Joints.Count} / {model.Bones.Count}");
        var bones = new ComboBox { ItemsSource = model.Bones.Select((b,i) => $"{i+1}   {b.Name}").ToArray(), SelectedIndex = CurveBone };
        inspector.Children.Add(bones);
        bones.SelectionChanged += (_,_) => { if (bones.SelectedIndex >= 0) ChooseBone(bones.SelectedIndex); };
        Duo(inspector, Wrap("补全关节", () => Edit(() => model.SetupJoints(), "已按骨长生成碰撞半径。")),
            Wrap("移除该关节", () => Edit(() => state.Joints.RemoveAll(j => j.Bone == CurveBone), "已恢复该骨骼的默认关节。")));
        var joint = model.JointSettings(CurveBone);
        var mode = new ComboBox { ItemsSource = new[] { "普通关节", "头发 / 飘带", "布料 / 同行联动" }, SelectedIndex = (int)joint.Mode };
        inspector.Children.Add(mode);
        string key = scope + $"bone.{CurveBone}.";
        var radius = Numeric(inspector, "半径", joint.Radius, key + "radius");
        var limit = Numeric(inspector, "摆角 °", joint.Limit, key + "limit");
        var stiffness = Numeric(inspector, "刚度", joint.Stiffness, key + "stiff");
        var damping = Numeric(inspector, "阻尼", joint.Damping, key + "damp");
        var gravity = Numeric(inspector, "重力", joint.Gravity, key + "gravity");
        var row = Integer(inspector, "布料行", joint.Row, key + "row");
        void Apply(bool branch) => Edit(() => model.SetupJoints(new(CurveBone, radius(), limit(),
            (ModelJointMode)mode.SelectedIndex, stiffness(), damping(), gravity(), row()), branch), "已设置关节与动力学。");
        Duo(inspector, Wrap("应用选中", () => Apply(false)), Wrap("应用整链", () => Apply(true)));
        inspector.Children.Add(Note("布料按同行编号连接相邻骨尾。保存模型后，碰撞体和动画骨骼动力学可随模型进入场景。烘焙动作已含动力学，播放时请避免重复施加。"));
    }
}

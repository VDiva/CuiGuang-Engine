using System.Numerics;
using System.Windows.Controls;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    readonly Dictionary<int,ModelEffector> effectors = [];
    ModelPair? partner;
    ModelAction? partnerOwner, pairedTrack;
    MotionCandidate[] candidates = [];
    (long Version, int Action, int Frame, int Fade) matchAt;
    int matchingIndex, partnerIndex = -1, partnerTip = -1;
    bool showBody, pairContact = true;
    float bodyRoot;
    ModelEffector? movingTarget;

    bool HitBodyGoal(System.Windows.Point point)
    {
        if (motionTab != 5 || !showBody || effectors.Count == 0) return false;
        var goal = effectors.Values.MinBy(g => (view.Project(g.Target) - point).LengthSquared)!;
        if ((view.Project(goal.Target) - point).Length > 13) return false;
        movingTarget = goal;
        poseOrigin = point;
        view.Bone = goal.Bone;
        return true;
    }

    void DragBodyGoal(System.Windows.Point point)
    {
        var goal = movingTarget!;
        effectors[goal.Bone] = goal with { Target = goal.Target + view.Delta(point-poseOrigin) };
    }

    void FinishBodyGoal(bool cancel)
    {
        if (movingTarget is not {} target) return;
        movingTarget = null;
        if (cancel) effectors[target.Bone] = target;
        for (int i=0;i<3;i++) inputs.Remove($"goal.{target.Bone}.target"+i);
        Refresh();
    }

    void ResetChoreography()
    {
        showBody = false;
        bodyRoot = 0;
        partnerOwner = pairedTrack = null;
        partner = null;
        candidates = [];
        partnerIndex = partnerTip = -1;
        effectors.Clear();
    }

    ModelPose ChoreographyPose()
    {
        foreach (int key in effectors.Keys.Where(id => (uint)id >= model.Bones.Count).ToArray()) effectors.Remove(key);
        if (partner is {} p && ((uint)p.Partner >= model.Clips.Count || p.At >= endFrame ||
            p.PartnerAt >= model.Clips[p.Partner].EndFrame || (uint)p.TipA >= model.Bones.Count ||
            (uint)p.TipB >= model.Bones.Count)) partnerOwner = null;
        var result = model.SamplePose(frame);
        if (motionTab == 5)
        {
            view.GoalPoints = effectors.Values.Select(e => e.Target).ToArray();
            if (showBody && effectors.Count > 0 && effectors.Keys.All(i => (uint)i < model.Bones.Count))
                model.SolveBodyPose(result, effectors.Values, bodyRoot);
        }
        if (motionTab == 7 && partnerOwner == CurrentAction)
        {
            if (partner != null)
            {
                var poses = model.PairAt(partner, frame);
                result = poses.A;
                view.PartnerPose = model.SkinMatrices(poses.B);
            }
            else if (pairedTrack != null && model.Clips.Contains(pairedTrack))
                view.PartnerPose = model.SkinMatrices(pairedTrack.Sample(frame, model.Bones.Count));
        }
        return result;
    }

    void MatchTools()
    {
        inspector.Children.Add(Note("比较其他片段的姿势、骨尾速度和根轨迹。选中骨骼的匹配权重为其余骨骼的三倍。"));
        var fade = Integer(inspector, "过渡帧", 6, "match.fade");
        var speed = Triplet(inspector, "期望根速度", Vector3.Zero, "match.velocity");
        var steer = Numeric(inspector, "方向权重", 0, "match.steer");
        inspector.Children.Add(Wrap("从当前帧寻找衔接点", () =>
        {
            Stop();
            int count = fade();
            candidates = model.MatchMotion(frame, CurveBone, count, speed(), steer());
            matchAt = (version, model.ActiveClip, frame, count);
            matchingIndex = 0;
            RefreshPanel();
            Tell(candidates.Length == 0 ? "目标动作长度不足，请减小过渡帧数。" : "按误差由小到大排列，每个动作保留最佳衔接点。");
        }));
        if (candidates.Length == 0 || matchAt.Version != version || matchAt.Action != model.ActiveClip) return;
        Section(inspector, $"第 {matchAt.Frame} 帧  ·  过渡 {matchAt.Fade} 帧");
        var choices = new ListBox
        {
            MaxHeight = 140,
            ItemsSource = candidates.Select(c => $"{c.Cost:0.000}    {model.Clips[c.Clip].Name}  ·  {c.Frame} f").ToArray(),
            SelectedIndex = matchingIndex
        };
        choices.SelectionChanged += (_,_) => { if (choices.SelectedIndex >= 0) matchingIndex = choices.SelectedIndex; };
        inspector.Children.Add(choices);
        Duo(inspector, Wrap("跳转检查", () =>
        {
            var c = candidates[matchingIndex];
            Stop(); SwitchAction(c.Clip); Scrub(c.Frame);
        }), Wrap("生成过渡", () => CreateMotion("匹配", name =>
            model.JoinMatch(name, candidates[matchingIndex], matchAt.Frame, matchAt.Fade))));
    }

    (Func<int> Start, Func<int> End) MotionRange(string id)
    {
        var first = Integer(inspector, "起始帧", frameSelection.Count >= 2 ? frameSelection.Min() : 0, $"{id}.{model.ActiveClip}.first");
        var last = Integer(inspector, "结束帧", frameSelection.Count >= 2 ? frameSelection.Max() : endFrame, $"{id}.{model.ActiveClip}.last");
        return (first,last);
    }

    void BodyTools()
    {
        int id = CurveBone;
        string scope = $"goal.{id}.";
        var defaults = effectors.GetValueOrDefault(id) ?? new ModelEffector(id, model.Tip(model.SamplePose(frame),id));
        Section(inspector, model.Bones[id].Name);
        var target = Triplet(inspector, "模型空间目标", defaults.Target, scope+"target");
        var depth = Integer(inspector, "链长度", defaults.Depth, scope+"depth");
        var weight = Numeric(inspector, "权重", defaults.Weight, scope+"amount");
        var freedom = Numeric(inspector, "根移动", bodyRoot, "body.root");
        void SetGoal(bool aim, bool pin)
        {
            var point = pin ? model.Tip(model.SamplePose(frame),id) : target();
            var item = new ModelEffector(id,point,depth(),weight(),aim);
            var goals = effectors.Values.Where(e => e.Bone != id).Append(item).ToArray();
            float root = freedom();
            model.SolveBodyPose(model.SamplePose(frame),goals,root);
            bodyRoot = root;
            effectors[id] = item;
            if (pin) for (int i=0;i<3;i++) inputs.Remove(scope+"target"+i);
            showBody = true;
            Refresh();
        }
        Duo(inspector, Wrap("设为 IK 目标", () => SetGoal(false,false)), Wrap("设为瞄准点", () => SetGoal(true,false)));
        Duo(inspector, Wrap("固定此帧骨尾", () => SetGoal(false,true)), Wrap("移除目标", () =>
        {
            effectors.Remove(id);
            for (int i=0;i<3;i++) inputs.Remove(scope+"target"+i);
            Refresh();
        }));
        inspector.Children.Add(Note("可点选多根骨骼。预览时拖动绿色十字调整目标，Esc 取消拖动。IK 联动父级，瞄准沿骨尾朝向。根移动为 0 时锁根，1 时分摊全部平均偏移。"));
        if (effectors.Count == 0) return;
        var list = new ListBox
        {
            ItemsSource = effectors.Values.Select(e => $"{(e.Aim ? "瞄准" : "IK")}   {model.Bones[e.Bone].Name}    × {e.Weight:0.##}").ToArray(),
            MaxHeight = 110
        };
        int[] ids = effectors.Keys.ToArray();
        list.SelectionChanged += (_,_) => { if (list.SelectedIndex >= 0) ChooseBone(ids[list.SelectedIndex]); };
        inspector.Children.Add(list);
        Duo(inspector, Wrap(showBody ? "关闭预览" : "开启预览", () =>
        {
            var root = freedom();
            model.SolveBodyPose(model.SamplePose(frame),effectors.Values, root);
            bodyRoot = root;
            showBody = !showBody;
            Refresh();
        }, showBody), Wrap("清空目标", () => { effectors.Clear(); showBody = false; Refresh(); }));
        var (first,last) = MotionRange("body");
        Duo(inspector, Wrap("写入此帧", () =>
        {
            var pose = model.SamplePose(frame);
            model.SolveBodyPose(pose, effectors.Values, freedom());
            showBody = false;
            Edit(() => model.SetPose(frame,pose), "已记录多目标 IK 姿势。");
        }), Wrap("烘焙范围", () =>
        {
            var goals = effectors.Values.ToArray();
            showBody = false;
            CreateMotion("全身IK", name => model.ConstrainMotion(name, first(), last(), goals, freedom()));
        }));
    }

    void WarpTools()
    {
        inspector.Children.Add(Note("平滑修正起止帧之间的根轨迹，在结束帧到达指定坐标。之后的运动沿新的朝向继续。"));
        var (first,last) = MotionRange("warp");
        int id = CurveBone;
        while (model.Bones[id].Parent >= 0) id = model.Bones[id].Parent;
        var destination = model.Bones[id].Head + model.SamplePose(frameSelection.Count >= 2 ? frameSelection.Max() : endFrame).Translations[id];
        var point = Triplet(inspector, "根骨终点  ·  " + model.Bones[id].Name, destination, $"warp.{model.ActiveClip}.{id}.");
        var yaw = Numeric(inspector, "转向 °", 0, "warp.yaw");
        inspector.Children.Add(Wrap("生成扭曲动作", () => CreateMotion("轨迹", name =>
            model.Warp(name, id, first(), last(), point(), yaw()))));
    }

    void PairTools()
    {
        var options = Enumerable.Range(0,model.Clips.Count).Where(i => model.Clips[i].Keys.Count > 0 && model.Clips[i].EndFrame > 1).ToArray();
        if (options.Length == 0 || endFrame <= 1)
        {
            inspector.Children.Add(Note("请先为骨架创建至少三帧的动作。"));
            return;
        }
        if (!options.Contains(partnerIndex)) partnerIndex = options.FirstOrDefault(i => i != model.ActiveClip, options[0]);
        if ((uint)partnerTip >= model.Bones.Count) partnerTip = CurveBone;
        Section(inspector, "B 角色  ·  同骨架片段");
        var clips = new ComboBox
        {
            ItemsSource = options.Select(i => $"{i+1}  {model.Clips[i].Name}").ToArray(),
            SelectedIndex = Array.IndexOf(options, partnerIndex)
        };
        clips.SelectionChanged += (_,_) =>
        {
            if (clips.SelectedIndex >= 0) { partnerIndex = options[clips.SelectedIndex]; partnerOwner = null; Refresh(); }
        };
        inspector.Children.Add(clips);
        var other = model.Clips[partnerIndex];
        var offset = Triplet(inspector, "B 站位偏移", Vector3.UnitX, "pair.pos");
        var yaw = Numeric(inspector,"B 转向 °",180,"pair.yaw");
        var sync = Integer(inspector, "A 同步帧", endFrame/2, $"pair.a.{model.ActiveClip}");
        var align = Integer(inspector, "B 同步帧", other.EndFrame/2, $"pair.b.{partnerIndex}");
        inspector.Children.Add(Wrap(pairContact ? "启用接触 IK" : "仅同步节奏",
            () => { pairContact = !pairContact; partnerOwner = null; Refresh(); }, pairContact));
        var tip = new ComboBox
        {
            ItemsSource = model.Bones.Select(b => "B   ·   "+b.Name).ToArray(),
            SelectedIndex = partnerTip
        };
        tip.SelectionChanged += (_,_) => { if (tip.SelectedIndex >= 0) partnerTip = tip.SelectedIndex; };
        if (pairContact)
        {
            inspector.Children.Add(Note($"A 选中「{model.Bones[CurveBone].Name}」。两角色在同步帧用骨尾接触，够不到时自动补根位移。"));
            inspector.Children.Add(tip);
        }
        var blend = Integer(inspector,"接触帧宽",Math.Max(1, model.Fps/4),"pair.fade");
        ModelPair Settings() => new(partnerIndex, CurveBone, partnerTip, sync(), align(), blend(), offset(), yaw(), pairContact);
        Duo(inspector, Wrap("预览双人", () =>
        {
            var p = Settings();
            model.PairAt(p,p.At);
            partner = p;
            pairedTrack = null;
            partnerOwner = CurrentAction;
            Scrub(p.At);
            Tell("薄荷绿骨架为 B。播放或拖动时间轴查看同步动作。");
        }), Wrap("隐藏 B", () => { partnerOwner = null; Render(); }));
        inspector.Children.Add(Wrap("生成 A / B 同步片段", () => SavePair(Settings())));
        inspector.Children.Add(Note("烘焙后从同一原点同时播放两段，B 的相对位置已写入根轨迹。两段同步帧都会带有 PairSync 事件。"));
    }

    void SavePair(ModelPair setting)
    {
        Stop();
        int number = 1;
        while (model.Clips.Any(c => c.Name == $"双人{number}_A" || c.Name == $"双人{number}_B")) number++;
        var takes = model.BakePair($"双人{number}",setting);
        Edit(() =>
        {
            model.ActiveClip = model.Clips.Count;
            model.Clips.AddRange([takes.A,takes.B]);
            partnerOwner = takes.A;
            pairedTrack = takes.B;
            partner = null;
            frame = setting.At;
        }, $"已同步生成「{takes.A.Name}」和「{takes.B.Name}」。");
    }
}

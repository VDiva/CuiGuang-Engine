using System.Numerics;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CuiGuang.Editor;
using SharpGLTF.Schema2;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    int motionTab, layerIndex = -1, selectedPose;
    string eventName = "Footstep", poseName = "姿势 1";
    string? selectedExpression;
    bool masked = true, additiveLayer;

    void AnimationTools()
    {
        Section(actions, "骨骼操控");
        Duo(actions, Wrap("FK 旋转", () => { useIk = false; RefreshPanel(); }, !useIk),
            Wrap("IK 拖动", () => { useIk = true; RefreshPanel(); }, useIk));
        if (useIk)
        {
            var depth = Integer(actions, "链长度", ikDepth, "ik.depth");
            actions.Children.Add(Wrap("应用骨链长度", () =>
            {
                int n = depth();
                if (n is < 1 or > 8) throw new InvalidOperationException("链长度范围为 1 到 8。");
                ikDepth = n;
                Tell($"拖动骨尾带动上游骨骼，最多求解 {ikDepth} 根。");
            }));
        }
        actions.Children.Add(Wrap(onion ? "隐藏姿势残影" : "显示姿势残影", () => { onion = !onion; Refresh(); }, onion));
        if (onion)
        {
            var distance = Integer(actions, "相隔帧", ghostStep, "onion.step");
            actions.Children.Add(Wrap("应用残影间隔", () =>
            {
                ghostStep = Math.Clamp(distance(), 1, ModelDocument.MaxFrame);
                Render();
            }));
        }
        actions.Children.Add(Wrap("镜像当前姿势", () => Edit(() =>
            model.SetPose(frame, model.MirrorPose(model.SamplePose(frame))), "已对调左右骨骼并沿局部 X 轴镜像。")));
    }

    void MotionTools()
    {
        Section(inspector, "动画制作");
        Button Tab(string label, int index) => Wrap(label, () => { motionTab = index; Refresh(); }, motionTab == index);
        Duo(inspector, Tab("关键帧与曲线", 0), Tab("事件与表情", 1));
        Duo(inspector, Tab("动作合成", 2), Tab("姿势库", 3));
        Duo(inspector, Tab("动作匹配", 4), Tab("全身 IK / 瞄准", 5));
        Duo(inspector, Tab("轨迹扭曲", 6), Tab("双人动作", 7));
        switch (motionTab)
        {
            case 0: CurveTools(); break;
            case 1: EventTools(); break;
            case 2: CompositionTools(); break;
            case 3: PoseTools(); break;
            case 4: MatchTools(); break;
            case 5: BodyTools(); break;
            case 6: WarpTools(); break;
            case 7: PairTools(); break;
        }
    }

    void CurveTools()
    {
        var factor = Numeric(inspector, "帧间距 ×", 1.5f, "keys.scale");
        Duo(inspector, Wrap("全选帧", () => SelectBetween(0, endFrame)),
            Wrap("缩放选中帧", () =>
            {
                var selection = SelectedFrames();
                if (selection.Count < 2) throw new InvalidOperationException("请至少选择两个关键帧。");
                MoveSelected(selection.Min(), factor());
            }));
        inspector.Children.Add(Note("Ctrl 点选多帧，Shift 选取区间。拖动选中的方块整体平移。滚轮缩放时间轴，中键平移。"));
        var paths = new[] { PropertyPath.translation, PropertyPath.rotation, PropertyPath.scale };
        var properties = new UniformGrid { Columns = 3 };
        foreach (var path in paths)
        {
            string label = path == PropertyPath.translation ? "位移" : path == PropertyPath.rotation ? "旋转" : "缩放";
            properties.Children.Add(Wrap(label, () =>
            {
                curves = true;
                curvePath = path;
                curveAxis = Math.Min(curveAxis, path == PropertyPath.rotation ? 3 : 2);
                RefreshPanel();
            }, curves && path == curvePath));
        }
        inspector.Children.Add(properties);
        if (!curves) return;
        var axes = new UniformGrid { Columns = curvePath == PropertyPath.rotation ? 4 : 3 };
        foreach (int i in Enumerable.Range(0, axes.Columns))
            axes.Children.Add(Wrap("XYZW"[i].ToString(), () => { curveAxis = i; RefreshPanel(); }, i == curveAxis));
        inspector.Children.Add(axes);
        inspector.Children.Add(Note("纵向拖动圆点修改分量。旋转显示归一化四元数。切线值按片段局部参数计算。"));
        var incoming = Numeric(inspector, "入切线", 0, "curve.in");
        var outgoing = Numeric(inspector, "出切线", 0, "curve.out");
        inspector.Children.Add(Wrap("应用三次切线到选中帧", () =>
        {
            float a = incoming(), b = outgoing();
            var selected = SelectedFrames();
            Edit(() =>
            {
                var track = CurrentAction.Track(CurveBone, curvePath);
                var samples = selected.ToDictionary(f => f, f => model.SamplePose(f));
                foreach (var (f, pose) in samples)
                {
                    var values = CurrentAction.At(f);
                    if (curvePath == PropertyPath.rotation) values.Rotations[CurveBone] = pose.Rotations[CurveBone];
                    else if (curvePath == PropertyPath.translation) values.Translations[CurveBone] = pose.Translations[CurveBone];
                    else values.Scales[CurveBone] = pose.Scales[CurveBone];
                    track.Insert(f);
                    var pair = track.Tangents.GetValueOrDefault(f);
                    pair.In[curveAxis] = a;
                    pair.Out[curveAxis] = b;
                    track.Tangents[f] = pair;
                }
                track.Mode = AnimationInterpolationMode.CUBICSPLINE;
            }, $"已修改 {CurveLabel} 切线。");
        }));
    }

    void AddEvent()
    {
        var name = eventName.Trim();
        if (name.Length is 0 or > 96) throw new InvalidOperationException("事件名需要 1 至 96 个字符。");
        Edit(() =>
        {
            if (model.Keys.Count == 0) model.SetPose(0, model.SamplePose(0));
            CurrentAction.Events.Add(new(frame, name));
        }, $"已在第 {frame} 帧添加 {name}。");
    }

    void EventTools()
    {
        Section(inspector, "动画事件");
        var name = Field(eventName);
        name.TextChanged += (_, _) => eventName = name.Text;
        inspector.Children.Add(Docked(null, Wrap("在此帧添加", AddEvent), name));
        var events = CurrentAction.Events.OrderBy(e => e.Frame).ToArray();
        if (events.Length > 0)
        {
            var list = new ListBox { MaxHeight = 112, ItemsSource = events.Select(e =>
                $"{e.Frame} f  ·  {e.Name}" + (e.Asset == null ? "" : $"   {e.Asset}")).ToArray() };
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedIndex < 0) return;
                var e = events[list.SelectedIndex];
                name.Text = e.Name;
                Scrub(e.Frame);
            };
            ModelActionEvent Chosen() => list.SelectedIndex < 0 ? throw new InvalidOperationException("先在事件列表选中一项。") :
                events[list.SelectedIndex];
            inspector.Children.Add(list);
            Duo(inspector, Wrap("更新事件", () =>
            {
                var item = Chosen();
                Edit(() => CurrentAction.Events[CurrentAction.Events.IndexOf(item)] = item with { Frame = frame, Name = eventName.Trim() }, "已更新事件。");
            }), Wrap("删除事件", () =>
            {
                var item = Chosen();
                Edit(() => CurrentAction.Events.Remove(item), "已删除事件。");
            }));
        }
        inspector.Children.Add(Note("将当前项目 Assets 中的音效或 .cgfx 拖到时间轴创建事件。拖动橙色标记移动时间。运行时订阅 ClipAssetEvent 接收路径。"));
        CueTools();
        Section(inspector, "表情强度");
        var names = (expressions?.Names ?? []).Union(CurrentAction.Expressions.Keys).ToArray();
        if (names.Length == 0)
        {
            inspector.Children.Add(Note("先用表情与口型工具建立形态键，再回到这里设置强度。"));
            return;
        }
        if (selectedExpression == null || !names.Contains(selectedExpression)) selectedExpression = names[0];
        var choice = new ComboBox { ItemsSource = names, SelectedItem = selectedExpression };
        inspector.Children.Add(choice);
        choice.SelectionChanged += (_, _) =>
        {
            selectedExpression = choice.SelectedItem as string;
            RefreshTimeline();
        };
        var intensity = Numeric(inspector, "强度", 1, "motion.expression");
        Duo(inspector, Wrap("记录强度", () => Edit(() =>
        {
            if (model.Keys.Count == 0) model.SetPose(0, model.SamplePose(0));
            CurrentAction.SetExpression(selectedExpression!, frame, intensity());
        }, "已设置表情关键帧。")), Wrap("删除强度", () => Edit(() =>
        {
            if (!CurrentAction.Expressions.TryGetValue(selectedExpression!, out var keys) || !keys.Remove(frame))
                throw new InvalidOperationException("此帧没有选中表情的强度键。");
            if (keys.Count == 0) CurrentAction.Expressions.Remove(selectedExpression!);
        }, "已移除表情关键帧。")));
        inspector.Children.Add(Note("强度 0 到 1，线性插值。上下拖动粉色圆点调整强度，左右拖动调整时间。导出形态动画请使用「另存含表情的 GLB」。"));
        LipTools();
    }

    void PoseTools()
    {
        var label = Field(poseName);
        label.TextChanged += (_, _) => poseName = label.Text;
        inspector.Children.Add(Docked(null, Wrap("存入姿势", () => Edit(() =>
        {
            model.Poses.Add(new(label.Text.Trim(), model.SamplePose(frame)));
            selectedPose = model.Poses.Count - 1;
            poseName = $"姿势 {selectedPose + 2}";
        }, "已将当前姿势加入模型的姿势库。")), label));
        if (model.Poses.Count == 0) return;
        selectedPose = Math.Clamp(selectedPose, 0, model.Poses.Count - 1);
        var list = new ListBox { MaxHeight = 130, ItemsSource = model.Poses.Select(p => p.Name).ToArray(), SelectedIndex = selectedPose };
        list.SelectionChanged += (_, _) => { if (list.SelectedIndex >= 0) selectedPose = list.SelectedIndex; };
        inspector.Children.Add(list);
        var weight = Numeric(inspector, "权重", 1, "motion.pose");
        void Apply(bool branch) => Edit(() =>
        {
            var pose = model.SamplePose(frame);
            model.BlendPose(pose, model.Poses[selectedPose].Pose, weight(), branch ? CurveBone : -1);
            model.SetPose(frame, pose);
        }, "已应用库中姿势。");
        Duo(inspector, Wrap("应用全身", () => Apply(false)), Wrap("选中骨链", () => Apply(true)));
        inspector.Children.Add(Wrap("移除选中姿势", () => Edit(() => model.Poses.RemoveAt(selectedPose), "已从库中移除姿势。")));
    }

    void CreateMotion(string suffix, Func<string, ModelAction> create)
    {
        if (model.Keys.Count == 0) throw new InvalidOperationException("当前动作没有关键帧。");
        string prefix = CurrentAction.Name + "_" + suffix;
        string name = prefix;
        for (int i = 2; model.Clips.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)); i++) name = prefix + i;
        Stop();
        var result = create(name);
        Edit(() =>
        {
            model.Clips.Add(result);
            model.ActiveClip = model.Clips.Count - 1;
            frame = 0;
        }, $"已生成「{name}」，保留原动作。");
    }

    void CompositionTools()
    {
        inspector.Children.Add(Note("按当前帧率逐帧生成独立片段，原动作保留。锁脚会用根位移抵消选中骨尾的水平滑移。"));
        Duo(inspector, Wrap("闭合循环", () => CreateMotion("循环", model.CloseLoop)),
            Wrap("选区锁脚", () =>
            {
                if (view.Bone < 0 || frameSelection.Count < 2)
                    throw new InvalidOperationException("请选择脚骨，再用 Shift 选择接触地面的起止关键帧。");
                CreateMotion("锁脚", name => model.PlantFoot(name, view.Bone, frameSelection.Min(), frameSelection.Max()));
            }));
        inspector.Children.Add(Wrap("生成镜像动作", () => CreateMotion("镜像", name =>
            model.BakeMotion(name, endFrame, f => model.MirrorPose(model.SamplePose(f))))));
        var choices = Enumerable.Range(0, model.Clips.Count).Where(i => i != model.ActiveClip && model.Clips[i].Keys.Count > 0).ToArray();
        if (choices.Length == 0)
        {
            inspector.Children.Add(Note("新建或裁剪第二段动作后可建立过渡，也可把另一段叠加到当前骨骼分支。"));
            return;
        }
        Section(inspector, "过渡与分层");
        if (!choices.Contains(layerIndex)) layerIndex = choices[0];
        var choice = new ComboBox { ItemsSource = choices.Select(i => $"{i+1}  {model.Clips[i].Name}").ToArray(),
            SelectedIndex = Array.IndexOf(choices, layerIndex) };
        choice.SelectionChanged += (_, _) => { if (choice.SelectedIndex >= 0) layerIndex = choices[choice.SelectedIndex]; };
        inspector.Children.Add(choice);
        var fade = Integer(inspector, "过渡帧", 6, "motion.fade");
        inspector.Children.Add(Wrap("从当前帧过渡至目标动作", () => CreateMotion("过渡", name =>
            model.Combine(name, model.Clips[layerIndex], 1, -1, false, frame, fade()))));
        var weight = Numeric(inspector, "层权重", .5f, "motion.layer");
        Duo(inspector, Wrap(masked ? "选中骨链" : "全身混合", () => { masked = !masked; RefreshPanel(); }, masked),
            Wrap(additiveLayer ? "相对首帧" : "覆盖混合", () => { additiveLayer = !additiveLayer; RefreshPanel(); }, additiveLayer));
        inspector.Children.Add(Wrap("烘焙叠加层", () => CreateMotion("分层", name =>
            model.Combine(name, model.Clips[layerIndex], weight(), masked ? CurveBone : -1, additiveLayer, -1, 0))));
    }
}

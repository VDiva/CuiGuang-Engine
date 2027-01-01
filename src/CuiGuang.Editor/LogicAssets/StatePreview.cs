using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    public string? DebugProjectRoot { get; init; }
    public string? PreferredActor { get; init; }
    public string? ControllerId { get; init; }

    void PreviewStateGraph(StateMachineAsset state) => controller!.Preview(state);

    static void CheckStateGraph() => StateView.Check();

    public static void CheckPlayback(GameObject owner) => StateView.CheckPlayback(owner);

    sealed partial class StateView
    {
        Action? continuousStep;
        readonly System.Windows.Threading.DispatcherTimer debugTimer = new() { Interval = TimeSpan.FromMilliseconds(65) };
        EventHandler? observe;
        CancellationTokenSource? reading;

        void StopDebug()
        {
            continuousStep = null;
            reading?.Cancel();
            reading?.Dispose();
            reading = null;
            debugTimer.Stop();
            if (observe != null) debugTimer.Tick -= observe;
            observe = null;
        }

        async void ObserveScene(Button anchor)
        {
            try
            {
                State.Validate();
                if (source != null) State.ValidateTarget(source);
            }
            catch (Exception ex) { form.hint.Text = ex.Message; return; }
            var actors = PlaySession.Current?.Scene.Objects.Where(o => o.Get<AnimatorComponent>() is { State: >= 0 }).ToArray() ?? [];
            var options = new List<DebugActorPicker.Item>();
            var known = State.ReferencedClips().ToHashSet();
            void Add(string name, string sourceName, int state, bool linked, Action select)
            {
                bool preferred = name == form.PreferredActor || name == model?.Actor.Name;
                int priority = (linked ? 8 : 0) + (preferred ? 4 : 0);
                string detail = sourceName + (linked ? "  ·  当前控制器" : preferred ? "  ·  同名角色" : "") +
                    (known.Contains(state) ? $"  ·  {ClipText(state)}" : $"  ·  图外片段 {state}");
                options.Add(new(name, detail, priority, select));
            }
            foreach (var actor in actors)
                Add(actor.Name, "本机", actor.Get<AnimatorComponent>()!.State,
                    form.ControllerId != null && actor.AssetLinks.GetValueOrDefault(".cgstate") == form.ControllerId, () => Observe(actor));
            if (!string.IsNullOrWhiteSpace(form.DebugProjectRoot))
            {
                anchor.IsEnabled = false;
                try
                {
                    var list = await AnimationWatch.ReadAsync(form.DebugProjectRoot, Guid.Empty, CancellationToken.None);
                    if (disposed || !anchor.IsVisible) return;
                    foreach (var entry in list)
                        if (entry != null && !string.IsNullOrWhiteSpace(entry.Name))
                            Add(entry.Name, "Rust 主编辑器", entry.State, false, () => Inspect(null, entry));
                }
                catch (Exception) { /* No running bridge in this project. */ }
                finally { anchor.IsEnabled = true; }
            }
            if (options.Count == 0)
            {
                form.hint.Text = "未找到运行中的动画角色。请先在同一项目启动场景，再选择观察对象。";
                return;
            }
            if (options.Count == 1) options[0].Pick();
            else DebugActorPicker.Open(anchor, options);
        }

        void Observe(GameObject actor) => Inspect(actor, null);

        void Inspect(GameObject? actor, AnimationWatch.Snapshot? remote)
        {
            StopDebug();
            trialFields.Clear();
            playing = traversed = null;
            running = false;
            Playback();
            var animator = actor?.Get<AnimatorComponent>();
            reading = new CancellationTokenSource();
            var stop = reading.Token;
            bool busy = false;
            var status = Text("", Green, 12);
            var parameters = Text("", Soft, 12);
            parameters.TextWrapping = TextWrapping.Wrap;
            var keys = State.Transitions.SelectMany(Rules).Where(r => r.Condition != AnimationCondition.Trigger).Select(r => r.Parameter)
                .Concat(BlendParameters(State)).Distinct().ToArray();
            form.preview.Child = Docked(null, Tool("close", "结束只读观察", () =>
            {
                StopDebug();
                form.preview.Child = null;
                playing = traversed = null;
                Draw();
            }), Below(status.Margin(6, 4), parameters.Margin(6, 3))).Margin(12, 6);
            void End(string text)
            {
                StopDebug();
                playing = traversed = null;
                status.Text = text;
                parameters.Text = "";
                Draw();
            }
            void Show(int current, int index, int from, float time, bool blending, string name)
            {
                if (current < 0 || !float.IsFinite(time)) return;
                int? edge = (uint)index < State.Transitions.Count && State.Transitions[index].To == current &&
                    from == State.Transitions[index].From ? index : null;
                if (playing != current || traversed != edge)
                {
                    playing = current;
                    traversed = edge;
                    Draw();
                }
                status.Text = $"观察  ·  {name}    {ClipText(current)}    {time:P1}" +
                    (blending ? "    过渡中" : "") + (edge == null ? "" : $"    最近过渡 #{edge + 1}") +
                    (boxes.ContainsKey(current) ? "" : "    此状态不在当前图中");
                parameters.Text = string.Join("     ", keys.Select(k => probes.TryGetValue(k, out var value) ? $"{k}  {value:0.###}" : $"{k}  —"));
                drawWeights?.Invoke();
                if (model == null || (uint)current >= form.clips.Length) return;
                foreach (var key in keys) model.Animator.SetFloat(key, probes.GetValueOrDefault(key));
                ShowClip(current);
                SeekTo(time);
            }
            observe = async (sender, _) =>
            {
                if (disposed || busy || stop.IsCancellationRequested || sender != null && !form.preview.IsVisible) return;
                if (remote != null && form.DebugProjectRoot != null)
                {
                    busy = true;
                    try
                    {
                        var list = await AnimationWatch.ReadAsync(form.DebugProjectRoot, remote.Id, stop);
                        if (stop.IsCancellationRequested) return;
                        if (list is not [{ Values: not null } frame] || frame.Id != remote.Id)
                        {
                            End("观察对象已离开运行场景。");
                            return;
                        }
                        foreach (var key in keys)
                            if (frame.Values.TryGetValue(key, out var value) && float.IsFinite(value)) probes[key] = value;
                            else probes.Remove(key);
                        Show(frame.State, frame.Edge, frame.From, frame.Time, frame.Blending, "Rust  ·  " + frame.Name);
                    }
                    catch (Exception)
                    {
                        if (!stop.IsCancellationRequested) End("主编辑器已停止运行或连接超时。点「观察场景」重新选择。");
                    }
                    finally { busy = false; }
                    return;
                }
                if (actor == null || animator == null || PlaySession.Current?.Scene.Objects.Contains(actor) != true ||
                    !actor.Components.Contains(animator))
                {
                    End("观察对象已离开运行场景。");
                    return;
                }
                int edge = animator.LastTransition;
                int from = animator.Transitions is { } edges && (uint)edge < edges.Length ? edges[edge].From : -2;
                foreach (var key in keys) probes[key] = animator.GetFloat(key);
                Show(animator.State, edge, from, animator.NormalizedTime, animator.Blending, actor.Name);
            };
            debugTimer.Tick += observe;
            debugTimer.Start();
            observe(null, EventArgs.Empty);
        }

        static IEnumerable<string> BlendParameters(StateMachineAsset state) =>
            state.StateBlends.Values.Select(b => b.Parameter)
                .Concat(state.StateBlends2D.Values.SelectMany(b => new[] { b.ParameterX, b.ParameterY }));

        public void Preview(StateMachineAsset state)
        {
            if (source != null) state.ValidateTarget(source);
            StopDebug();
            linking = traversed = null;
            playing = state.Clip;
            running = true;
            ShowClip(state.Clip, restart: true);
            Draw();
            trialFields.Clear();
            var values = new Dictionary<int, float>();
            var triggers = new HashSet<int>();
            var status = Text("起点    " + ClipText(state.Clip), Green);
            status.TextWrapping = TextWrapping.Wrap;

            void Step(bool automatic = false)
            {
                int current = playing ?? state.Clip;
                if (!automatic) traversed = null;
                float progress = model?.Animator.StateProgress ?? 0;
                var blocked = new List<string>();
                foreach (var (name, field) in trialFields)
                {
                    if (!float.TryParse(field.Text, NumberStyles.Float, Inv, out float value) || !float.IsFinite(value))
                    {
                        status.Text = $"请为 {name} 输入有效数值。";
                        if (!automatic) Draw();
                        return;
                    }
                    values[AnimatorComponent.StringToHash(name)] = value;
                }
                for (int i = 0; i < state.Transitions.Count; i++)
                {
                    var edge = state.Transitions[i];
                    if (edge.From >= 0 && edge.From != current || edge.To == current) continue;
                    if (!edge.TryMatch(values, triggers, out int failed, progress))
                    {
                        if (failed < 0)
                        {
                            blocked.Add(model == null ? $"#{i + 1} 请载入模型以检查进度" : $"#{i + 1} 进度 {progress:P0}，等待 {edge.ExitTime:P0}");
                            continue;
                        }
                        string Explain(AnimationRule rule) => rule.Condition == AnimationCondition.Trigger ?
                            $"{rule.Parameter} 未触发" : $"{DescribeRule(rule)}（当前 {trialFields[rule.Parameter].Text}）";
                        string reason = edge.MatchAny ? string.Join(" 或 ", Rules(edge).Select(Explain)) : Explain(edge.Rule(failed));
                        blocked.Add($"#{i + 1} 未满足 {reason}");
                        continue;
                    }
                    status.Text = $"{ClipText(current)} → {ClipText(edge.To)}    ·    {edge.Fade:0.###} 秒    ·    {RuleText(edge)}";
                    playing = edge.To;
                    traversed = i;
                    running = true;
                    ShowClip(edge.To, edge.Fade);
                    Draw();
                    return;
                }
                status.Text = $"停留在 {ClipText(current)}    ·    " +
                    (automatic && traversed is int previous ? $"最近过渡 #{previous + 1}    ·    " : "") +
                    (blocked.Count == 0 ? "没有可用的过渡。" : string.Join("    /    ", blocked));
                if (!automatic) Draw();
            }
            var controls = new WrapPanel();
            var rules = state.Transitions.SelectMany(Rules).ToArray();
            foreach (var name in rules.Where(t => t.Condition != AnimationCondition.Trigger).Select(t => t.Parameter)
                .Concat(BlendParameters(state)).Distinct())
            {
                var field = new TextBox { Text = probes.GetValueOrDefault(name).ToString(Inv), Width = 66, Height = 28 };
                field.TextChanged += (_, _) =>
                {
                    if (float.TryParse(field.Text, NumberStyles.Float, Inv, out var v) && float.IsFinite(v))
                        SetProbe(name, v);
                };
                trialFields.Add(name, field);
                controls.Children.Add(Row(Text(name, Soft).Margin(6), field));
            }
            foreach (var name in rules.Where(t => t.Condition == AnimationCondition.Trigger).Select(t => t.Parameter).Distinct())
                controls.Children.Add(Btn("触发 " + name, "设置触发器并执行一步", () => { triggers.Add(AnimatorComponent.StringToHash(name)); Step(); }).Margin(4));
            controls.Children.Add(Btn(Caption("step", "执行一步"), "按优先级检查条件，0 为假，非零为真", () => Step()).Margin(4));
            var live = Btn("实时判断", "播放时连续判断过渡。关闭后可单步调试。", () => { });
            live.IsEnabled = model != null;
            void Automatic(bool enabled)
            {
                continuousStep = enabled ? () => Step(true) : null;
                Highlight(live, enabled);
                if (enabled) running = true;
                Playback();
            }
            live.Click += (_, _) => Automatic(continuousStep == null);
            Automatic(model != null);
            controls.Children.Add(live.Margin(4));
            controls.Children.Add(Btn("重置", "重置试运行状态和参数", () =>
            {
                traversed = null;
                playing = state.Clip;
                running = true;
                ShowClip(state.Clip, restart: true);
                triggers.Clear();
                foreach (var field in trialFields.Values) field.Text = "0";
                status.Text = "起点    " + ClipText(state.Clip);
                Draw();
            }));
            form.preview.Child = Docked(null, Tool("close", "结束试运行", () =>
            {
                StopDebug();
                form.preview.Child = null;
                playing = traversed = null;
                Draw();
            }), Below(status.Margin(6, 4), controls)).Margin(12, 6);
        }

        public static void Check()
        {
            CheckClipTray();
            var state = new StateMachineAsset { Nodes = [new(1, 510, 40)], Markers = [new(1, .15f, "Hit")] };
            var form = new LogicForm(state, null);
            var graph = form.controller!;
            using var page = form.Page();
            foreach (int width in new[] { 840, 420, 1170 })
            {
                page.Content.Measure(new Size(width, 550));
                page.Content.Arrange(new Rect(0, 0, width, 550));
                graph.Fit();
            }
            graph.Select(0);
            graph.Zoom(new(100, 130), .8);
            if (page.Dirty() || graph.boxes.Count != 4) throw new InvalidOperationException("查看状态图改变了资源。");
            graph.linking = 0;
            graph.Connect(1);
            form.Preview();
            if (form.preview.Child == null || state.Transitions is not [{ From: 0, To: 1 }] || !page.Dirty())
                throw new InvalidOperationException("状态图连线失败。");
            var controls = (WrapPanel)((DockPanel)((DockPanel)form.preview.Child).Children[1]).Children[1];
            ((Button)controls.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (graph.playing != 1 || graph.traversed != 0 || state.Clip != 0)
                throw new InvalidOperationException("试运行未高亮目标状态或修改了默认状态。");
            graph.Select(1);
            graph.DeleteSelection();
            if (state.Transitions.Count != 0 || state.Markers.Count != 0 || graph.playing != null)
                throw new InvalidOperationException("孤立过渡或事件。");
            page.Undo!();
            if (form.data is not StateMachineAsset { Transitions.Count: 1, Markers.Count: 1, Nodes.Count: 1 })
                throw new InvalidOperationException("状态图撤销失败。");
            page.Undo!();
            if (page.Dirty()) throw new InvalidOperationException("状态图撤销后未返回原始状态。");
            form.Change(() => graph.SetDefault(1));
            if (graph.State.Clip != 1 || !graph.State.ReferencedClips().Contains(0))
                throw new InvalidOperationException("切换默认状态时丢失原片段。");
            page.Undo!();
            page.Redo!();
            graph.State.Validate();
            if (graph.State.Clip != 1 || graph.boxes.Count != 4)
                throw new InvalidOperationException("重做后状态图未恢复。");
            CheckBlendEditor();
        }

        static void CheckBlendEditor()
        {
            var state = new StateMachineAsset
            {
                StateBlends = { [0] = new() { Parameter = "Speed", Nodes = [new(0, 0), new(1, 1), new(2, 3)] } },
                Transitions = [new(0, 1, "Speed", AnimationCondition.Greater, .1f)
                    { AdditionalConditions = [new("Grounded", AnimationCondition.If)] }]
            };
            var form = new LogicForm(state, null);
            var graph = form.controller!;
            using var page = form.Page();
            graph.Select(0);
            graph.SetProbe("Speed", 2);
            form.Preview();
            var preview = (DockPanel)((DockPanel)form.preview.Child).Children[1];
            var status = (TextBlock)preview.Children[0];
            var step = ((WrapPanel)preview.Children[1]).Children.OfType<Button>().First();
            step.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!status.Text.Contains("Grounded") || graph.playing != 0)
                throw new InvalidOperationException("试运行未报告未满足的组合条件。");
            graph.trialFields["Grounded"].Text = "1";
            step.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (graph.playing != 1 || page.Dirty()) throw new InvalidOperationException("混合预览改变了资源或组合条件未生效。");
            form.Change(() => state.StateBlends[0].Nodes = [.. state.StateBlends[0].Nodes, new(3, 5)]);
            graph.Select(edge: 0);
            page.Undo!();
            if (page.Dirty() || graph.State.StateBlends[0].Nodes.Length != 3)
                throw new InvalidOperationException("未还原混合样本。");
            form.Change(() =>
            {
                graph.State.StateBlends.Clear();
                graph.State.StateBlends2D[0] = new() { Nodes = [new(0, 0, 0), new(1, -1, 1), new(2, 1, 1)] };
                graph.State.StateSettings[0] = new(2, false);
            });
            graph.Select(0);
            form.Preview();
            graph.trialFields["Direction"].Text = "-0.4";
            if (graph.probes["Direction"] != -.4f || !graph.trialFields.ContainsKey("Speed"))
                throw new InvalidOperationException("二维参数与试运行未联动。");
            page.Undo!();
            if (page.Dirty() || graph.State.StateBlends2D.Count != 0 || graph.State.StateSettings.Count != 0)
                throw new InvalidOperationException("二维混合或独立播放设置未还原。");
        }

        public static void CheckPlayback(GameObject owner)
        {
            var original = owner.Get<AnimatorComponent>()!;
            var meshes = owner.Meshes.ToArray();
            int state = original.State;
            var form = new LogicForm(new StateMachineAsset { Markers = [new(0, .1f, "OnStep")] }, owner);
            var graph = form.controller!;
            using var page = form.Page();
            page.Content.Measure(new Size(1350, 680));
            page.Content.Arrange(new Rect(0, 0, 1350, 680));
            var actor = graph.model ?? throw new InvalidOperationException("预览模型加载失败。");
            if (!graph.viewport.AllowDrop || graph.clipRows.Children.Count != original.Clips.Length ||
                !ReferenceEquals(graph.listedClips, form.clips))
                throw new InvalidOperationException("预览模型片段与状态图拖放列表不匹配。");
            var initial = actor.Actor.Meshes.Select(m => m.Vertices[0].Position).ToArray();
            graph.SeekTo(.35f);
            if (Math.Abs(actor.Animator.NormalizedTime - .35f) > .0001f ||
                initial.SequenceEqual(actor.Actor.Meshes.Select(m => m.Vertices[0].Position)))
                throw new InvalidOperationException("拖动播放时间没有更新模型姿态。");
            graph.SeekTo(1);
            if (actor.Animator.NormalizedTime != 1 || actor.Advance(.1f, 1, false))
                throw new InvalidOperationException("预览未停在片段末尾。");
            graph.SeekTo(0);
            actor.Advance(actor.Animator.Length * .25f, -1, true);
            if (Math.Abs(actor.Animator.NormalizedTime - .75f) > .0001f)
                throw new InvalidOperationException("预览循环倒放失败。");
            graph.loop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (graph.repeat || page.Dirty() || state != original.State || !meshes.SequenceEqual(owner.Meshes) ||
                ReferenceEquals(actor.Animator, original) || actor.Animator.Markers != null)
                throw new InvalidOperationException("预览未隔离动画资源与场景。");
            float target = actor.Animator.Length * .6f;
            graph.MoveNotification(0, target);
            if (!page.Dirty() || graph.State.Markers[0].Time != target || Math.Abs(actor.Animator.NormalizedTime - .6f) > .0001f)
                throw new InvalidOperationException("移动通知未更新事件与预览。");
            page.Undo!();
            if (page.Dirty() || graph.State.Markers[0].Time != .1f) throw new InvalidOperationException("通知轨道撤销失败。");
            form.Change(() => graph.State.Layers = [new() { Clip = 0, LocalSpace = true, Weight = .6f }]);
            graph.ShowLayers();
            if (actor.Animator.Layers.Count != 1 || actor.Animator.Layers[0] == graph.State.Layers![0])
                throw new InvalidOperationException("预览层未独立复制。");
            page.Undo!();
            graph.OpenMotion(MotionPage.Rig);
            graph.paths=true;
            graph.PositionModel();
            graph.SnapshotRig(actor.Frame(312,370));
            if(graph.nextRig==null || graph.route.Length==0 || page.Dirty())
                throw new InvalidOperationException("骨骼观察或轨迹采样改变了控制器。");
            form.Change(()=>graph.State.Tracks=new()
            {
                Feet={ [0]=new("步态",.1f,.6f) },
                Windows={ [0]=[new(.2f,.4f,"Touch","Lift")] },
                Montages=[new() { Name="检验", Slot="动作", Sections=[new() { Name="起手",Clip=0,
                    Windows=[new(.1f,.9f,"Enter","Exit")] }] }]
            });
            graph.OpenMotion(MotionPage.Gait);
            graph.OpenMotion(MotionPage.Montage);
            page.Content.Measure(new Size(1350,680));
            page.Content.Arrange(new Rect(0,0,1350,680));
            if (!actor.Animator.PlayMontage("检验")) throw new InvalidOperationException("动作预览未加载。");
            graph.AdvancePreview(actor.Animator.Length*.3f);
            graph.UpdateFrame();
            if(!graph.montageLabel.Text.Contains("起手") || original.Tracks!=null || !actor.Animator.PreviewOnly)
                throw new InvalidOperationException("蒙太奇未在独立角色上预览。");
            graph.OpenMotion(MotionPage.Rig);
            graph.OpenMotion(MotionPage.Montage);
            page.Undo!();
            if(graph.State.Tracks!=null || actor.Animator.PlayingMontage || page.Dirty())
                throw new InvalidOperationException("动作轨道未撤销。");
            if (original.Clips.Length < 3) return;
            form.Change(() =>
            {
                graph.State.StateBlends2D[0] = new() { Nodes = [new(0, 0, 0), new(1, -1, 1), new(2, 1, 1)] };
                graph.State.Transitions.Add(new(0, 1, "", AnimationCondition.If) { ExitTime = .5f, ExitOnly = true });
                graph.State.StateSettings[0] = new(2, false);
            });
            graph.Select(0);
            form.Preview();
            graph.AdvancePreview(actor.Animator.Length * .26f);
            if (graph.playing != 1 || graph.traversed != 0 || actor.Animator.State != 1 || !graph.repeat)
                throw new InvalidOperationException("实时判定未触发退出过渡或播放设置没有还原。");
        }
    }
}

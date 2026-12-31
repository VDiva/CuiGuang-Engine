using System.Windows;
using System.Windows.Controls;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    sealed partial class StateView
    {
        static string ConditionText(AnimationCondition op) => op switch
        {
            AnimationCondition.If => "为真", AnimationCondition.IfNot => "为假",
            AnimationCondition.Greater => "大于", AnimationCondition.Less => "小于",
            AnimationCondition.Equals => "等于", AnimationCondition.NotEqual => "不等于",
            _ => "触发器"
        };

        static bool HasThreshold(AnimationCondition op) => op is AnimationCondition.Greater or
            AnimationCondition.Less or AnimationCondition.Equals or AnimationCondition.NotEqual;

        static string DescribeRule(AnimationRule r) => $"{r.Parameter}  {ConditionText(r.Condition)}" +
            (HasThreshold(r.Condition) ? $"  {r.Threshold}" : "");

        static IEnumerable<AnimationRule> Rules(ClipTransition edge) =>
            Enumerable.Range(0, edge.RuleCount).Select(edge.Rule);

        static string RuleText(ClipTransition t)
        {
            var rules = string.Join(t.MatchAny ? " 或 " : " 且 ", Rules(t).Select(DescribeRule));
            if (t.ExitTime is not float exit) return rules;
            return $"进度 ≥ {exit:P0}" + (t.ExitOnly ? "" : $" 且 ({rules})");
        }

        void SetDefault(int id)
        {
            // Old files can contain the initial state only as Clip. Changing Entry
            // should leave that state visible, even when no transition uses it.
            if (id != State.Clip && State.Clip >= 0 && boxes.TryGetValue(State.Clip, out var old))
                SaveLocation(State.Clip, old.Location);
            State.Clip = id;
        }

        void AddState(Button anchor)
        {
            var used = State.ReferencedClips().ToHashSet();
            void Insert(int id) => form.Change(() =>
            {
                int cell = 0;
                SaveLocation(id, Vacant(ref cell));
                manual = false;
                selected = id;
                transition = null;
                inspector.ScrollToTop();
                Layout(!narrow);
            });
            if (form.clips.Length == 0)
            {
                int next = 0;
                while (used.Contains(next)) next++;
                Insert(next);
                return;
            }
            var options = Enumerable.Range(0, form.clips.Length).Where(i => !used.Contains(i)).ToArray();
            if (options.Length == 0) { form.hint.Text = "模型的所有片段都已加入状态图。"; return; }
            Menu(anchor, options.Select(i => (ClipText(i), "", (Action)(() => Insert(i)))).ToArray());
        }

        void Connect(int to)
        {
            if (linking is not int from || to < 0 || to == from) { linking = null; Draw(); return; }
            form.Change(() =>
            {
                selected = null;
                transition = State.Transitions.Count;
                State.Transitions.Add(new(from, to, "Trigger", AnimationCondition.Trigger, Fade: State.FadeSeconds));
                Layout(true);
                inspector.ScrollToTop();
            });
        }

        void NewTransition()
        {
            int from = selected ?? Any;
            int[] ids = State.ReferencedClips().ToArray();
            if (ids.Length == 0) { form.hint.Text = "请先设置默认片段。"; return; }
            if (ids.Length == 1) from = Any;
            linking = from;
            Connect(ids.First(i => i != from));
        }

        void DeleteSelection()
        {
            if (transition is int index)
            {
                form.Change(() => { State.Transitions.RemoveAt(index); transition = null; });
                return;
            }
            if (selected is not int id || id < 0 || id == State.Clip) return;
            form.Change(() =>
            {
                State.Nodes.RemoveAll(n => n.Clip == id);
                State.StateBlends.Remove(id);
                State.StateBlends2D.Remove(id);
                State.StateSettings.Remove(id);
                State.Transitions.RemoveAll(t => t.From == id || t.To == id);
                State.Markers.RemoveAll(m => m.Clip == id);
                State.Tracks?.Windows.Remove(id);
                if (State.MovingClip == id) State.MovingClip = -1;
                if (State.JumpClip == id) State.JumpClip = -1;
                selected = null;
            });
        }

        void Group(string title, FrameworkElement? actions = null)
        {
            details.Children.Add(Box(Docked(null, actions?.Margin(4), Text(title, Fg, 12, true).Margin(11)),
                "#303030", 31).Margin(0, 0, 0, 5));
        }

        void Field(string label, FrameworkElement value) => details.Children.Add(Label(label, value, 77).Margin(11, 3));

        void Note(string text)
        {
            var note = Text(text, Muted, 11.5);
            note.TextWrapping = TextWrapping.Wrap;
            details.Children.Add(note.Margin(11, 5, 11, 9));
        }

        Button Choose<T>(T value, IEnumerable<T> choices, Func<T, string> name, Action<T> set)
        {
            var button = Btn(Docked(null, Icon("down", Soft), Text(name(value))), name(value), () => { });
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Background = B("#171717");
            button.Click += (_, _) => Menu(button, choices.Select(v => (name(v), "", (Action)(() => form.Change(() => set(v))))).ToArray());
            return button;
        }

        void ControllerSettings()
        {
            var state = State;
            Group("默认与自动切换");
            void Slot(string label, int index, Action<int> set, bool optional = true)
            {
                var valid = form.clips.Length == 0 ? state.ReferencedClips() : Enumerable.Range(0, form.clips.Length);
                if (optional) valid = valid.Prepend(-1);
                var picker = Choose(index, valid, i => i < 0 ? "停用" : ClipText(i), optional ? set : SetDefault);
                if (form.clips.Length > 0) Field(label, picker);
                else
                {
                    var input = form.Integer(index, set, 67);
                    input.TextChanged += (_, _) =>
                    {
                        string value = int.TryParse(input.Text, out int i) && i >= 0 ? ClipText(i) :
                            optional && i == -1 ? "停用" : "选择";
                        picker.Content = Docked(null, Icon("down", Soft), Text(value));
                        picker.ToolTip = value;
                    };
                    Field(label, Docked(input.Margin(0, 0, 5), null, picker));
                }
            }
            Slot("默认状态", state.Clip, v => state.Clip = v, false);
            Slot("移动", state.MovingClip, v => state.MovingClip = v);
            Slot("腾空", state.JumpClip, v => state.JumpClip = v);
            Note("没有匹配的过渡时，先判断腾空，再判断移动。移动与腾空设为 -1 可停用。");
            Group("播放设置");
            Field("播放倍速", form.Number(state.Speed, x => state.Speed = x, double.NaN));
            Field("过渡（秒）", form.Number(state.FadeSeconds, x => state.FadeSeconds = x, double.NaN));
            Field("播放方式", Choose(state.Loop, new[] { true, false }, b => b ? "循环" : "单次播放", b => state.Loop = b));
            Field("动画分层", Btn("骨骼遮罩与分层", "编辑叠加片段和骨骼遮罩", ShowLayers));
            Note(form.clips.Length > 0 ? $"模型包含 {form.clips.Length} 个动画片段。" : "片段序号从 0 开始。选中带动画的模型后打开，可使用片段名称。");
        }

        void EditTransition(int i)
        {
            var steps = State.Transitions;
            var t = steps[i];
            void Swap(int j) => form.Change(() =>
            {
                (steps[i], steps[j]) = (steps[j], steps[i]);
                transition = j;
            });
            var up = Btn("↑", "提高优先级", () => Swap(i - 1), 27);
            var down = Btn("↓", "降低优先级", () => Swap(i + 1), 27);
            up.IsEnabled = i > 0;
            down.IsEnabled = i + 1 < steps.Count;
            Group($"过渡  {i + 1} / {steps.Count}", Row(up, down, Tool("trash", "删除过渡", DeleteSelection)));
            var ids = State.ReferencedClips();
            Field("起点", Choose(t.From, ids.Prepend(Any).Where(x => x != t.To), ClipText, x => steps[i] = steps[i] with { From = x }));
            Field("终点", Choose(t.To, ids.Where(x => x != t.From), ClipText, x => steps[i] = steps[i] with { To = x }));
            Field("混合（秒）", form.Number(t.Fade, x => steps[i] = steps[i] with { Fade = x }, double.NaN));
            Field("切换时机", Choose(t.ExitTime == null ? 0 : t.ExitOnly ? 2 : 1, new[] { 0, 1, 2 },
                mode => mode switch { 0 => "满足条件", 1 => "进度与条件", _ => "仅按进度" },
                mode => steps[i] = steps[i] with { ExitOnly = mode == 2, ExitTime = mode == 0 ? null : steps[i].ExitTime ?? .9f }));
            if (t.ExitTime is float exit)
            {
                Field("退出进度", form.Number(exit, x => steps[i] = steps[i] with { ExitTime = x }, double.NaN));
                Note("0 到 1 表示首个播放周期。0.9 表示至少播完 90%，循环或倒放也按已播进度计算。");
            }
            Note("按照编号从小到大判断，执行第一条满足条件的过渡。");
            if (t.ExitOnly) return;
            void SetRules(List<AnimationRule> list)
            {
                var first = list[0];
                steps[i] = steps[i] with { Parameter = first.Parameter, Condition = first.Condition, Threshold = first.Threshold,
                    AdditionalConditions = list.Count == 1 ? null : list.Skip(1).ToArray(), MatchAny = list.Count > 1 && steps[i].MatchAny };
            }
            Group("切换条件", Tool("plus", "添加条件", () => form.Change(() =>
                SetRules([.. Rules(steps[i]), new("Grounded", AnimationCondition.If)]))));
            if (t.RuleCount > 1)
                Field("匹配方式", Choose(t.MatchAny, new[] { false, true }, b => b ? "任一满足  OR" : "全部满足  AND",
                    value => steps[i] = steps[i] with { MatchAny = value }));
            for (int index = 0; index < t.RuleCount; index++)
            {
                int n = index;
                var rule = t.Rule(n);
                void ChangeRule(Func<AnimationRule, AnimationRule> edit)
                {
                    var list = Rules(steps[i]).ToList();
                    list[n] = edit(list[n]);
                    SetRules(list);
                }
                var input = form.Input(rule.Parameter, x => ChangeRule(r => r with { Parameter = x }));
                Field(t.RuleCount == 1 ? "参数" : $"参数 {n + 1}", t.RuleCount == 1 ? input :
                    Docked(null, Tool("trash", "删除条件", () => form.Change(() =>
                        SetRules(Rules(steps[i]).Where((_, k) => k != n).ToList()))), input));
                Field("条件", Choose(rule.Condition, Enum.GetValues<AnimationCondition>(), ConditionText,
                    value => ChangeRule(r => r with { Condition = value, Threshold = HasThreshold(value) ? r.Threshold : 0 })));
                if (HasThreshold(rule.Condition))
                    Field("阈值", form.Number(rule.Threshold, x => ChangeRule(r => r with { Threshold = x }), double.NaN));
                details.Children.Add(new Border { Height = 5 });
            }
            Note("0 为假，非零为真。只有过渡成功时才会消耗命中的触发器。");
        }

        void EditNode(int id)
        {
            Group(ClipText(id), id < 0 || State.Clip == id ? null : Tool("trash", "删除状态及相关过渡和事件", DeleteSelection));
            if (id == Any)
            {
                Note("从任意状态出发的过渡可在其他片段播放时触发。");
                return;
            }
            Field("片段序号", Text(id.ToString(Inv), Blue, 13, true));
            if (State.Clip == id) Field("入口", Caption("check", "默认状态", Green));
            else Field("入口", Btn("设为默认状态", "用此片段开始播放", () => form.Change(() => SetDefault(id))));
            if (source != null && (uint)id < form.clips.Length)
                Field("时长", Text($"{source.ClipDuration(id):0.###} 秒"));
            details.Children.Add(new Border { Height = 6 });
            EditBlend(id);
            if (State.StateSettings.TryGetValue(id, out var local))
            {
                Group("独立播放设置", Tool("undo", "恢复继承控制器的设置", () => form.Change(() => State.StateSettings.Remove(id))));
                Field("播放倍速", form.Number(local.Speed, value => State.StateSettings[id] = State.StateSettings[id] with { Speed = value }, double.NaN));
                Field("播放方式", Choose(local.Loop, new[] { true, false }, x => x ? "循环" : "单次播放",
                    value => State.StateSettings[id] = State.StateSettings[id] with { Loop = value }));
            }
            else Group("播放设置  ·  继承控制器", Btn("单独设置", "覆盖此状态的倍速和循环", () => form.Change(() =>
                State.StateSettings[id] = new(State.Speed, State.Loop))));
        }

        void TransitionList()
        {
            var steps = State.Transitions;
            Group(selected == null ? "过渡优先级" : "关联过渡", Tool("plus", "新建过渡", NewTransition));
            bool empty = true;
            for (int index = 0; index < steps.Count; index++)
            {
                int i = index;
                var t = steps[i];
                if (selected != null && selected != t.From && selected != t.To) continue;
                empty = false;
                var route = $"{ClipText(t.From)}  →  {ClipText(t.To)}";
                var condition = RuleText(t);
                var description = Text(condition, Soft, 11.5);
                var button = Btn(Docked(Text($"{i + 1:00}", Blue, 12, true).Margin(4, 0, 12), Icon("right", Muted),
                    Below(Text(route), description)), $"{route}\n{condition}", () => Select(edge: i));
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Height = 45;
                Highlight(button, transition == i);
                details.Children.Add(button.Margin(4));
                // Keep the summary live without rebuilding the focused text field.
                if (transition == i) activeRule = description;
            }
            if (empty) Note("拖动状态右侧的圆点到目标状态，创建过渡。");
        }

        void Markers()
        {
            var events = State.Markers;
            Group("动画事件", Tool("plus", "在当前播放位置添加通知", () =>
            {
                int id = selected ?? State.Clip;
                if (id < 0) { form.hint.Text = "请先设置默认片段。"; return; }
                AddNotification(id, id == displayed && model != null ? model.Animator.NormalizedTime * model.Animator.Length : 0);
            }));
            bool empty = true;
            for (int index = 0; index < events.Count; index++)
            {
                int i = index;
                var m = events[i];
                if (selected != null && selected != m.Clip) continue;
                empty = false;
                var clip = Choose(m.Clip, State.ReferencedClips(), ClipText, v => events[i] = events[i] with { Clip = v });
                Field("片段", Docked(null, Tool("trash", "删除事件", () => form.Change(() => events.RemoveAt(i))), clip));
                Field("时间（秒）", form.Number(m.Time, v => events[i] = events[i] with { Time = v }, double.NaN));
                Field("脚本方法", form.Input(m.Function, v => events[i] = events[i] with { Function = v }));
                details.Children.Add(new Border { Height = 7 });
            }
            if (empty) Note("播放到指定时间时，调用当前对象脚本上的同名无参方法。");
        }

        TextBlock? activeRule;

        void ShowDetails()
        {
            details.Children.Clear();
            drawWeights = null;
            activeRule = null;
            if (selected != null || transition != null) showLayers = false;
            if (selected != null || transition != null || showLayers) motionPage = null;
            if (motionPage != null) { MotionDetails(); return; }
            if (showLayers) { EditLayers(); return; }
            if (selected is int id) EditNode(id);
            else if (transition is int i) EditTransition(i);
            else ControllerSettings();
            TransitionList();
            if (transition == null && selected != Any) Markers();
        }
    }
}

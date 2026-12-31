using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    sealed partial class LogicGraph
    {
        const string LiveGreen = "#8CDFA3";
        public string? DebugProjectRoot { get; init; }
        public string? BlueprintId { get; init; }

        // One client identity per attachment. Serialize commands so an in-flight
        // poll cannot re-arm a breakpoint after the page has detached.
        sealed class Connection(BlueprintWatch.Actor target, string? project)
        {
            public readonly Guid Client = Guid.NewGuid();
            public readonly BlueprintWatch.Actor Target = target;
            public readonly string? Project = project;
            public readonly SemaphoreSlim Gate = new(1, 1);
        }

        Connection? connection;
        Task release = Task.CompletedTask;
        CancellationTokenSource? discovery;
        readonly DispatcherTimer liveTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
        readonly TextBlock liveName = Text("", Accent, 12.5, true);
        readonly TextBlock liveState = Text("", LiveGreen, 12, true);
        readonly TextBlock liveInfo = Text("", Soft, 12);
        readonly TextBlock liveValues = Text("", Fg, 12);
        Border livePanel = null!;
        Button playAction = null!, attachAction = null!, stepAction = null!, stopAction = null!;
        Node? liveNode;
        Edge? liveEdge;
        bool livePaused, closed;
        long liveSequence = -1;

        FrameworkElement LivePanel()
        {
            liveName.MaxWidth = 236;
            liveValues.TextWrapping = TextWrapping.Wrap;
            liveInfo.TextWrapping = TextWrapping.Wrap;
            var detach = Btn("脱离", "从真实场景脱离，保留本页断点   Shift+F5", StopDebug);
            var row = Docked(Row(liveState, Line(), liveName), detach, liveInfo.Margin(12, 2));
            var variables = Scroll(liveValues.Margin(0, 2));
            variables.MaxHeight = 68;
            livePanel = Box(Below(row, variables).Margin(14, 2, 10, 5), "#1D3229");
            livePanel.Visibility = Visibility.Collapsed;
            return livePanel;
        }

        void Report(string message, string color = Soft)
        {
            watch.Text = message;
            watch.ToolTip = message;
            watch.Foreground = B(color);
        }

        void GraphChanged(object? input = null)
        {
            history.Changed(input);
            if (connection == null) return;
            try
            {
                // Panning, arranging and adding disconnected nodes leave the
                // compiled rule sequence untouched and can keep the attachment.
                if (BlueprintWatch.Signature(Capture().Compile()) == connection.Target.Signature) return;
            }
            catch (Exception) { /* Incomplete edits cannot be mapped to the live scene. */ }
            StopDebug();
            Report("蓝图规则已修改，调试已脱离。保存并应用后可重新附加。", SelectedGold);
        }

        async void ChooseDebugTarget()
        {
            if (discovery != null || closed) return;
            using var cancel = new CancellationTokenSource();
            discovery = cancel;
            attachAction.IsEnabled = false;
            try
            {
                var rules = Capture().Compile();
                if (rules.Count == 0) { Report("请先连接事件和动作节点。", SelectedGold); return; }
                string signature = BlueprintWatch.Signature(rules);
                Report("正在查找使用此蓝图的场景对象…");
                var actors = await BlueprintWatch.ListAsync(DebugProjectRoot, cancel.Token);
                if (cancel.IsCancellationRequested || !attachAction.IsVisible) return;
                var choices = new List<DebugActorPicker.Item>();
                foreach (var target in actors)
                {
                    if (target.Signature != signature) continue;
                    bool linked = BlueprintId != null && BlueprintId == target.AssetId;
                    bool same = target.Name == owner.Name;
                    var description = (target.Remote ? "Rust 主编辑器" : "当前编辑器") +
                        (linked ? "  ·  已关联此蓝图" : same ? "  ·  当前对象同名" : "  ·  规则匹配");
                    choices.Add(new(target.Name, description, (linked ? 8 : 0) + (same ? 4 : 0) + (target.Remote ? 1 : 0),
                        () => Attach(target)));
                }
                if (choices.Count == 0)
                {
                    Report("场景中没有匹配的对象。请先保存蓝图并应用到对象，再附加调试。", SelectedGold);
                    return;
                }
                Report("选择要调试的对象。断点会暂停真实场景。", SelectedGold);
                DebugActorPicker.Open(attachAction, choices);
            }
            catch (Exception ex)
            {
                if (!cancel.IsCancellationRequested) Report(ex.GetBaseException().Message, EventTint);
            }
            finally
            {
                discovery = null;
                attachAction.IsEnabled = true;
            }
        }

        void Attach(BlueprintWatch.Actor target)
        {
            if (closed) return;
            try
            {
                if (BlueprintWatch.Signature(Capture().Compile()) != target.Signature)
                    throw new InvalidOperationException("当前规则与场景不一致，请保存并应用后再附加。");
            }
            catch (Exception error) { Report(error.GetBaseException().Message, EventTint); return; }
            StopDebug();
            connection = new(target, target.Remote ? DebugProjectRoot : null);
            liveName.Text = (target.Remote ? "Rust  ·  " : "本机  ·  ") + target.Name;
            liveName.ToolTip = liveName.Text;
            liveState.Text = "正在附加";
            liveState.Foreground = B(Accent);
            livePanel.Background = B("#20303F");
            livePanel.Visibility = Visibility.Visible;
            liveInfo.Text = liveValues.Text = "";
            liveValues.Visibility = Visibility.Collapsed;
            playAction.Content = Caption("play", "继续", LiveGreen);
            playAction.ToolTip = "继续运行真实场景   F5";
            stepAction.IsEnabled = playAction.IsEnabled = false;
            stopAction.ToolTip = "脱离场景调试   Shift+F5";
            attachAction.Content = Caption("target", "切换对象");
            Report("同步断点…", Accent);
            Synchronize("attach");
            surface.Focus();
        }

        void DetachLive()
        {
            if (connection is not { } previous) return;
            connection = null;
            liveTimer.Stop();
            liveNode = null;
            liveEdge = null;
            livePaused = false;
            liveSequence = -1;
            livePanel.Visibility = Visibility.Collapsed;
            playAction.Content = Caption("play", "试运行", LiveGreen);
            playAction.ToolTip = "手动触发选中事件或继续   F5";
            stepAction.IsEnabled = playAction.IsEnabled = true;
            stopAction.ToolTip = "停止并清空变量   Shift+F5";
            attachAction.Content = Caption("target", "附加场景");
            HighlightSelection(selectedNode, selectedEdge);
            release = Release(previous);
        }

        static async Task Release(Connection previous)
        {
            await previous.Gate.WaitAsync();
            try
            {
                await BlueprintWatch.SendAsync(previous.Project, previous.Client, previous.Target.Id, previous.Target.Signature,
                    "detach", [], CancellationToken.None);
            }
            catch (Exception) { /* Closing or lost bridge. Its lease also releases stale clients. */ }
            finally { previous.Gate.Release(); }
        }

        BlueprintWatch.Breakpoint[] Breakpoints()
        {
            if (nodes.Any(n=>n.Flow!=null) || edges.Any(e=>!e.Source.Source))
                return nodes.Select((n,i)=>(n,i)).Where(p=>p.n.Breakpoint)
                    .Select(p=>new BlueprintWatch.Breakpoint(p.i,false)).ToArray();
            var points = new List<BlueprintWatch.Breakpoint>();
            for (int i = 0; i < edges.Count; i++)
            {
                if (!edges[i].Enabled) continue;
                if (edges[i].Source.Breakpoint) points.Add(new(i, true));
                if (edges[i].Sink.Breakpoint) points.Add(new(i, false));
            }
            return points.ToArray();
        }

        async void Synchronize(string command)
        {
            if (connection is not { } active) return;
            if (command == "poll")
            {
                if (!active.Gate.Wait(0)) return;
            }
            else await active.Gate.WaitAsync();
            try
            {
                if (command == "attach") await release;
                if (active != connection) return;
                var frame = await BlueprintWatch.SendAsync(active.Project, active.Client, active.Target.Id, active.Target.Signature,
                    command, Breakpoints(), CancellationToken.None);
                if (active != connection) return;
                Display(frame);
                if (!liveTimer.IsEnabled) liveTimer.Start();
            }
            catch (Exception ex)
            {
                if (active != connection) return;
                StopDebug();
                Report("调试已脱离  ·  " + ex.GetBaseException().Message, EventTint);
            }
            finally { active.Gate.Release(); }
        }

        void CheckLiveDebug()
        {
            var runtime = BlueprintWatch.Local;
            if (runtime.Attached) return;
            var old = BlueprintWatch.LocalScene;
            Scene current = scene;
            using var play = new PlaySession(scene.Clone());
            try
            {
                BlueprintWatch.LocalScene = () => current;
                var target = runtime.List(scene).Single(o => o.Signature == BlueprintWatch.Signature(Capture().Compile()));
                HighlightSelection(edges[0].Source, null);
                ToggleBreakpoint();
                Attach(target);
                RaiseEvent(new RoutedEventArgs(UnloadedEvent));
                if (connection == null || !runtime.Attached || playAction.IsEnabled)
                    throw new InvalidOperationException("切换场景页时丢失蓝图调试连接。");
                current = play.Scene;
                runtime.Begin(play, scene);
                play.Start();
                CuiGuang.Input.Sample(["F"]);
                play.Step(.01f);
                CuiGuang.Input.Sample([]);
                Synchronize("poll");
                if (!runtime.Paused || liveNode != edges[0].Source || !stepAction.IsEnabled || play.Score != 0)
                    throw new InvalidOperationException("真实场景没有停在事件断点。");
                AdvanceDebug(true);
                if (!runtime.Paused || liveNode != edges[0].Sink || play.Score != 0)
                    throw new InvalidOperationException("事件单步没有停在动作之前。");
                AdvanceDebug(true);
                if (!runtime.Paused || play.Score != 1 || !liveValues.Text.Contains("分数  1"))
                    throw new InvalidOperationException("单步执行后调试变量没有更新。");
                AdvanceDebug(false);
                if (runtime.Paused) throw new InvalidOperationException("蓝图未继续运行。");
                HighlightSelection(edges[0].Sink, null);
                ToggleBreakpoint();
                if (Breakpoints().Length != 3) throw new InvalidOperationException("共享动作断点未映射到全部启用连线。");
                for (int i = 0; i < 5; ++i) play.Step(.1f);
                Synchronize("poll");
                if (!runtime.Paused || liveEdge != edges[1]) throw new InvalidOperationException("运行中添加断点未同步。");
                StopDebug();
                if (runtime.Attached || runtime.Paused || play.Score != 2)
                    throw new InvalidOperationException("脱离时没有释放暂停并继续待执行动作。");
            }
            finally
            {
                StopDebug();
                foreach (var node in nodes.Where(n => n.Breakpoint)) { node.Breakpoint = false; BuildCard(node); }
                runtime.Stop();
                BlueprintWatch.LocalScene = old;
            }
        }

        void Display(BlueprintWatch.Frame frame)
        {
            string color = frame.Paused ? SelectedGold : frame.Running ? LiveGreen : Accent;
            livePanel.Background = B(frame.Paused ? "#44321F" : frame.Running ? "#1D3229" : "#20303F");
            liveState.Text = !frame.Running ? "等待运行" : frame.Paused ? "调试暂停" : "运行中";
            liveState.Foreground = B(color);
            playAction.IsEnabled = frame.Running && frame.Paused;
            stepAction.IsEnabled = frame.Running && frame.Paused;
            int count = nodes.Count(n => n.Breakpoint);
            string note = !frame.Running ? "已附加，请回到主窗口启动场景。" : string.IsNullOrEmpty(frame.Message)
                ? frame.Paused ? "F5 继续    F10 单步    Shift+F5 脱离" : "正在观察真实场景" : frame.Message;
            Report($"{count} 个断点    ·    {note}", color);
            Edge? via = (uint)frame.Rule < edges.Count ? edges[frame.Rule] : null;
            Node? node = (uint)frame.Node<nodes.Count ? nodes[frame.Node] : frame.Source ? via?.Source : via?.Sink;
            string label = node == null ? "等待事件" : $"节点 {nodes.IndexOf(node)+1}   {NodeTitle(node)}";
            if (frame.History!=null)
            {
                stepsLog.Clear();
                foreach(var line in frame.History) AddStep(line);
            }
            else if (node!=null && frame.Sequence!=liveSequence) AddStep($"#{frame.Sequence}   {label}   {frame.Message}");
            liveInfo.Text = frame.Running ? $"#{frame.Sequence}    {label}    ·    {frame.Elapsed:0.00} 秒" : "断点已同步，切换标签页不会脱离。";
            var fields = new List<string> { $"分数  {frame.Score}" };
            if (frame.GamePaused) fields.Add("游戏内暂停");
            if (frame.Restart) fields.Add("请求重启");
            if (!string.IsNullOrEmpty(frame.Target))
                fields.Add($"目标  {frame.Target}  " + (frame.Enabled == null ? "未找到" : frame.Enabled.Value ? "启用" : "停用"));
            foreach (string value in frame.Values)
                fields.Add(via != null && value == $"{via.Source.Data.Event} → {via.Sink.Data.Action}"
                    ? $"{TitleOf(via.Source.Data.Event)} → {TitleOf(via.Sink.Data.Action)}" : value);
            liveValues.Text = string.Join("       ", fields);
            liveValues.ToolTip = string.Join("\n", fields);
            liveValues.Visibility = frame.Running ? Visibility.Visible : Visibility.Collapsed;
            if (liveSequence == frame.Sequence && liveNode == node && livePaused == frame.Paused && liveEdge == via) return;
            liveSequence = frame.Sequence;
            liveNode = node;
            liveEdge = via;
            livePaused = frame.Paused;
            if (frame.Paused && node != null)
            {
                HighlightSelection(node, via);
                var m = transform.Matrix;
                var center = m.Transform(new Point(node.Position.X + CardWidth / 2, node.Position.Y + CardHeight / 2));
                double w = surface.ActualWidth, h = surface.ActualHeight;
                if (w > 0 && h > 0 && (center.X < 0 || center.Y < 0 || center.X > w || center.Y > h))
                {
                    m.Translate(w / 2 - center.X, h / 2 - center.Y);
                    SetView(m);
                }
            }
            else HighlightSelection(selectedNode, selectedEdge);
        }
    }
}

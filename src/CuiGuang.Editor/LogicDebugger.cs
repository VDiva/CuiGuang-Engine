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
        readonly DispatcherTimer debugTimer = new() { Interval=TimeSpan.FromMilliseconds(320) };
        readonly TextBlock watch = Text("选中事件节点，试运行场景副本中的动作", Soft, 11.5);
        readonly Queue<(Node node,Edge? via,VisualLogicComponent? rule)> trace = [];
        readonly Queue<string> stepsLog=[];
        BlueprintExecution? sandboxFlow;
        Node? pausedAt, eventRoot;
        PlaySession? sandbox;
        GameObject? actor;
        string? debugVersion;
        int steps;

        FrameworkElement DebugStrip()
        {
            debugTimer.Tick += (_,_) => AdvanceDebug(false);
            liveTimer.Tick += (_, _) => Synchronize("poll");
            playAction = Btn(Caption("play", "试运行", LiveGreen), "手动触发选中事件或继续   F5", () => AdvanceDebug(false));
            attachAction = Btn(Caption("target", "附加场景"), "选择真实场景中的调试对象", ChooseDebugTarget);
            stepAction = Tool("step", "单步执行   F10", () => AdvanceDebug(true));
            stopAction = Tool("stop", "停止并清空变量   Shift+F5", StopDebug);
            var controls = Row(playAction, stepAction, stopAction,
                Btn("● 断点", "切换选中节点的断点   F9", ToggleBreakpoint), Line(), attachAction,
                Btn("轨迹","查看最近 32 次执行，含分支去向和变量变化",ShowStepLog), Line());
            var top = Box(Docked(controls, null, watch.Margin(8)).Margin(10), Header, 34);
            return Below(top, LivePanel());
        }

        void ToggleBreakpoint()
        {
            if(selectedNode is not {} node) { watch.Text="请先选择一个节点。"; return; }
            if (!node.Ports.Keys.Any(p=>p.Type==FlowType.Exec))
            { watch.Text="数据节点在读取时求值，请在使用它的执行节点上打断点。"; return; }
            node.Breakpoint=!node.Breakpoint;
            BuildCard(node);
            watch.Text=node.Breakpoint ? "已添加断点，执行此节点前暂停。" : "已移除断点。";
            if (connection != null) Synchronize("poll");
            surface.Focus();
        }
        void StopDebug()
        {
            debugTimer.Stop();
            DetachLive();
            trace.Clear();
            sandboxFlow=null;
            stepsLog.Clear();
            liveNode=null; liveEdge=null; livePaused=false;
            HighlightSelection(selectedNode,selectedEdge);
            pausedAt=eventRoot=null;
            sandbox?.Dispose(); sandbox=null; actor=null;
            debugVersion=null; steps=0;
            watch.Text="选中事件节点，试运行场景副本中的动作";
            watch.Foreground=B(Soft);
            watch.ToolTip = null;
        }

        // Inject one event and execute its compiled connections in the same order as PlaySession.
        // Never start the full session here. Scripts, global input and physics belong to play mode.
        void AdvanceDebug(bool single)
        {
            if (connection != null)
            {
                Synchronize(single ? "step" : "continue");
                return;
            }
            debugTimer.Stop();
            try
            {
                if(PlaySession.Current!=null) throw new InvalidOperationException("请先停止场景运行。");
                var graph=Capture();
                var version=System.Text.Json.JsonSerializer.Serialize(graph);
                if(debugVersion!=null && version!=debugVersion)
                {
                    StopDebug();
                    watch.Text="图已修改，已重置试运行。请重新触发事件。";
                    return;
                }
                if(graph.UsesFlow)
                {
                    AdvanceFlow(graph,version,single);
                    return;
                }
                if(trace.Count==0)
                {
                    var source=selectedNode is {Source:true} ? selectedNode : selectedEdge?.Source ??
                        (eventRoot!=null && nodes.Contains(eventRoot) ? eventRoot : edges.FirstOrDefault(e=>e.Enabled && (selectedNode==null || e.Sink==selectedNode))?.Source);
                    if(source==null || !edges.Any(e=>e.Enabled && e.Source==source))
                        throw new InvalidOperationException("请先选择有启用连线的事件节点。");
                    var rules=graph.Compile();
                    if(sandbox==null)
                    {
                        var copy=scene.Clone();
                        int index=scene.Objects.IndexOf(owner);
                        if(index<0) { actor=new GameObject(owner.Name); copy.Objects.Add(actor); }
                        else actor=copy.Objects[index];
                        sandbox=new PlaySession(copy);
                        debugVersion=version;
                    }
                    eventRoot=source;
                    trace.Enqueue((source,null,null));
                    for(int i=0;i<edges.Count;i++)
                        if(edges[i].Source==source && rules[i].Enabled) trace.Enqueue((edges[i].Sink,edges[i],rules[i]));
                }
                var (node,via,rule)=trace.Peek();
                HighlightSelection(node,via);
                var target=string.IsNullOrWhiteSpace(rule?.Target) ? actor : sandbox!.Find(rule.Target);
                bool stop=!single && node.Breakpoint && pausedAt!=node;
                string action=rule==null ? TitleOf(node.Data.Event) : TitleOf(rule.Action);
                if(stop) pausedAt=node;
                else
                {
                    pausedAt=null;
                    trace.Dequeue(); steps++;
                    if(rule!=null) sandbox!.Act(rule.Action,rule.Target,actor!);
                    AddStep($"#{steps}   {action}   分数 {sandbox!.Score}");
                }
                var state=stop?"断点":trace.Count==0?"结束":single?"单步":"运行";
                var targetState=target==null ? $"找不到 {rule?.Target}" : $"{target.Name} · {(target.Enabled?"启用":"停用")}";
                watch.Text=$"{state}  #{steps}  {action}    |    分数 {sandbox!.Score}    暂停 {(sandbox.Paused?1:0)}    重启 {(sandbox.RestartRequested?1:0)}    {targetState}";
                watch.ToolTip=watch.Text;
                watch.Foreground=B(stop ? SelectedGold : Accent);
                if(!single && !stop && trace.Count>0) debugTimer.Start();
            }
            catch(Exception ex)
            {
                StopDebug(); watch.Text=ex.GetBaseException().Message; watch.Foreground=B(EventTint);
            }
        }

        void AddStep(string line)
        {
            if (stepsLog.Count>=32) stepsLog.Dequeue();
            stepsLog.Enqueue(line);
        }

        void ShowStepLog()
        {
            if (stepsLog.Count==0) { Report("等待事件执行。"); return; }
            var info=new TextBox
            {
                Text=string.Join(Environment.NewLine,stepsLog),IsReadOnly=true,TextWrapping=TextWrapping.Wrap,
                Width=390,MaxHeight=350,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new(12)
            };
            var popup=new System.Windows.Controls.Primitives.Popup
            {
                Child=Box(info,Bg), StaysOpen=false, PlacementTarget=watch,
                Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom
            };
            popup.Opened+=(_,_)=>info.ScrollToEnd();
            popup.IsOpen=true;
        }

        void AdvanceFlow(BlueprintAsset graph,string version,bool single)
        {
            if(sandboxFlow==null || sandboxFlow.Current<0)
            {
                var root=selectedNode is {Source:true} or {Flow.Op:FlowOp.Function} ? selectedNode : eventRoot ??
                    nodes.FirstOrDefault(n=>n.Source && edges.Any(e=>e.Enabled && e.Source==n));
                if (root==null || !edges.Any(e=>e.Enabled && e.Source==root))
                    throw new InvalidOperationException("请选择已连接的事件或函数入口。");
                var rules=graph.Compile();
                if(sandbox==null)
                {
                    var copy=scene.Clone();
                    int index=scene.Objects.IndexOf(owner);
                    if(index<0) { actor=new GameObject(owner.Name); copy.Objects.Add(actor); }
                    else actor=copy.Objects[index];
                    sandbox=new PlaySession(copy);
                    debugVersion=version;
                }
                int source=nodes.IndexOf(root);
                eventRoot=root;
                sandboxFlow=new(sandbox,actor!,rules.FirstOrDefault(r=>r.FlowRoot==source) ?? rules.First(),new FlowPlan(graph),source);
            }
            var run=sandboxFlow;
            if (run.Wait>0)
            {
                run.Wait=single ? 0 : Math.Max(0,run.Wait-(float)debugTimer.Interval.TotalSeconds);
                if (run.Wait>0) { Report($"等待   {run.Wait:0.00} 秒    ·    F10 跳过等待"); debugTimer.Start(); return; }
            }
            liveNode=nodes[run.Current];
            liveEdge=run.Via>=0 ? edges[run.Via] : null;
            bool stop=!single && liveNode.Breakpoint && pausedAt!=liveNode;
            livePaused=stop || single;
            HighlightSelection(liveNode,liveEdge);
            if (stop)
            {
                pausedAt=liveNode;
                Report($"断点    节点 {run.Current+1}   {NodeTitle(liveNode)}   ·   F5 继续，F10 单步",SelectedGold);
                return;
            }
            pausedAt=null;
            run.Step(true);
            string step=$"#{++steps}   节点 {run.Last+1}   {NodeTitle(liveNode)}    {run.Detail}";
            AddStep(step);
            string variables=string.Join("     ",run.DebugValues().Take(12).Select(v=>$"{v.Key} = {v.Value:G5}"));
            Report($"{(run.Current<0 ? "结束" : single ? "单步" : "运行")}    {step}    分数 {sandbox!.Score}    {variables}",Accent);
            if (!single && run.Current>=0) debugTimer.Start();
        }
    }
}

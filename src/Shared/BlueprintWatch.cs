using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.Editor;

internal static partial class BlueprintWatch
{
    internal sealed record Actor(Guid Id, string Name, string AssetId, string Signature, bool Remote=false);
    internal readonly record struct Breakpoint(int Rule, bool Source);
    internal sealed record Frame(bool Running, bool Paused, int Rule, bool Source, long Sequence,
        int Score, float Elapsed, bool GamePaused, bool Restart, string Target, bool? Enabled, string[] Values, string Message,
        int Node=-1, string[]? History=null);

    // Layout and node IDs can change between a scene, an inline graph and its asset.
    // Use the ordered compiled rules, including disabled edges, for the runtime mapping.
    readonly record struct RuleValue(bool Enabled, EventKind Event, string Key, int IntervalBits, GameAction Action, string Target,
        int? FlowRoot,string? Layout)
    {
        internal static RuleValue Read(VisualLogicComponent r) => new(r.Enabled,r.Event,
            r.Event==EventKind.KeyPress ? r.Key : "",
            r.Event==EventKind.Timer ? BitConverter.SingleToInt32Bits(r.Interval) : 0,
            r.Action,r.Action.UsesTarget() ? r.Target : "",r.FlowRoot,r.FlowRoot.HasValue ? r.GraphLayout : null);
    }
    internal static string Signature(IEnumerable<VisualLogicComponent> rules)
    {
        var layouts=new Dictionary<string,string>();
        RuleValue Normalize(VisualLogicComponent rule)
        {
            var value=RuleValue.Read(rule);
            if (value.Layout is not {} source) return value;
            if (!layouts.TryGetValue(source,out var key))
            {
                var flow=BlueprintAsset.DecodeFlow(source);
                var normalized=new { Nodes=flow.Nodes.Select(n=>new { n.Source,n.Data,n.Flow }), flow.Edges };
                layouts[source]=key=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(normalized)));
            }
            return value with { Layout=key };
        }
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(rules.Select(Normalize))));
    }

    internal sealed class Runtime
    {
        sealed class Identity { internal readonly Guid Id=Guid.NewGuid(); }
        readonly ConditionalWeakTable<GameObject,Identity> identities=new();
        readonly Dictionary<Guid,WeakReference<GameObject>> actors=[];
        readonly Dictionary<VisualLogicComponent,int> order=[];
        readonly List<RuleValue> compiled=[];
        readonly HashSet<Breakpoint> points=[];
        readonly Queue<(GameObject Owner, VisualLogicComponent Rule, BlueprintExecution? Flow)> pending=[];
        readonly Queue<string> history=[];
        int activeNode=-1;
        string? flowTarget;
        GameObject? owner;
        PlaySession? session;
        Guid client, actor;
        string signature="", message="";
        long sequence, heartbeat;
        bool atSource, afterAction, stepNext;
        int last=-1;
        VisualLogicComponent? current;
        internal bool Paused {get;private set;}
        internal bool Attached => owner!=null;
        internal string? Banner => Paused ? $"蓝图暂停  ·  {owner?.Name}  ·  {(activeNode<0 ? $"连线 {last+1}" : $"节点 {activeNode+1}")}  ·  {message}" : null;
        internal bool Knows(Guid id)=>id==actor && Attached || actors.ContainsKey(id);

        internal Actor[] List(Scene scene)
        {
            var result=new List<Actor>();
            actors.Clear();
            foreach(var o in scene.Objects)
            {
                if(!o.Components.Any(c=>c is VisualLogicComponent)) continue;
                var id=identities.GetValue(o,static _=>new()).Id;
                actors[id]=new(o);
                result.Add(new(id,o.Name,o.AssetLinks.GetValueOrDefault(".cgbp")??"",
                    Signature(o.Components.OfType<VisualLogicComponent>())));
                if(result.Count>=2048)break;
            }
            return result.ToArray();
        }

        void MapRules(GameObject target)
        {
            order.Clear(); compiled.Clear();
            foreach(var rule in target.Components.OfType<VisualLogicComponent>())
            {
                order[rule]=compiled.Count;
                compiled.Add(RuleValue.Read(rule));
            }
        }

        bool RulesMatch(GameObject target)
        {
            int index=0;
            foreach(var c in target.Components)
            {
                if(c is not VisualLogicComponent rule) continue;
                if(!order.TryGetValue(rule,out var previous) || previous!=index ||
                    compiled[previous]!=RuleValue.Read(rule)) return false;
                index++;
            }
            return index==compiled.Count;
        }

        // Called before Start, while the initial scene clone is still index-aligned.
        internal void Begin(PlaySession play, Scene original)
        {
            if(session!=null) Stop();
            session=play;
            if(owner==null) return;
            int index=original.Objects.IndexOf(owner);
            if((uint)index>=play.Scene.Objects.Count ||
                Signature(play.Scene.Objects[index].Components.OfType<VisualLogicComponent>())!=signature)
            {
                Release(false);
                return;
            }
            owner=play.Scene.Objects[index];
            MapRules(owner);
            play.BeforeBlueprint=Intercept;
            play.BeforeFlow=InterceptFlow;
            message="等待事件";
        }

        internal void Stop()
        {
            Release(false);
            session=null;
            actors.Clear();
        }

        internal void Tick(long now)
        {
            if (Attached && now-heartbeat>5000) Release(true);
        }

        void Release(bool runPending)
        {
            if(session!=null) { session.BeforeBlueprint=null; session.BeforeFlow=null; }
            Paused=afterAction=stepNext=false;
            owner=null; client=actor=Guid.Empty;
            signature=message=""; last=-1; current=null; sequence=0; atSource=false;
            points.Clear();
            activeNode=-1; flowTarget=null; history.Clear();
            try
            {
                if(runPending && session!=null)
                    while(pending.TryDequeue(out var item))
                    {
                        if (item.Flow is {} flow) { if (Valid(item.Owner,item.Rule)) flow.Run(); }
                        else Execute(item.Owner,item.Rule);
                    }
            }
            finally { pending.Clear(); order.Clear(); compiled.Clear(); }
        }

        bool Intercept(GameObject target, VisualLogicComponent rule)
        {
            if(Paused)
            {
                // Preserve the order of subsequent blueprint actions in this simulation tick.
                pending.Enqueue((target,rule,null));
                return true;
            }
            if(target!=owner || !order.TryGetValue(rule,out int index)) return false;
            activeNode=-1; last=index; current=rule; atSource=true; sequence++;
            if(stepNext || points.Contains(new(index,true))) { message=stepNext?"下一事件":"事件断点"; stepNext=false; }
            else
            {
                atSource=false; sequence++;
                if(!points.Contains(new(index,false))) { message="已执行"; return false; }
                message="动作断点";
            }
            Paused=true;
            pending.Enqueue((target,rule,null));
            return true;
        }

        bool Valid(GameObject target,VisualLogicComponent rule)
        {
            // Never execute a replacement action under a stale breakpoint.
            if(order.TryGetValue(rule,out var index) && compiled[index]!=RuleValue.Read(rule)) return false;
            return session!.Scene.Objects.Contains(target) && target.Components.Contains(rule) && rule.Enabled;
        }

        void Execute(GameObject target,VisualLogicComponent rule)
        {
            if(Valid(target,rule)) session!.Act(rule.Action,rule.Target,target);
        }

        bool InterceptFlow(BlueprintExecution flow)
        {
            if (!Paused && flow.Owner!=owner) return false;
            pending.Enqueue((flow.Owner,flow.Rule,flow));
            if (!Paused && DrainFlow(flow,false,false)) pending.Dequeue();
            return true;
        }

        // One queue for legacy rules and continuations preserves same-tick ordering.
        // Return false while the head is suspended before its next executable node.
        bool DrainFlow(BlueprintExecution flow,bool skip,bool step)
        {
            if (!Valid(flow.Owner,flow.Rule)) return true;
            if (flow.Owner!=owner) { flow.Run(); return true; }
            current=flow.Rule;
            atSource=false;
            while(flow.Ready)
            {
                activeNode=flow.Current; last=flow.Via; flowTarget=flow.TargetName; sequence++;
                if(!skip && (stepNext || points.Contains(new(activeNode,false))))
                {
                    Paused=true;
                    message=stepNext ? "下一节点" : "节点断点";
                    stepNext=false;
                    return false;
                }
                skip=false;
                flow.Step(true);
                var detail=flow.Detail.Length>96 ? flow.Detail[..96]+"…" : flow.Detail;
                if(history.Count>=32) history.Dequeue();
                history.Enqueue($"#{sequence}   节点 {activeNode+1}   {detail}");
                message=detail.Length>0 ? detail : "已执行";
                if (step)
                {
                    if (flow.Ready) stepNext=true;
                    else { afterAction=true; Paused=true; }
                }
            }
            flow.ScheduleWait();
            return true;
        }

        internal void Resume(bool step)
        {
            if(!Paused || session==null) return;
            if(!afterAction && pending.TryPeek(out var head) && head.Flow is {} stopped)
            {
                Paused=false;
                if (!DrainFlow(stopped,true,step)) return;
                pending.Dequeue();
                if (Paused) return;
                afterAction=true;
            }
            if(!afterAction && pending.TryPeek(out var item))
            {
                if(atSource)
                {
                    atSource=false; sequence++;
                    if(step || points.Contains(new(last,false))) { message=step?"即将执行动作":"动作断点"; return; }
                }
                pending.Dequeue();
                Execute(item.Owner,item.Rule);
                sequence++;
                message="动作已执行";
                if(step) { afterAction=true; return; }
            }
            Paused=afterAction=false;
            while(pending.TryPeek(out item))
            {
                if (item.Flow is {} flow)
                {
                    stepNext=step;
                    if(!DrainFlow(flow,false,false)) return;
                    pending.Dequeue();
                    continue;
                }
                if(item.Owner==owner && order.TryGetValue(item.Rule,out int index))
                {
                    activeNode=-1; last=index; current=item.Rule; atSource=true; sequence++;
                    if(step || points.Contains(new(index,true))) { Paused=true; message=step?"下一事件":"事件断点"; return; }
                    atSource=false; sequence++;
                    if(points.Contains(new(index,false))) { Paused=true; message="动作断点"; return; }
                }
                pending.Dequeue();
                Execute(item.Owner,item.Rule);
            }
            stepNext=step;
            message=step ? "等待下一事件" : "等待事件";
        }

        internal Frame Handle(Scene scene,Guid token,Guid id,string expected,string command,Breakpoint[] breaks)
        {
            Tick(Environment.TickCount64);
            if(token==Guid.Empty || id==Guid.Empty || breaks==null || breaks.Length>8192)
                throw new InvalidOperationException("无效的蓝图调试请求。");
            if(command=="attach" && !Attached)
            {
                if(!actors.TryGetValue(id,out var reference) || !reference.TryGetTarget(out var target) ||
                    !scene.Objects.Contains(target)) throw new InvalidOperationException("场景已变化，请重新选择调试对象。");
                if(Signature(target.Components.OfType<VisualLogicComponent>())!=expected)
                    throw new InvalidOperationException("场景中的规则与蓝图不一致，请先应用蓝图。");
                owner=target; actor=id; client=token; signature=expected;
                MapRules(target);
                if(session!=null) { session.BeforeBlueprint=Intercept; session.BeforeFlow=InterceptFlow; }
                message=session==null?"已附加，等待场景运行":"等待事件";
            }
            if(client!=token || actor!=id || owner==null)
                throw new InvalidOperationException(Attached?"此场景已有蓝图调试器连接。":"已结束调试，请重新连接场景。");
            if(command=="detach")
            {
                Release(true);
                return Snapshot();
            }
            if(!scene.Objects.Contains(owner) || signature!=expected || !RulesMatch(owner))
            {
                Release(true);
                throw new InvalidOperationException("调试对象或蓝图已更换，请重新附加。");
            }
            heartbeat=Environment.TickCount64;
            points.Clear(); points.UnionWith(breaks);
            switch(command)
            {
                case "continue": Resume(false); break;
                case "step": Resume(true); break;
                case "attach": case "poll": break;
                default: throw new InvalidOperationException("未知调试操作。");
            }
            return Snapshot();
        }

        internal Frame Snapshot()
        {
            var target=owner;
            if (activeNode>=0 && !string.IsNullOrWhiteSpace(flowTarget)) target=session?.Find(flowTarget);
            if(current is {} r && r.Action.UsesTarget() && !string.IsNullOrWhiteSpace(r.Target))
                target=session!=null ? session.Find(r.Target) : null;
            var values=new List<string>();
            if(current!=null && current.FlowRoot==null) values.Add($"{current.Event} → {current.Action}");
            if(owner!=null)
            {
                values.Add($"位置  {owner.Position.X:0.##}, {owner.Position.Y:0.##}, {owner.Position.Z:0.##}");
                if(owner.Get<LogicAssetsComponent>() is {} logic)
                    foreach(var (k,v) in logic.Values.Take(32)) values.Add($"{k}  {v:0.###}");
                if (session!=null && activeNode>=0)
                {
                    var visible = pending.TryPeek(out var head) && head.Owner==owner && head.Flow!=null
                        ? head.Flow.DebugValues() : session.BlueprintVariables(owner);
                    foreach(var (k,v) in visible.Take(32)) values.Add($"{k}  {v:G5}");
                }
                if(owner.Get<AnimatorComponent>() is {State:>=0} animator)
                    values.Add($"动画  {animator.State}  {animator.NormalizedTime:P0}");
            }
            return new(session!=null,Paused,last,atSource,sequence,session?.Score??0,session?.Elapsed??0,
                session?.Paused??false,session?.RestartRequested??false,target?.Name??(activeNode>=0 ? flowTarget : null)??current?.Target??"",target?.Enabled,
                values.ToArray(),message,activeNode,history.Count==0 ? null : history.ToArray());
        }
    }
}

using System.Runtime.CompilerServices;

namespace CuiGuang.Core;

/// <summary>Validated immutable plan shared by instances with identical graphs in one play session.</summary>
internal sealed class FlowPlan
{
    internal readonly BlueprintAsset Graph;
    internal readonly Dictionary<(int Node, FlowPin Pin), int> Inputs = [];
    internal readonly Dictionary<(int Node, FlowPin Pin), List<int>> Outputs = [];
    internal readonly Dictionary<string,int> Functions = new(StringComparer.Ordinal);
    internal readonly HashSet<int> PauseControls=[];

    internal FlowPlan(BlueprintAsset graph)
    {
        Graph=graph;
        for (int i=0;i<graph.Nodes.Count;i++)
            if (graph.Nodes[i].Flow is { Op:FlowOp.Function } op) Functions.Add(op.Text,i);
        for (int i=0;i<graph.Edges.Count;i++)
        {
            var e=graph.Edges[i];
            if (!e.Enabled) continue;
            if (e.Output==FlowPin.Value) Inputs.Add((e.Sink,e.Input),e.Source);
            else
            {
                if (!Outputs.TryGetValue((e.Source,e.Output),out var exits)) Outputs.Add((e.Source,e.Output),exits=[]);
                exits.Add(i);
            }
        }
        // Only keyboard entries with a path to Pause or Restart can dispatch
        // while gameplay is paused. Pure data wires do not establish such a path.
        var parents=new Dictionary<int,List<int>>();
        void Route(int a,int b)
        {
            if(!parents.TryGetValue(b,out var list)) parents.Add(b,list=[]);
            list.Add(a);
        }
        foreach(var edge in graph.Edges)
            if(edge.Enabled && edge.Output!=FlowPin.Value) Route(edge.Source,edge.Sink);
        var candidates=new Stack<int>();
        for(int i=0;i<graph.Nodes.Count;i++)
        {
            var n=graph.Nodes[i];
            if(n.Flow is {Op:FlowOp.Call} call) Route(i,Functions[call.Text]);
            if(!n.Source && n.Flow==null && n.Data.Action is GameAction.Pause or GameAction.Restart)
                candidates.Push(i);
        }
        while(candidates.TryPop(out int node))
            if(PauseControls.Add(node) && parents.TryGetValue(node,out var links))
                foreach(int p in links) candidates.Push(p);
    }
}

/// <summary>One independent event invocation. Execution order is depth first, then authored wire order.</summary>
internal sealed class BlueprintExecution
{
    internal readonly PlaySession Play;
    internal readonly GameObject Owner;
    internal readonly VisualLogicComponent Rule;
    readonly FlowPlan plan;
    readonly Dictionary<string,float> variables;
    readonly Stack<(int Node,int Edge)> stack=new();
    // The continuation depth marks the boundary between the callee and its caller.
    // Keeping it with the invocation preserves nested calls across delays and breakpoints.
    sealed class Scope(int caller,int depth,float a,float b)
    {
        internal readonly int Caller=caller, Depth=depth;
        internal readonly float A=a, B=b;
        internal Dictionary<string,float>? Locals;
        internal Dictionary<int,float>? Results;
        internal float Return;
    }
    readonly Stack<Scope> callers = new();
    Scope scope;
    readonly Action<float>? completed;
    internal IEnumerable<KeyValuePair<string,float>> DebugValues()
    {
        if (scope.Caller >= 0 || entryFunction)
        {
            yield return new("参数 A", scope.A);
            yield return new("参数 B", scope.B);
        }
        if (scope.Locals != null)
            foreach (var pair in scope.Locals) yield return new("局部 " + pair.Key,pair.Value);
        foreach (var pair in variables) yield return pair;
    }
    readonly bool entryFunction;
    readonly record struct Value(float Number, string? Name = null);
    readonly Dictionary<int,Value> calculated=[];
    int budget=4096;
    internal int Current => stack.TryPeek(out var step) ? step.Node : -1;
    internal int Via => stack.TryPeek(out var step) ? step.Edge : -1;
    internal int Last { get; private set; }=-1;
    internal int LastEdge { get; private set; }=-1;
    internal string Detail { get; private set; }="";
    internal float Wait;
    internal bool Ready => stack.Count!=0 && Wait<=0;
    internal string? TargetName
    {
        get
        {
            if (!Ready) return null;
            var node=plan.Graph.Nodes[Current];
            if (node.Flow!=null || node.Source || !node.Data.Action.UsesTarget()) return null;
            return Input(Current,FlowPin.Target).Name ?? node.Data.Target;
        }
    }

    internal BlueprintExecution(PlaySession play, GameObject owner, VisualLogicComponent rule, FlowPlan graph, int index,
        float a=0, float b=0, Action<float>? completed=null)
    {
        Play=play; Owner=owner; Rule=rule; plan=graph;
        variables=play.BlueprintVariables(owner);
        scope = new(-1,0,a,b);
        this.completed=completed;
        entryFunction=graph.Graph.Nodes[index].Flow?.Op==FlowOp.Function;
        stack.Push((index,-1));
    }

    float Read(string name,float fallback)
    {
        if (variables.TryGetValue(name,out float existing)) return existing;
        var board=Owner.Get<LogicAssetsComponent>();
        if (board!=null && board.Values.TryGetValue(name,out var bound)) return bound;
        if (board?.Blackboard?.Entries.FirstOrDefault(e=>e.Key==name) is {} entry) return entry.Value;
        variables[name]=fallback;
        return fallback;
    }

    Value Input(int node, FlowPin pin, Value fallback=default, int depth=0)
    {
        if (!plan.Inputs.TryGetValue((node,pin),out int id)) return fallback;
        if (calculated.TryGetValue(id,out var cached)) return cached;
        if (depth>=128) throw new InvalidDataException("数据依赖超过 128 层。");
        var f=plan.Graph.Nodes[id].Flow!;
        if (f.Op==FlowOp.Call)
        {
            if (scope.Results?.TryGetValue(id,out float val)==true) return new(val);
            throw new InvalidDataException($"节点 {id+1} 尚未返回，请先连接并执行调用。");
        }
        float a=Input(id,FlowPin.A,depth:depth+1).Number, b=Input(id,FlowPin.B,depth:depth+1).Number;
        Value result=f.Op switch
        {
            FlowOp.Get => new(Read(f.Text,f.Number)),
            FlowOp.ArgumentA => new(scope.A),
            FlowOp.ArgumentB => new(scope.B),
            FlowOp.LocalGet => new(scope.Locals?.GetValueOrDefault(f.Text,f.Number) ?? f.Number),
            FlowOp.Number => new(f.Number),
            FlowOp.Boolean => new(f.Number!=0 ? 1 : 0),
            FlowOp.Object => new(0,f.Text),
            FlowOp.IsEnabled => new(Resolve(Input(id,FlowPin.Target,depth:depth+1).Name)?.Enabled==true ? 1 : 0),
            FlowOp.Greater => new(a>b ? 1 : 0),
            FlowOp.Less => new(a<b ? 1 : 0),
            FlowOp.Equal => new(a==b ? 1 : 0),
            FlowOp.And => new(a!=0 && b!=0 ? 1 : 0),
            FlowOp.Not => new(a==0 ? 1 : 0),
            FlowOp.Add => new(a+b),
            FlowOp.Subtract => new(a-b),
            FlowOp.Multiply => new(a*b),
            FlowOp.Divide when b==0 => throw new InvalidDataException($"节点 {id+1} 不能除以 0。"),
            FlowOp.Divide => new(a/b),
            _ => throw new InvalidDataException("无效的数据节点。")
        };
        if (!float.IsFinite(result.Number)) throw new InvalidDataException($"节点 {id+1} 的数值溢出。");
        calculated[id]=result;
        return result;
    }

    GameObject? Resolve(string? target) => string.IsNullOrWhiteSpace(target) ? Owner : Play.Find(target);

    void Push(FlowPin port)
    {
        if (!plan.Outputs.TryGetValue((Last,port),out var edges)) return;
        if (edges.Count > budget-stack.Count) throw new InvalidDataException("事件执行次数超过 4096 次。");
        for (int i=edges.Count-1;i>=0;i--)
            stack.Push((plan.Graph.Edges[edges[i]].Sink,edges[i]));
    }

    internal void Step(bool inspect)
    {
        if (!Ready) return;
        (Last,LastEdge)=stack.Pop();
        calculated.Clear();
        Detail="";
        long started = Play.ProfileStep ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        try
        {
            if (--budget<0) throw new InvalidDataException("事件执行次数超过 4096 次。");
            var node=plan.Graph.Nodes[Last];
            var flow=node.Flow;
            switch (flow?.Op)
            {
                case null:
                    if (!node.Source)
                    {
                        string target=Input(Last,FlowPin.Target).Name ?? node.Data.Target;
                        Play.Act(node.Data.Action,target,Owner);
                        if (inspect) Detail=string.IsNullOrEmpty(target) ? Owner.Name : target;
                    }
                    break;
                case FlowOp.Branch:
                    bool ok=Input(Last,FlowPin.Condition).Number!=0;
                    if (inspect) Detail=ok ? "真" : "假";
                    Push(ok ? FlowPin.Exec : FlowPin.Else);
                    return;
                case FlowOp.Sequence:
                    Push(FlowPin.Else);
                    break;
                case FlowOp.Delay:
                    Wait=Math.Max(0,Input(Last,FlowPin.A,new(flow.Number)).Number);
                    if (inspect) Detail=$"{Wait:G4} 秒";
                    break;
                case FlowOp.LocalSet:
                case FlowOp.Set:
                    var destination=flow.Op==FlowOp.Set ? variables : (scope.Locals??=new(StringComparer.Ordinal));
                    float before=flow.Op==FlowOp.Set ? Read(flow.Text,0) : destination.GetValueOrDefault(flow.Text);
                    float after=Input(Last,FlowPin.A,new(flow.Number)).Number;
                    destination[flow.Text]=after;
                    if (inspect) Detail=$"{flow.Text}  {before:G5} → {after:G5}";
                    break;
                case FlowOp.Call:
                    float a=Input(Last,FlowPin.A).Number, b=Input(Last,FlowPin.B).Number;
                    Push(FlowPin.Exec);
                    callers.Push(scope);
                    scope=new(Last,stack.Count,a,b);
                    stack.Push((plan.Functions[flow.Text],-1));
                    if (inspect) Detail=$"{flow.Text} ({a:G5}, {b:G5})";
                    return;
                case FlowOp.Return:
                    scope.Return=Input(Last,FlowPin.A,new(flow.Number)).Number;
                    while (stack.Count>scope.Depth) stack.Pop();
                    if (inspect) Detail=$"返回 {scope.Return:G5}";
                    return;
                case FlowOp.Log:
                    CuiGuang.Debug.Log(flow.Text);
                    if (inspect) Detail=flow.Text;
                    break;
                case FlowOp.Function:
                    if (inspect) Detail=flow.Text;
                    break;
            }
            Push(FlowPin.Exec);
        }
        catch (InvalidDataException e)
        {
            failed=true;
            stack.Clear(); Wait=0;
            Detail="已停止 · "+e.Message;
            CuiGuang.Debug.Log($"蓝图 {Owner.Name} · {Detail}");
        }
        finally
        {
            while (!failed && stack.Count==scope.Depth && callers.TryPop(out var parent))
            {
                (parent.Results??=[])[scope.Caller]=scope.Return;
                scope=parent;
            }
            if (started != 0) Play.RecordBlueprintNode(started, Owner.Name, Last);
            if (!failed && stack.Count==0 && Wait<=0) completed?.Invoke(scope.Return);
        }
    }
    bool failed;
    internal void Run()
    {
        while (Ready) Step(false);
        ScheduleWait();
    }
    internal void ScheduleWait()
    {
        if (Wait>0 && (Current>=0 || completed!=null)) Play.DelayFlow(this);
    }
    internal void CompletePendingReturn() => completed?.Invoke(scope.Return);
}

public sealed partial class PlaySession
{
    readonly Dictionary<string,FlowPlan> flowPlans=new(StringComparer.Ordinal);
    readonly ConditionalWeakTable<GameObject, Dictionary<string,float>> flowValues=new();
    readonly Queue<BlueprintExecution> delays=[];
    internal Func<BlueprintExecution,bool>? BeforeFlow;
    /// <summary>Per-session, per-actor blueprint variables. Scripts can set these before firing a function.</summary>
    public Dictionary<string,float> BlueprintVariables(GameObject owner) => flowValues.GetOrCreateValue(owner);

    FlowPlan GetFlow(VisualLogicComponent rule)
    {
        if (!flowPlans.TryGetValue(rule.GraphLayout,out var plan))
            flowPlans.Add(rule.GraphLayout,plan=new(BlueprintAsset.DecodeFlow(rule.GraphLayout)));
        return plan;
    }

    bool PauseControl(VisualLogicComponent rule) => rule.FlowRoot is int root ?
        GetFlow(rule).PauseControls.Contains(root) : rule.Action is GameAction.Pause or GameAction.Restart;

    /// <summary>Invoke a named custom event on an actor, using the normal breakpoint and delay machinery.</summary>
    public bool CallBlueprint(GameObject owner,string name) => CallBlueprint(owner,name,0,0);

    /// <summary>Returns whether the entry exists. The callback runs on the game thread when the function returns.</summary>
    public bool CallBlueprint(GameObject owner,string name,float a,float b=0,Action<float>? completed=null)
    {
        if (!float.IsFinite(a) || !float.IsFinite(b)) throw new ArgumentException("蓝图参数必须为有限数字。");
        if (!owner.ActiveInHierarchy || !Scene.Objects.Contains(owner)) return false;
        foreach (var rule in owner.Components.OfType<VisualLogicComponent>())
            if (rule.Enabled && rule.FlowRoot!=null && GetFlow(rule).Functions.TryGetValue(name,out var index))
            {
                LaunchFlow(owner,rule,index,a,b,completed);
                return true;
            }
        return false;
    }

    void LaunchFlow(GameObject owner,VisualLogicComponent rule,int index,float a=0,float b=0,Action<float>? completed=null)
    {
        var plan=GetFlow(rule);
        if ((uint)index>=plan.Graph.Nodes.Count || !(plan.Graph.Nodes[index].Source || plan.Graph.Nodes[index].Flow?.Op==FlowOp.Function))
            throw new InvalidDataException("蓝图入口无效。");
        var execution=new BlueprintExecution(this,owner,rule,plan,index,a,b,completed);
        if (BeforeFlow?.Invoke(execution)!=true) execution.Run();
    }

    internal void DelayFlow(BlueprintExecution flow)
    {
        if (delays.Count>=1024) { CuiGuang.Debug.Log("蓝图等待队列已满。"); return; }
        delays.Enqueue(flow);
    }
    void AdvanceFlows(float dt)
    {
        for (int i=delays.Count;i>0;i--)
        {
            var flow=delays.Dequeue();
            if (!flow.Rule.Enabled || !flow.Owner.ActiveInHierarchy || !flow.Owner.Components.Contains(flow.Rule) ||
                !Scene.Objects.Contains(flow.Owner)) continue;
            flow.Wait-=dt;
            if (flow.Wait>0) delays.Enqueue(flow);
            else if (flow.Current<0) flow.CompletePendingReturn();
            else if (BeforeFlow?.Invoke(flow)!=true) flow.Run();
        }
    }
    void ClearFlows()
    {
        BeforeFlow=null;
        delays.Clear();
        flowPlans.Clear();
        flowValues.Clear();
    }
}

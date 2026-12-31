using System.Text.Json;
using System.Text.Json.Serialization;

namespace CuiGuang.Core;

// Zero-valued pins deliberately preserve the original two-terminal .cgbp format.
public enum FlowPin { Exec, Else, A, B, Value, Condition, Target }
public enum FlowType { Exec, Number, Boolean, Object }
public enum FlowOp
{
    Branch, Sequence, Delay, Function, Call, Log, Set, Get, Number, Boolean, Object,
    Greater, Less, Equal, Add, Subtract, Multiply, Divide, And, Not, IsEnabled, Comment,
    ArgumentA, ArgumentB, LocalSet, LocalGet, Return
}
public sealed record FlowNode(FlowOp Op, string Text = "", float Number = 0);
public readonly record struct FlowPort(FlowPin Pin, FlowType Type, bool Out);

public sealed partial class BlueprintAsset
{
    [JsonIgnore]
    public bool UsesFlow => Nodes.Any(n => n.Flow != null) ||
        Edges.Any(e => e.Input != FlowPin.Exec || e.Output != FlowPin.Exec || !Nodes[e.Source].Source);

    public static FlowPort[] Ports(bool source, FlowOp? op, GameAction action)
    {
        FlowPort enter = new(FlowPin.Exec, FlowType.Exec, false), next = new(FlowPin.Exec, FlowType.Exec, true),
            other = new(FlowPin.Else, FlowType.Exec, true), a = new(FlowPin.A, FlowType.Number, false),
            b = new(FlowPin.B, FlowType.Number, false), value = new(FlowPin.Value, FlowType.Number, true),
            yes = new(FlowPin.Value, FlowType.Boolean, true), target = new(FlowPin.Target, FlowType.Object, false);
        return op switch
        {
            null when source => [next],
            null when action.UsesTarget() => [enter, target, next],
            null => [enter, next],
            FlowOp.Branch => [enter, new(FlowPin.Condition,FlowType.Boolean,false), next, other],
            FlowOp.Sequence => [enter, next, other],
            FlowOp.Set or FlowOp.LocalSet or FlowOp.Delay => [enter, a, next],
            FlowOp.Function => [next],
            FlowOp.Call => [enter, a, b, next, value],
            FlowOp.Return => [enter, a],
            FlowOp.Log => [enter, next],
            FlowOp.Get or FlowOp.LocalGet or FlowOp.ArgumentA or FlowOp.ArgumentB or FlowOp.Number => [value],
            FlowOp.Boolean => [yes],
            FlowOp.Object => [new(FlowPin.Value,FlowType.Object,true)],
            FlowOp.IsEnabled => [target, yes],
            FlowOp.And => [a with {Type=FlowType.Boolean}, b with {Type=FlowType.Boolean}, yes],
            FlowOp.Not => [a with {Type=FlowType.Boolean}, yes],
            FlowOp.Greater or FlowOp.Less or FlowOp.Equal => [a, b, yes],
            FlowOp.Add or FlowOp.Subtract or FlowOp.Multiply or FlowOp.Divide => [a, b, value],
            _ => []
        };
    }

    void ValidateFlow()
    {
        var functions = new Dictionary<string,int>(StringComparer.Ordinal);
        for (int i = 0; i < Nodes.Count; i++)
        {
            var n = Nodes[i];
            Require(n.Data.FlowRoot == null, "蓝图节点不能内嵌另一个编译后的流程。");
            if (n.Flow is not { } f) continue;
            Require(!n.Source && Enum.IsDefined(f.Op) && f.Text != null && float.IsFinite(f.Number), $"节点 {i + 1} 的参数无效。");
            if (f.Op is FlowOp.Function or FlowOp.Call or FlowOp.Set or FlowOp.Get or FlowOp.LocalSet or FlowOp.LocalGet)
                Require(!string.IsNullOrWhiteSpace(f.Text) && f.Text.Trim() == f.Text, $"节点 {i + 1} 需要名称，首尾不能有空格。");
            if (f.Op == FlowOp.Function) Require(functions.TryAdd(f.Text!,i), "函数重名：" + f.Text);
            if (f.Op == FlowOp.Delay) Require(f.Number >= 0, "延迟不能小于零。");
        }
        var occupied = new HashSet<(int,FlowPin)>();
        var exits = new List<int>?[Nodes.Count];
        var incoming = new int[Nodes.Count];
        void Arc(int a, int b)
        {
            (exits[a] ??= []).Add(b);
            incoming[b]++;
        }
        var ports = Nodes.Select(n => Ports(n.Source,n.Flow?.Op,n.Data.Action)).ToArray();
        foreach (var e in Edges)
        {
            Require(e != null && (uint)e.Source < Nodes.Count && (uint)e.Sink < Nodes.Count, "蓝图连线指向不存在的节点。");
            var output = ports[e!.Source].Where(p=>p.Out && p.Pin==e.Output).Select(p=>(FlowType?)p.Type).SingleOrDefault();
            Require(output.HasValue && ports[e.Sink].Any(p=>!p.Out && p.Pin==e.Input && p.Type==output),
                $"节点 {e.Source+1} 与 {e.Sink+1} 的引脚类型不兼容。");
            if (!e.Enabled) continue;
            if (output != FlowType.Exec) Require(occupied.Add((e.Sink,e.Input)), $"节点 {e.Sink+1} 的数据输入只能有一条启用的连线。");
            Arc(e.Source,e.Sink);
        }
        for (int i=0; i<Nodes.Count; i++)
            if (Nodes[i].Flow is { Op:FlowOp.Call } call)
            {
                Require(functions.TryGetValue(call.Text, out int fn), "没有对应的自定义函数：" + call.Text);
                Arc(i,fn);
            }
        // Iterative detection also catches indirect recursion through named calls.
        var ready = new Queue<int>(Enumerable.Range(0,Nodes.Count).Where(i=>incoming[i]==0));
        int visited=0;
        while (ready.TryDequeue(out int index))
        {
            visited++;
            if (exits[index] is { } targets)
                foreach (int target in targets)
                    if (--incoming[target]==0) ready.Enqueue(target);
        }
        Require(visited==Nodes.Count, "检测到循环连线或函数递归，请断开循环后重试。");
    }

    /// <summary>Extract a portable function library, including only reachable bodies and data dependencies.</summary>
    public BlueprintAsset FunctionLibrary()
    {
        Validate();
        var selected = new HashSet<int>();
        var todo = new Stack<int>(Enumerable.Range(0, Nodes.Count).Where(i => Nodes[i].Flow?.Op == FlowOp.Function));
        var bodies = Edges.Where(e => e.Output != FlowPin.Value).ToLookup(e => e.Source);
        var values = Edges.Where(e => e.Output == FlowPin.Value).ToLookup(e => e.Sink);
        while (todo.TryPop(out var i))
        {
            if (!selected.Add(i)) continue;
            foreach (var edge in bodies[i]) todo.Push(edge.Sink);
            foreach (var edge in values[i]) todo.Push(edge.Source);
        }
        var library = new BlueprintAsset();
        var indices = new Dictionary<int,int>();
        foreach (var i in selected.Order())
        {
            indices.Add(i,library.Nodes.Count);
            library.Nodes.Add(Nodes[i] with { Data = (VisualLogicComponent)Nodes[i].Data.Clone() });
        }
        foreach (var edge in Edges)
            if (indices.TryGetValue(edge.Source,out int from) && indices.TryGetValue(edge.Sink,out int to))
                library.Edges.Add(edge with { Source=from, Sink=to });
        library.Validate();
        return library;
    }

    List<VisualLogicComponent> CompileFlow()
    {
        var graph = JsonSerializer.Serialize(this);
        var result = new List<VisualLogicComponent>();
        for (int i=0; i<Nodes.Count; i++)
        {
            var n=Nodes[i];
            if (!n.Source) continue;
            var r=n.Data;
            result.Add(new VisualLogicComponent
            {
                Event=r.Event, Key=r.Key, Interval=r.Interval, Action=GameAction.None,
                FlowRoot=i, GraphLayout=graph
            });
        }
        Require(result.Count>0, "流程图需要一个入口事件。");
        return result;
    }

    public static BlueprintAsset DecodeFlow(string layout)
    {
        var graph=JsonSerializer.Deserialize<BlueprintAsset>(layout) ?? throw new InvalidDataException("流程图内容为空。");
        graph.Validate();
        return graph;
    }

    internal IEnumerable<string> FlowTargets()
    {
        var targets=Edges.Where(e=>e.Enabled && e.Input==FlowPin.Target).ToDictionary(e=>e.Sink,e=>Nodes[e.Source].Flow!.Text);
        for (int i=0;i<Nodes.Count;i++)
        {
            if (targets.TryGetValue(i,out var name)) yield return name;
            else if (Nodes[i] is { Flow:null,Source:false } node && node.Data.Action.UsesTarget())
                yield return node.Data.Target;
        }
    }

    // The same executable graph is used by the editor fixture and the starter template.
    public static BlueprintAsset KeyDoor()
    {
        static BlueprintNode Data(FlowOp op,int x,int y,string text="",float value=0) =>
            new(false,x,y,new()){Flow=new(op,text,value)};
        static BlueprintEdge Pin(int a,int b,FlowPin input) => new(a,b,true){Output=FlowPin.Value,Input=input};
        return new()
        {
            Nodes = [
                new(true,300,184,new(){Key="F"}),
                Data(FlowOp.Get,0,184,"Keys",1),
                Data(FlowOp.Number,0,366,value:0),
                Data(FlowOp.Greater,300,366),
                Data(FlowOp.Branch,600,184),
                Data(FlowOp.Number,0,0,value:1),
                Data(FlowOp.Subtract,300,0),
                Data(FlowOp.Set,900,0,"Keys"),
                new(false,1200,0,new(){Action=GameAction.ToggleObject,Target="门"}),
                Data(FlowOp.Log,900,235,"需要钥匙")
            ],
            Edges = [
                new(0,4,true), Pin(1,3,FlowPin.A), Pin(2,3,FlowPin.B), Pin(3,4,FlowPin.Condition),
                Pin(1,6,FlowPin.A), Pin(5,6,FlowPin.B), Pin(6,7,FlowPin.A), new(4,7,true),
                new(7,8,true), new(4,9,true){Output=FlowPin.Else}
            ]
        };
    }
}

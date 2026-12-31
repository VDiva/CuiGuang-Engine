using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

partial class Studio
{
    sealed partial class LogicGraph
    {
        static string TypeName(FlowType type) => type switch
        {
            FlowType.Number => "数字", FlowType.Boolean => "布尔", FlowType.Object => "对象", _ => "执行"
        };
        static string PinColor(FlowType type) => type switch
        {
            FlowType.Number => "#6DE4AD", FlowType.Boolean => "#FF6588", FlowType.Object => "#69B7FF", _ => "#E5E5E5"
        };
        static string GroupOf(FlowOp op) => op switch
        {
            FlowOp.Branch or FlowOp.Sequence or FlowOp.Delay or FlowOp.Log => "控制流",
            FlowOp.Function or FlowOp.Call or FlowOp.Return or FlowOp.ArgumentA or FlowOp.ArgumentB
                or FlowOp.LocalGet or FlowOp.LocalSet => "自定义事件与函数",
            FlowOp.Set or FlowOp.Get or FlowOp.Number or FlowOp.Boolean or FlowOp.Object => "变量与常量",
            FlowOp.Add or FlowOp.Subtract or FlowOp.Multiply or FlowOp.Divide => "数学",
            FlowOp.Comment => "整理",
            _ => "比较与逻辑"
        };
        static string TitleOf(FlowOp op) => op switch
        {
            FlowOp.Branch => "条件分支", FlowOp.Sequence => "顺序执行", FlowOp.Delay => "延迟",
            FlowOp.Function => "自定义函数入口", FlowOp.Call => "调用函数", FlowOp.Log => "输出日志",
            FlowOp.ArgumentA => "读取参数 A", FlowOp.ArgumentB => "读取参数 B", FlowOp.Return => "返回数值",
            FlowOp.LocalSet => "写入局部变量", FlowOp.LocalGet => "读取局部变量",
            FlowOp.Set => "写入变量", FlowOp.Get => "读取变量", FlowOp.Number => "数字常量",
            FlowOp.Boolean => "布尔常量", FlowOp.Object => "对象引用", FlowOp.IsEnabled => "对象已启用",
            FlowOp.Greater => "大于", FlowOp.Less => "小于", FlowOp.Equal => "等于",
            FlowOp.Add => "加法", FlowOp.Subtract => "减法", FlowOp.Multiply => "乘法", FlowOp.Divide => "除法",
            FlowOp.And => "同时满足", FlowOp.Not => "取反", FlowOp.Comment => "注释框", _ => op.ToString()
        };
        static string FlowTint(FlowOp op) => GroupOf(op) switch
        {
            "比较与逻辑" => "#FFABBE", "控制流" => "#D5C4FF", "自定义事件与函数" => "#FFE2A1",
            "整理" => "#F2D184", _ => "#93ECCF"
        };
        static string FlowHeader(FlowOp op) => GroupOf(op) switch
        {
            "比较与逻辑" => "#683447", "控制流" => "#473669", "自定义事件与函数" => "#66451D",
            "整理" => "#5F532C", _ => "#185746"
        };
        static string FlowIcon(FlowOp op) => op switch
        {
            FlowOp.Delay => "clock", FlowOp.Object => "target", FlowOp.Comment => "list",
            FlowOp.Function or FlowOp.Call => "play", _ => "tree"
        };
        static string NodeTitle(Node node) => node.Flow is {} f ? TitleOf(f.Op) :
            node.Source ? TitleOf(node.Data.Event) : TitleOf(node.Data.Action);
        static string NodeTint(Node node) => node.Flow is {} f ? FlowTint(f.Op) : node.Source ? EventTint : ActionTint;
        static string FlowHint(FlowOp op) => op switch
        {
            FlowOp.Set => "将数字写入当前对象的蓝图变量，输入连线优先于默认值。",
            FlowOp.Get => "按名称读取当前对象的蓝图变量。未写入时查找黑板，再回退到默认值。",
            FlowOp.Call => "左侧由上到下接执行、A、B，参数默认 0。右侧先连接执行，再把返回值连至后续节点。",
            FlowOp.ArgumentA or FlowOp.ArgumentB => "读取本次调用的数值参数，未连接的参数为 0。",
            FlowOp.Return => "结束当前函数，丢弃函数内未执行的分支。数值引脚可覆盖默认值。",
            FlowOp.LocalGet or FlowOp.LocalSet => "数据仅在本次事件或函数调用中有效，等待期间保留。",
            FlowOp.Function => "使用同名「调用函数」或脚本 CallBlueprint 调用。禁止递归。",
            FlowOp.Branch => "红色引脚接布尔值，真走上方出口，假走下方出口。未接线视为假。",
            FlowOp.Sequence => "先执行出口 1，再执行出口 2。同一出口的多条连线按创建顺序执行。",
            FlowOp.Delay => "使用游戏时间等待，数字引脚可覆盖秒数。试运行使用模拟时钟。",
            FlowOp.Comment => "写下设计说明，双击标题折叠。注释不会执行。",
            FlowOp.Object => "填入场景对象名或使用拾取器，留空表示自身。",
            FlowOp.IsEnabled => "蓝色引脚连接对象，红色输出该对象是否启用。找不到对象时为假。",
            FlowOp.Log => "运行到此处时向控制台输出文本。",
            _ => "从彩色引脚拖出连线，悬停查看类型。数据在使用时求值，未连接的数字默认为 0。"
        };
        FlowNode NewFlow(FlowOp op) => op switch
        {
            FlowOp.Set or FlowOp.Get => new(op,"Keys"),
            FlowOp.LocalGet or FlowOp.LocalSet => new(op,"value"),
            FlowOp.Function => new(op,"事件"+(1+nodes.Count(n=>n.Flow?.Op==op))),
            FlowOp.Call => new(op,nodes.FirstOrDefault(n=>n.Flow?.Op==FlowOp.Function)?.Flow?.Text ?? "事件1"),
            FlowOp.Delay => new(op,"",.5f), FlowOp.Boolean or FlowOp.Number => new(op,"",1),
            FlowOp.Log => new(op,"蓝图事件"), FlowOp.Comment => new(op,"说明"), _ => new(op)
        };

        static bool Match(FlowPort first, FlowPort second) => first.Out!=second.Out && first.Type==second.Type;
        void LinkPorts(Node a,FlowPort left,Node b,FlowPort right)
        {
            if (!Match(left,right)) return;
            if (left.Out) Connect(a,b,output:left.Pin,input:right.Pin);
            else Connect(b,a,output:right.Pin,input:left.Pin);
        }
        FlowPort ClosestPort(Node node,Point position) => node.Ports.Keys.Where(p=>Match(wirePort,p))
            .MinBy(p=>(node.Socket(p)-position).LengthSquared);

        void BuildPorts(Node node)
        {
            foreach (var border in node.Ports.Values) node.Root.Children.Remove(border);
            node.Ports.Clear();
            node.Root.Height=node.Collapsed ? 58 : CardHeight;
            foreach (var port in BlueprintAsset.Ports(node.Source,node.Flow?.Op,node.Data.Action))
            {
                var border = new Border
                {
                    Width=16, Height=16, VerticalAlignment=VerticalAlignment.Top, HorizontalAlignment=HorizontalAlignment.Left,
                    CornerRadius=new(port.Type==FlowType.Exec ? 4 : 8), BorderBrush=B(PinColor(port.Type)),
                    Cursor=Cursors.Cross, BorderThickness=new(3), Background=B(Dark),
                    ToolTip=$"{TypeName(port.Type)}{(port.Out ? "输出" : "输入")}   ·   {port.Pin}   ·   拖到空白处选择兼容节点"
                };
                border.MouseLeftButtonDown+=(_,e)=>
                {
                    wiring=node;
                    wirePort=port;
                    gestureOrigin=e.GetPosition(surface);
                    surface.Focus();
                    var start=node.Socket(port);
                    ghost.Data=Curve(start,start);
                    surface.CaptureMouse();
                    e.Handled=true;
                };
                node.Root.Children.Add(border);
                node.Ports.Add(port,border);
            }
            foreach(var (port,border) in node.Ports)
            {
                var at=node.LocalSocket(port);
                border.Margin=new(at.X-8,at.Y-8,0,0);
                if (edges.Any(e=>port.Out ? e.Source==node && e.Output==port : e.Sink==node && e.Input==port))
                    border.Background=border.BorderBrush;
            }
            foreach(var e in edges.Where(e=>e.Source==node || e.Sink==node)) Route(e);
        }

        void ToggleFold(Node n)
        {
            n.Collapsed=!n.Collapsed;
            BuildCard(n);
            GraphChanged();
            surface.Focus();
        }

        void BuildFlowBody(Node n,FlowNode spec)
        {
            TextBox Field(string value,Action<TextBox> write)
            {
                var field=new TextBox { Text=value, Height=26 };
                field.TextChanged+=(_,_)=>{ write(field); GraphChanged(field); };
                return field;
            }
            TextBox Name() => Field(spec.Text,e=>n.Flow=n.Flow! with {Text=e.Text});
            TextBox Number() => Field(spec.Number.ToString("G",CultureInfo.InvariantCulture),e=>
            {
                bool valid=float.TryParse(e.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out float value)
                    && float.IsFinite(value) && (spec.Op!=FlowOp.Delay || value>=0);
                e.Foreground=B(valid ? Fg : EventTint);
                if(valid) n.Flow=n.Flow! with {Number=value};
                else status.Text="数值无效，保留上一次有效值。";
            });
            void RowOf(string left, string right, string leftTint=Soft, string rightTint=Soft)
            {
                var row=Docked(Text(left,leftTint,12),Text(right,rightTint,12),new Grid());
                row.Height=44;
                n.Body.Children.Add(row.Margin(15,0));
            }
            void LabelField(string label,UIElement element)
            {
                var row=Docked(Text(label,Soft,11.5).Margin(0,0,9),null,element);
                row.Height=34;
                n.Body.Children.Add(row.Margin(15,4,15,0));
            }
            switch(spec.Op)
            {
                case FlowOp.Branch:
                    RowOf("执行","真",Fg,LiveGreen);
                    RowOf("条件","假",PinColor(FlowType.Boolean),EventTint);
                    break;
                case FlowOp.Sequence:
                    RowOf("执行","先执行  1",Fg,Fg);
                    RowOf("按次序触发","再执行  2");
                    break;
                case FlowOp.Set: case FlowOp.Get: case FlowOp.LocalSet: case FlowOp.LocalGet:
                    LabelField("变量",Name());
                    LabelField(spec.Op is FlowOp.Set or FlowOp.LocalSet ? "写入" : "默认",Number());
                    break;
                case FlowOp.Call:
                    LabelField("调用",Name());
                    RowOf("A  /  B","返回值",LiveGreen,LiveGreen);
                    break;
                case FlowOp.ArgumentA: case FlowOp.ArgumentB:
                    RowOf("当前调用",spec.Op==FlowOp.ArgumentA ? "参数 A" : "参数 B",Soft,LiveGreen);
                    break;
                case FlowOp.Return:
                    RowOf("结束函数","");
                    LabelField("返回值",Number());
                    break;
                case FlowOp.Log: case FlowOp.Function:
                    LabelField(spec.Op==FlowOp.Log ? "消息" : "名称",Name());
                    RowOf("",spec.Op==FlowOp.Function ? "入口" : "继续");
                    break;
                case FlowOp.Comment:
                    var note=Name(); note.Height=72; note.TextWrapping=TextWrapping.Wrap;
                    note.AcceptsReturn=true; note.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
                    n.Body.Children.Add(note.Margin(12,8));
                    break;
                case FlowOp.Delay:
                    RowOf("执行","继续");
                    LabelField("秒数",Number());
                    break;
                case FlowOp.Number:
                    LabelField("数值",Number());
                    RowOf("","数字",Soft,PinColor(FlowType.Number));
                    break;
                case FlowOp.Boolean:
                    var check = new CheckBox {Content="真", IsChecked=spec.Number!=0, Foreground=B(Fg)};
                    check.Click+=(_,_)=>{ n.Flow=spec with {Number=check.IsChecked==true ? 1 : 0}; GraphChanged(); };
                    LabelField("布尔",check);
                    RowOf("","布尔值",Soft,PinColor(FlowType.Boolean));
                    break;
                case FlowOp.Object:
                    var field=Name();
                    LabelField("对象",Docked(null,Tool("target","选择对象",()=>PickTarget(field),26),field));
                    RowOf("留空为自身","对象",Soft,PinColor(FlowType.Object));
                    break;
                case FlowOp.IsEnabled: case FlowOp.Not:
                    RowOf(spec.Op==FlowOp.IsEnabled ? "对象" : "输入","布尔值",Soft,PinColor(FlowType.Boolean));
                    break;
                default:
                    string op=spec.Op switch
                    {
                        FlowOp.And=>"且", FlowOp.Less=>"<", FlowOp.Greater=>">", FlowOp.Equal=>"=",
                        FlowOp.Add=>"+", FlowOp.Subtract=>"−", FlowOp.Multiply=>"×", _=>"÷"
                    };
                    var result=n.Ports.Keys.Single(p=>p.Out);
                    RowOf("A",$"A  {op}  B",Fg,PinColor(result.Type));
                    RowOf("B",TypeName(result.Type),Fg);
                    break;
            }
        }

        void AppendGraph(BlueprintAsset asset,double y)
        {
            int offset=nodes.Count;
            foreach (var n in asset.Nodes) Add(n.Source,new Point(n.X,n.Y+y),n.Data,false,n.Flow,n.Collapsed);
            foreach (var e in asset.Edges) Connect(nodes[offset+e.Source],nodes[offset+e.Sink],e.Enabled,true,e.Output,e.Input);
        }

        void ImportFunctions()
        {
            var dialog=new Microsoft.Win32.OpenFileDialog { Title="导入蓝图函数",Filter="事件蓝图|*.cgbp" };
            if (dialog.ShowDialog()!=true) return;
            try
            {
                var library=((BlueprintAsset)LogicAsset.Load(dialog.FileName)).FunctionLibrary();
                if (library.Nodes.Count==0) { status.Text="所选蓝图没有自定义函数。"; return; }
                var names=nodes.Where(n=>n.Flow?.Op==FlowOp.Function).Select(n=>n.Flow!.Text).ToHashSet();
                foreach(var node in library.Nodes)
                    if(node.Flow is { Op: FlowOp.Function } f && !names.Add(f.Text))
                    { status.Text="函数重名，未导入  ·  "+f.Text; return; }
                StopDebug();
                int first=nodes.Count;
                AppendGraph(library,(first==0 ? 0 : nodes.Max(n=>n.Position.Y+n.Root.Height)+82)-library.Nodes.Min(n=>n.Y));
                HighlightSelection(nodes[first],null);
                GraphChanged();
                Fit();
                status.Text=$"已复制 {library.Nodes.Count(n=>n.Flow?.Op==FlowOp.Function)} 个函数，源文件的后续修改不会自动同步。";
            }
            catch (Exception e) { status.Text=e.GetBaseException().Message; }
        }

        void InsertDoorExample()
        {
            StopDebug();
            int first=nodes.Count;
            AppendGraph(BlueprintAsset.KeyDoor(),first==0 ? 0 : nodes.Max(n=>n.Position.Y+n.Root.Height)+82);
            HighlightSelection(nodes[first],null);
            GraphChanged();
            Fit();
            status.Text="钥匙示例已插入   ·   将「门」设为目标场景对象   ·   选中新事件按 F5 试运行";
            surface.Focus();
        }

        void ArrangeByDependencies()
        {
            var column=nodes.ToDictionary(n=>n,n=>0);
            var incoming=nodes.ToDictionary(n=>n,n=>0);
            var outgoing=edges.Where(e=>e.Enabled).ToLookup(e=>e.Source,e=>e.Sink);
            foreach(var e in edges.Where(e=>e.Enabled)) incoming[e.Sink]++;
            var ready=new Queue<Node>(nodes.Where(n=>incoming[n]==0));
            while(ready.TryDequeue(out var node))
                foreach(var to in outgoing[node])
                {
                    column[to]=Math.Max(column[to],column[node]+1);
                    if (--incoming[to]==0) ready.Enqueue(to);
                }
            foreach (var group in nodes.GroupBy(n=>column[n]))
            {
                double y=0;
                foreach (var n in group.OrderByDescending(n=>n.Source || n.Flow?.Op==FlowOp.Function))
                {
                    Place(n,new Point(group.Key*(CardWidth+94),y));
                    y+=n.Root.Height+48;
                }
            }
        }

        static void CheckFlowCards()
        {
            var scene=World.Create(false);
            var door=World.Primitive("立方体"); door.Name="门"; scene.Objects.Add(door);
            var owner=World.Primitive("球体"); scene.Objects.Add(owner);
            var sample=BlueprintAsset.KeyDoor();
            var graph=new LogicGraph(owner,scene,sample);
            using var page=graph.Page();
            try
            {
                if (graph.edges.Count!=sample.Edges.Count || graph.nodes[4].Ports.Count!=4)
                    throw new InvalidOperationException("分支引脚或连线未完整载入。");
                graph.ToggleFold(graph.nodes[4]);
                if (!page.Dirty() || !graph.Capture().Nodes[4].Collapsed) throw new InvalidOperationException("折叠节点未记入历史。");
                page.Undo!();
                if (page.Dirty() || graph.nodes[4].Collapsed) throw new InvalidOperationException("撤销折叠失败。");
                graph.ArrangeNodes();
                graph.HighlightSelection(graph.nodes[0],null);
                if (PlaySession.Current==null)
                {
                    graph.nodes[4].Breakpoint=true;
                    graph.AdvanceDebug(false);
                    graph.AdvanceDebug(false);
                    if (graph.pausedAt!=graph.nodes[4]) throw new InvalidOperationException("试运行未在分支停止。");
                    graph.AdvanceDebug(true); graph.AdvanceDebug(true); graph.AdvanceDebug(true);
                    if (graph.sandbox!.Find("门")!.Enabled || !door.Enabled || graph.sandbox.BlueprintVariables(graph.actor!)["Keys"]!=0)
                        throw new InvalidOperationException("开门示例试运行没有隔离场景或未正确扣除钥匙。");
                    graph.AdvanceDebug(true); graph.AdvanceDebug(true); graph.AdvanceDebug(true);
                    if (graph.liveNode!=graph.nodes[9] || graph.sandbox.Find("门")!.Enabled)
                        throw new InvalidOperationException("无钥匙时未按假出口执行。");
                }
                graph.StopDebug();
                SceneAssetApplication.ApplyRules(owner,graph.Capture().Compile());
                var inline=new LogicGraph(owner,scene);
                using var inlinePage=inline.Page();
                if (inline.nodes.Count!=10 || inline.edges.Count!=10 || inline.edges[9].Output.Pin!=FlowPin.Else ||
                    inline.edges[3].Input.Type!=FlowType.Boolean || inline.edges[8].Source!=inline.nodes[7])
                    throw new InvalidOperationException("场景中的带类型引脚图未能还原。");
                inline.InsertDoorExample();
                inlinePage.Undo!();
                if(inline.nodes.Count!=10) throw new InvalidOperationException("模板插入未作为一次撤销。");
                foreach (var op in Enum.GetValues<FlowOp>())
                    inline.Add(false,new Point(100,100),new(){Action=GameAction.None},false,inline.NewFlow(op));
            }
            finally { graph.StopDebug(); graph.StopGesture(); }
        }
    }
}

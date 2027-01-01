using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class GraphPanel
{
    enum Port { A, B, Mask, BaseColor, Metallic, Roughness, Emission, EmissionMap, Normal, Occlusion, Alpha, Vertex }
    static readonly Port[] Channels = [Port.BaseColor, Port.Metallic, Port.Roughness, Port.Emission,
        Port.EmissionMap, Port.Normal, Port.Occlusion, Port.Alpha, Port.Vertex];
    static readonly Port[] NodeInputs = [Port.A, Port.B, Port.Mask];
    static ReadOnlySpan<Port> Ports(SurfaceNode node) => NodeInputs.AsSpan(0, node.Kind.InputCount());
    static string PortLabel(Port port) => port switch
    {
        Port.BaseColor => "底色", Port.Metallic => "金属度", Port.Roughness => "粗糙度",
        Port.Emission => "发光强度", Port.EmissionMap => "发光颜色", Port.Normal => "法线",
        Port.Occlusion => "环境遮蔽", Port.Alpha => "不透明度", Port.Vertex => "顶点偏移",
        Port.Mask => "遮罩", _ => port.ToString()
    };
    static double PortY(Port port) => port switch
    {
        Port.A => PortA, Port.B => 78, Port.Mask => 106,
        Port.BaseColor => 56, Port.Metallic => 91, Port.Roughness => 124,
        Port.Emission => 157, Port.EmissionMap => 190, Port.Normal => 223,
        Port.Occlusion => 256, Port.Alpha => 289, Port.Vertex => 322, _ => throw new ArgumentOutOfRangeException(nameof(port))
    };

    int SourceOf(SurfaceNode? node, Port port) => port switch
    {
        Port.A => node!.A, Port.B => node!.B, Port.Mask => node!.Mask, Port.BaseColor => graph.Output,
        Port.Metallic => graph.MetallicInput, Port.Roughness => graph.RoughnessInput,
        Port.Emission => graph.EmissionInput, Port.EmissionMap => graph.EmissionMapInput,
        Port.Normal => graph.NormalInput, Port.Occlusion => graph.OcclusionInput, Port.Alpha => graph.AlphaInput,
        Port.Vertex => graph.VertexInput,
        _ => throw new ArgumentOutOfRangeException(nameof(port))
    };

    void SetSource(SurfaceNode? node, Port port, int id)
    {
        switch (port)
        {
            case Port.A: node!.A = id; break;
            case Port.B: node!.B = id; break;
            case Port.Mask: node!.Mask = id; break;
            case Port.BaseColor: graph.Output = id; break;
            case Port.Metallic: graph.MetallicInput = id; break;
            case Port.Roughness: graph.RoughnessInput = id; break;
            case Port.Emission: graph.EmissionInput = id; break;
            case Port.EmissionMap:
                if (id != 0 && graph.EmissionInput == 0 && graph.Emission == 0) graph.Emission = 1;
                graph.EmissionMapInput = id;
                break;
            case Port.Normal: graph.NormalInput = id; break;
            case Port.Occlusion: graph.OcclusionInput = id; break;
            case Port.Alpha: graph.AlphaInput = id; break;
            case Port.Vertex: graph.VertexInput = id; break;
        }
        linking = 0;
        Update();
    }

    void Connect(SurfaceNode sourceNode, Port port)
    {
        linking = sourceNode.Id;
        Input(null, port);
    }

    void Input(SurfaceNode? destination, Port port)
    {
        viewport.Focus();
        int current = SourceOf(destination, port);
        if (linking == 0)
        {
            if (current != 0 && Keyboard.Modifiers.HasFlag(ModifierKeys.Alt))
            {
                SetSource(destination, port, 0);
                return;
            }
            selected = graph.Nodes.Find(n => n.Id == current) ?? destination;
            details.ScrollToTop();
            Rebuild();
            if (current == 0) Status("从节点的输出端口拖到此处，或先点击输出再点击输入。");
            return;
        }

        if (ConnectionError(linking, destination, port) is { } reason)
        {
            linking = 0;
            Rebuild();
            Error(reason);
            return;
        }
        selected = destination ?? graph.Nodes.Find(n => n.Id == linking);
        SetSource(destination, port, linking);
    }

    // Use the same test for hover, forward drag and reverse drag.
    string? ConnectionError(int id, SurfaceNode? destination, Port port)
    {
        if (destination != null)
        {
            var seen = new HashSet<int>();
            bool ReachesTarget(int id)
            {
                if (id == destination.Id) return true;
                if (!seen.Add(id) || graph.Nodes.Find(n => n.Id == id) is not { } n) return false;
                foreach (var input in Ports(n))
                    if (ReachesTarget(SourceOf(n, input))) return true;
                return false;
            }
            if (ReachesTarget(id)) return "连接会形成循环，请选择其他输入。";
        }
        if (port == Port.Emission && !graph.CanDriveEmission(id))
            return "请连接常量或实时运算。静态图案可接到「发光颜色」。";
        return null;
    }

    void OpenInputPicker(SurfaceNode? targetNode, Port port, Point point)
    {
        int original = SourceOf(targetNode, port);
        var owner = graph;
        var choices = Enum.GetValues<SurfaceNodeKind>()
            .Where(k => (original == 0 ? k.InputCount() == 0 : k.InputCount() > 0) &&
                (port != Port.Emission || !k.IsPattern() && k != SurfaceNodeKind.Texture))
            .Select(kind => new NodePicker.Item(Info(kind).Group, Info(kind).Name, kind.ToString(), () => NodeIcon(kind), () =>
            {
                viewport.Focus();
                if (owner == graph && SourceOf(targetNode, port) == original)
                    InsertAtInput(targetNode, port, point, kind);
            }));
        NodePicker.Open(viewport, choices, original == 0 ? $"为 {PortLabel(port)} 创建输入" : $"在 #{original} 和 {PortLabel(port)} 间插入");
    }

    void InsertAtInput(SurfaceNode? targetNode, Port port, Point point, SurfaceNodeKind kind)
    {
        if (graph.Nodes.Count >= 64) { Error("每个材质槽最多 64 个节点。"); return; }
        int original = SourceOf(targetNode, port);
        var position = new Vector2((float)point.X - CardWidth / 2, (float)point.Y - CardHeight / 2);
        bool Overlaps(float x, float y, float width, float height) => position.X < x + width + 6 &&
            position.X + CardWidth + 6 > x && position.Y < y + height + 6 && position.Y + CardHeight + 6 > y;
        for (int i = 0; i < 65 && (Overlaps(EndX, EndY, OutputWidth, OutputHeight) ||
            graph.Nodes.Any(n => Overlaps(n.Position.X, n.Position.Y, CardWidth, CardHeight))); ++i)
            position.Y += CardHeight + 18;
        var node = new SurfaceNode
        {
            Id = Enumerable.Range(1, 65).First(i => graph.Nodes.All(n => n.Id != i)),
            Kind = kind,
            Collapsed = kind == SurfaceNodeKind.Reroute,
            Position = Vector2.Clamp(position, new(-10000), new(10000)),
            Value = kind.ValueRange()?.Default ?? .5f,
            Frequency = kind == SurfaceNodeKind.Radial ? 1 : 6,
            A = original, B = kind.InputCount() > 1 ? original : 0
        };
        graph.Nodes.Add(node);
        if (ConnectionError(node.Id, targetNode, port) is { } reason)
        {
            graph.Nodes.Remove(node);
            Error(reason);
            return;
        }
        selected = node;
        SetSource(targetNode, port, node.Id);
        if (position.Y * zoom + offsetY + CardHeight * zoom > viewport.ActualHeight) FitGraph();
    }

    FrameworkElement LiveNumber(float value,Action<float> set,float min,float max,bool whole=false,bool uniform=false, SurfaceControl? control = null)
    {
        if (control != null) { min = control.Min; max = control.Max; }
        float Normalize(float n)=>control?.Snap(n) ?? (whole?MathF.Round(n):n);
        var box=Number(value,n=>{set(Normalize(n));Update();},min,max);
        box.Width=54;
        var slider=new Slider { Minimum=min, Maximum=max, Value=value, IsMoveToPointEnabled=true,
            TickFrequency=whole ? 1 : control is { Step: > 0 } ? control.Step : .01, IsSnapToTickEnabled=control == null || control.Step > 0, VerticalAlignment=VerticalAlignment.Center,
            ToolTip="拖动实时预览，松开后可撤销整次修改", Margin=new Thickness(0,0,4,0) };
        var currentSlot=slot;
        bool pending=false;
        long nextRender=0;
        void RenderValue(bool dragging)
        {
            // Runtime uniforms do not change a single texel, including on a 2K graph.
            if (uniform)
            {
                if (solo == null && graphError == null) preview.Animate(graph.Animation);
                nextRender=Environment.TickCount64+40;
                return;
            }
            BuildThumbnails();
            RefreshPreview(source.Slots.GetValueOrDefault(slot), dragging);
            PaintGraph();
            nextRender=Environment.TickCount64+40;
        }
        void Finish()
        {
            if(!pending || slot!=currentSlot) return;
            pending=false;
            Checkpoint();
            RenderValue(false);
        }
        slider.ValueChanged+=(_,_)=>{
            if(slot!=currentSlot) return;
            float n=Normalize((float)slider.Value);
            set(n);
            box.Text=F(n);
            changed.Add(slot);
            pending=true;
            if(!slider.IsMouseCaptureWithin && Mouse.LeftButton!=MouseButtonState.Pressed) Finish();
            else if(Environment.TickCount64>=nextRender) RenderValue(true);
        };
        slider.AddHandler(Mouse.LostMouseCaptureEvent,new MouseEventHandler((_,_)=>Finish()),true);
        slider.AddHandler(Mouse.MouseUpEvent,new MouseButtonEventHandler((_,_)=>Finish()),true);
        slider.LostKeyboardFocus+=(_,_)=>Finish();
        return Docked(null,box,slider);
    }

    void SurfaceField(StackPanel group, Port port, float value, Action<float> set)
    {
        string label = PortLabel(port);
        int id = SourceOf(null, port);
        if (graph.Nodes.Find(n => n.Id == id) is not { } node)
        {
            Property(group, label, LiveNumber(value,set,0,port == Port.Emission ? 16 : 1));
            return;
        }
        var linked = Btn(Text($"{Info(node.Kind).Name}  #{id}", Pin, 12), "选中输入节点", () => Input(null, port));
        linked.Background = B("#1B3433");
        Property(group, label, linked, Tool("close", $"断开{label}并恢复原值", () => SetSource(null, port, 0), 25));
    }

    SurfaceNode? solo;
    readonly Button stopSolo = new() { Visibility = Visibility.Collapsed, Height = 24, Background = B(Active) };
    void ToggleSolo(SurfaceNode? node)
    {
        solo = node == solo ? null : node;
        Rebuild(refreshSurface: true);
    }

    SurfaceGraph IsolatedGraph()
    {
        var copy = graph.Copy();
        copy.MetallicInput = copy.RoughnessInput = copy.EmissionInput = 0;
        copy.EmissionMapInput = copy.NormalInput = copy.AlphaInput = copy.OcclusionInput = copy.VertexInput = 0;
        return copy;
    }

    int? errorNode;
    void CompileError(InvalidDataException e)
    {
        graphError=e.Message;
        errorNode=e.Data["SurfaceNode"] as int? ?? 0;
    }

    void LocateError()
    {
        if (errorNode==null) return;
        selected=graph.Nodes.FirstOrDefault(n=>n.Id==errorNode);
        linking=0;
        manualView=true;
        Rebuild();
        double x=selected==null ? EndX+OutputWidth/2 : selected.Position.X+CardWidth/2;
        double y=selected==null ? EndY+OutputHeight/2 : selected.Position.Y+NodeHeight(selected)/2;
        var scale=Math.Clamp(zoom,.72,1.25);
        SetView(scale, viewport.ActualWidth/2-x*scale,viewport.ActualHeight/2-y*scale);
        details.ScrollToTop();
    }

    void RefreshPreview(MaterialSlot? prior, bool dragging = false)
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        graphError = null;
        errorNode = null;
        stopSolo.Visibility = solo == null ? Visibility.Collapsed : Visibility.Visible;
        try
        {
            MaterialSlot? surface;
            if (solo != null)
            {
                stopSolo.Content = Row(Icon("eye", Fg, 14), Text($"预览  {Info(solo.Kind).Name}  #{solo.Id}", Fg, 12).Margin(7),
                    Icon("close", Fg, 13));
                var copy = IsolatedGraph();
                copy.Output = solo.Id;
                surface = new MaterialSlot { Albedo = copy.Bake(dragging ? Math.Min(128, copy.BakeSize) : copy.BakeSize),
                    Tint = Vector4.One, Metallic = 0, Roughness = .6f };
                if (copy.UsesShader) surface.Shader = copy.CompileShader();
                // A node can be previewed while another branch of the graph is unfinished.
                try { graph.Validate(); }
                catch (InvalidDataException ex) { CompileError(ex); }
            }
            else
            {
                surface = changed.Contains(slot) || prior == null && source.Graphs.ContainsKey(slot)
                    ? BuildSlot(slot, dragging) : prior;
                if (surface == null && !graph.TintOutput) surface = graph.BuildSlot(null);
            }
            profileSurface = surface;
            preview.Show(source, surface);
            preview.Visibility = Visibility.Visible;
            previewMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            UpdateProfile();
        }
        catch (InvalidDataException e)
        {
            CompileError(e);
            profileSurface = null;
            preview.Visibility = Visibility.Hidden;
        }
    }

    void ClickOutput(Port port) => inputs.Single(pair => pair.Value.port == port).Key
        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    void ExerciseChannels()
    {
        var noise = selected!;
        var original = Snapshot();
        ToggleSolo(noise);
        if (stopSolo.Visibility != Visibility.Visible || Snapshot() != original)
            throw new InvalidOperationException("预览单个节点不应修改文档。");
        ToggleSolo(null);
        linking = noise.Id;
        ClickOutput(Port.Roughness);
        if (graph.RoughnessInput != noise.Id || BuildSlot(slot).Orm?.Valid != true)
            throw new InvalidOperationException("未将粗糙度图案烘焙到 ORM。");
        Add(SurfaceNodeKind.Scalar);
        var scalar = selected!;
        linking = scalar.Id;
        ClickOutput(Port.Emission);
        linking = noise.Id;
        ClickOutput(Port.Emission);
        if (graph.EmissionInput != scalar.Id || BuildSlot(slot).Emission != scalar.Value || linking != 0)
            throw new InvalidOperationException("无效连接破坏了原来的自发光强度。");
        SetSource(null, Port.Roughness, 0);
        if (graph.RoughnessInput != 0 || BuildSlot(slot).Roughness != graph.Roughness)
            throw new InvalidOperationException("断线后未恢复表面参数。");
        Connect(noise, Port.Metallic);
        ArrangeNodes();
        graph.Validate();
    }
}

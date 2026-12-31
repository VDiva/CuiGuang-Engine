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
    enum Port { A, B, Mask, BaseColor, Metallic, Roughness, Emission }
    static readonly Port[] Channels = [Port.BaseColor, Port.Metallic, Port.Roughness, Port.Emission];
    static readonly Port[] NodeInputs = [Port.A, Port.B, Port.Mask];
    static ReadOnlySpan<Port> Ports(SurfaceNode node) => NodeInputs.AsSpan(0, node.Kind.InputCount());
    static string PortLabel(Port port) => port switch
    {
        Port.BaseColor => "底色", Port.Metallic => "金属度", Port.Roughness => "粗糙度",
        Port.Emission => "自发光", Port.Mask => "遮罩", _ => port.ToString()
    };
    static double PortY(Port port) => port switch
    {
        Port.A => PortA, Port.B => 78, Port.Mask => 106,
        Port.BaseColor => 56, Port.Metallic => 91, Port.Roughness => 124,
        Port.Emission => 157, _ => throw new ArgumentOutOfRangeException(nameof(port))
    };

    int SourceOf(SurfaceNode? node, Port port) => port switch
    {
        Port.A => node!.A, Port.B => node!.B, Port.Mask => node!.Mask, Port.BaseColor => graph.Output,
        Port.Metallic => graph.MetallicInput, Port.Roughness => graph.RoughnessInput,
        Port.Emission => graph.EmissionInput, _ => throw new ArgumentOutOfRangeException(nameof(port))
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

        // Reject a bad replacement before it can displace a valid wire or enter history.
        string? reason = null;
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
            if (ReachesTarget(linking)) reason = "连接会形成循环，请选择其他输入。";
        }
        if (port == Port.Emission && !graph.CanDriveEmission(linking))
            reason = "自发光需要固定强度。请连接标量、颜色或不含图案的运算节点。";
        if (reason != null)
        {
            linking = 0;
            Rebuild();
            Error(reason);
            return;
        }
        selected = destination ?? graph.Nodes.Find(n => n.Id == linking);
        SetSource(destination, port, linking);
    }

    FrameworkElement LiveNumber(float value,Action<float> set,float min,float max,bool whole=false)
    {
        float Normalize(float n)=>whole?MathF.Round(n):n;
        var box=Number(value,n=>{set(Normalize(n));Update();},min,max);
        box.Width=54;
        var slider=new Slider { Minimum=min, Maximum=max, Value=value, IsMoveToPointEnabled=true,
            TickFrequency=whole ? 1 : .01, IsSnapToTickEnabled=true, VerticalAlignment=VerticalAlignment.Center,
            ToolTip="拖动实时预览，松开后可撤销整次修改", Margin=new Thickness(0,0,4,0) };
        var currentSlot=slot;
        bool pending=false;
        long nextRender=0;
        void RenderValue()
        {
            BuildThumbnails();
            RefreshPreview(source.Slots.GetValueOrDefault(slot));
            PaintGraph();
            nextRender=Environment.TickCount64+40;
        }
        void Finish()
        {
            if(!pending || slot!=currentSlot) return;
            pending=false;
            Checkpoint();
            RenderValue();
        }
        slider.ValueChanged+=(_,_)=>{
            if(slot!=currentSlot) return;
            float n=Normalize((float)slider.Value);
            set(n);
            box.Text=F(n);
            changed.Add(slot);
            pending=true;
            if(!slider.IsMouseCaptureWithin && Mouse.LeftButton!=MouseButtonState.Pressed) Finish();
            else if(Environment.TickCount64>=nextRender) RenderValue();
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
        double y=selected==null ? EndY+OutputHeight/2 : selected.Position.Y+CardHeight/2;
        var scale=Math.Clamp(zoom,.72,1.25);
        SetView(scale, viewport.ActualWidth/2-x*scale,viewport.ActualHeight/2-y*scale);
        details.ScrollToTop();
    }

    void RefreshPreview(MaterialSlot? prior)
    {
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
                surface = new MaterialSlot { Albedo = copy.Bake(), Tint = Vector4.One, Metallic = 0, Roughness = .6f };
                // A node can be previewed while another branch of the graph is unfinished.
                try { graph.Validate(); }
                catch (InvalidDataException ex) { CompileError(ex); }
            }
            else
            {
                surface = changed.Contains(slot) || prior == null && source.Graphs.ContainsKey(slot)
                    ? BuildSlot(slot) : prior;
                if (surface == null && !graph.TintOutput) surface = graph.BuildSlot(null);
            }
            preview.Show(source, surface);
            preview.Visibility = Visibility.Visible;
        }
        catch (InvalidDataException e)
        {
            CompileError(e);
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

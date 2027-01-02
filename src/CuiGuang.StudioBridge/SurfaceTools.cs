using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CuiGuang.Core;
using CuiGuang.Rendering;
using V2=System.Numerics.Vector2;

namespace CuiGuang.StudioBridge;

internal sealed partial class StudioDocument
{
    internal string BakeObstacle()
    {
        var target=Object;
        var old=target.Get<MeshDistanceFieldComponent>();
        var next=(MeshDistanceFieldComponent?)old?.Clone()??new MeshDistanceFieldComponent();
        next.Bake(target);
        var before=Capture(true);
        if(old==null)target.Add(next);else target.Components[target.Components.IndexOf(old)]=next;
        Commit(before);
        return $"{target.Name} · 距离场 {next.Side}³ · {next.Cells.Length:N0} 字节";
    }

    internal void ApplyWeights(ClothComponent cloth,ClothComponent edited)
    {
        if(!Object.Components.Contains(cloth))throw new InvalidOperationException("布料选择已变更。");
        var before=Capture(true);
        cloth.Weights=edited.Weights?.Copy();
        cloth.WarpBend=edited.WarpBend;cloth.WeftBend=edited.WeftBend;cloth.DiagonalBend=edited.DiagonalBend;
        cloth.ResetRuntimeState();Commit(before);
    }
}

internal sealed partial class SettingsHost
{
    internal string EditSurface(JsonElement data,string tool,StudioDocument doc,Renderer renderer)
    {
        if(tool=="distance")return doc.BakeObstacle();
        if(tool=="maps"){
            var rows=renderer.GetTextureResidency();
            string status=$"第 {renderer.TextureFrame} 帧    ·    贴图 {rows.Length}    ·    本帧上传 {renderer.FrameMapBytes:N0} 字节    ·    估计驻留 {rows.Sum(x=>x.Bytes)/1048576.0:F2} MiB";
            return Modal(data,()=>{
                var panel=new DockPanel{Margin=new Thickness(16)};
                var title=new TextBlock{Text=status,Margin=new Thickness(0,0,0,16),FontSize=14};
                DockPanel.SetDock(title,Dock.Top);panel.Children.Add(title);
                var table=new DataGrid{ItemsSource=rows.Select(x=>new {
                    物体=x.ObjectName,贴图=x.Name,源尺寸=x.Size,请求层=x.Wanted,驻留层=x.Resident,
                    驻留KiB=Math.Round(x.Bytes/1024.0,1),上传KiB=Math.Round(x.Uploaded/1024.0,1),
                    最近帧=x.LastFrame,状态=x.Status
                }).ToArray(),AutoGenerateColumns=true,IsReadOnly=true,RowHeight=27,HeadersVisibility=DataGridHeadersVisibility.Column,
                  GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=Brushes.Gainsboro,
                  AlternatingRowBackground=Brushes.WhiteSmoke,CanUserAddRows=false};
                panel.Children.Add(table);
                var win=Prepare(new Window{Title="贴图驻留与上传  /  当前视图快照",Width=1080,Height=620,
                    WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=panel});
                win.ShowDialog();
                return status;
            });
        }
        if(tool!="fabric")throw new InvalidOperationException("未知的表面工具。");
        var fabric=doc.Object.Get<ClothComponent>()??throw new InvalidOperationException("请在层级中选择窗帘等已启用的网格布料。");
        if(fabric.Columns<2||fabric.Rows<2||(long)fabric.Columns*fabric.Rows>16384)
            throw new InvalidOperationException("需要有效的矩形布料控制网格。");
        var copy=(ClothComponent)fabric.Clone();
        if(!Modal(data,()=>Prepare(new ClothBrushWindow(copy,doc.Object.Name)).ShowDialog()==true))return "已取消布料编辑";
        doc.ApplyWeights(fabric,copy);
        return "已更新布料分区，按 Ctrl+Z 撤销，Ctrl+S 保存";
    }
}

sealed class ClothBrushWindow:Window
{
    readonly ClothComponent cloth;
    readonly Canvas grid=new(){ClipToBounds=true,Background=new SolidColorBrush(Color.FromRgb(14,22,29))};
    readonly Ellipse cursor=new(){Stroke=Brushes.White,StrokeThickness=1.2,IsHitTestVisible=false};
    readonly ComboBox channels=new(){ItemsSource=new[]{"质量倍率","阻尼倍率","受风倍率","弯曲倍率","最大活动距离（米）"},SelectedIndex=0,Height=30};
    readonly Slider radius=new(){Minimum=.025,Maximum=.48,Value=.13};
    readonly Slider value=new(){Minimum=.25,Maximum=4,Value=1.8};
    readonly Slider strength=new(){Minimum=.05,Maximum=1,Value=1};
    readonly Stack<ClothWeights> undo=[];
    readonly TextBlock status=new(){Foreground=Brushes.LightSteelBlue};
    readonly Rectangle[] tiles;
    ClothMap Map=>(ClothMap)channels.SelectedIndex;
    V2? last;
    public ClothBrushWindow(ClothComponent copy,string name)
    {
        cloth=copy;Title="布料权重笔刷  /  "+name; Width=906;Height=656;MinWidth=700;MinHeight=570;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Background=new SolidColorBrush(Color.FromRgb(28,36,45));Foreground=Brushes.WhiteSmoke;
        var page=new DockPanel{Margin=new Thickness(23)};
        Content=page;
        var head=new TextBlock{Text=$"{name}    /    {copy.Columns} × {copy.Rows} 控制点",FontSize=20,Margin=new Thickness(0,0,0,17)};
        DockPanel.SetDock(head,Dock.Top);page.Children.Add(head);
        var tools=new StackPanel{Width=236,Margin=new Thickness(24,0,0,0)};
        var bar=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,0,0)};
        DockPanel.SetDock(bar,Dock.Bottom);page.Children.Add(bar);
        DockPanel.SetDock(tools,Dock.Right);page.Children.Add(tools);
        page.Children.Add(grid);
        tools.Children.Add(channels);
        void AddSlider(string caption,Slider slider){
            var label=new TextBlock{Margin=new Thickness(0,10,0,4)};
            void Show()=>label.Text=$"{caption}    {slider.Value:F2}";
            slider.ValueChanged+=(_,_)=>Show();Show();
            tools.Children.Add(label);tools.Children.Add(slider);
        }
        AddSlider("笔刷数值",value);AddSlider("半径",radius);AddSlider("力度",strength);
        var warp=new Slider{Maximum=4,Value=copy.WarpBend};
        var weft=new Slider{Maximum=4,Value=copy.WeftBend};
        var bias=new Slider{Maximum=4,Value=copy.DiagonalBend};
        AddSlider("经向弯曲",warp);AddSlider("纬向弯曲",weft);AddSlider("斜向弯曲",bias);
        tools.Children.Add(new TextBlock{Text="上边对应挂点。左键拖动绘制，右键恢复默认。蓝色较低，金色较高。活动距离的灰色表示不限制移动。",TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,14,0,10),Foreground=Brushes.LightSteelBlue});
        tools.Children.Add(status);
        void ButtonFor(string label,Action action){
            var b=new Button{Content=label,Padding=new Thickness(16,6,16,6),Margin=new Thickness(6,0,0,0)};
            b.Click+=(_,_)=>action();bar.Children.Add(b);
        }
        ButtonFor("撤销笔画",()=>{if(undo.TryPop(out var prior)){copy.Weights=prior;Draw();}});
        ButtonFor("重置此层",()=>{Remember();copy.Weights!.Replace(Map,[]);Draw();});
        ButtonFor("取消",()=>DialogResult=false);
        ButtonFor("应用",()=>{copy.WarpBend=(float)warp.Value;copy.WeftBend=(float)weft.Value;copy.DiagonalBend=(float)bias.Value;DialogResult=true;});
        tiles=new Rectangle[copy.Columns*copy.Rows];
        for(int i=0;i<tiles.Length;i++){tiles[i]=new(){RadiusX=1,RadiusY=1,IsHitTestVisible=false};grid.Children.Add(tiles[i]);}
        grid.Children.Add(cursor);
        channels.SelectionChanged+=(_,_)=>{value.Minimum=Map==ClothMap.Mass?.25:0;value.Maximum=Map==ClothMap.Distance?10:4;value.Value=Map==ClothMap.Distance?.45:1;Draw();};
        grid.SizeChanged+=(_,_)=>Draw();
        grid.MouseDown+=(_,e)=>{if(e.ChangedButton is MouseButton.Left or MouseButton.Right){Remember();grid.CaptureMouse();Move(e);}};
        grid.MouseMove+=(_,e)=>Move(e);
        grid.MouseUp+=(_,_)=>grid.ReleaseMouseCapture();
        grid.LostMouseCapture+=(_,_)=>last=null;
        grid.MouseLeave+=(_,_)=>cursor.Visibility=Visibility.Hidden;
        Draw();
    }

    void Remember(){cloth.Weights??=new();if(undo.Count>=100)undo.Clear();undo.Push(cloth.Weights.Copy());}
    void Move(MouseEventArgs e)
    {
        var p=e.GetPosition(grid);double w=grid.ActualWidth,h=grid.ActualHeight;
        if(w<=0||h<=0)return;
        cursor.Visibility=Visibility.Visible;
        cursor.Width=w*2*radius.Value;cursor.Height=h*2*radius.Value;
        Canvas.SetLeft(cursor,p.X-cursor.Width/2);Canvas.SetTop(cursor,p.Y-cursor.Height/2);
        var q=new V2((float)((p.X/w*cloth.Columns-.5)/(cloth.Columns-1)),(float)((p.Y/h*cloth.Rows-.5)/(cloth.Rows-1)));
        if(grid.IsMouseCaptured){
            var start=last??q;
            int count=Math.Clamp((int)Math.Ceiling(V2.Distance(q,start)*3/radius.Value),1,100);
            float k=e.RightButton==MouseButtonState.Pressed?ClothWeights.Default(Map):(float)value.Value;
            var stroke=new V2[count];
            for(int i=0;i<count;i++)stroke[i]=V2.Lerp(start,q,(i+1f)/count);
            cloth.Paint(Map,stroke,(float)radius.Value,k,(float)strength.Value);
            last=q;Draw();
        }
        int x=Math.Clamp((int)(p.X/w*cloth.Columns),0,cloth.Columns-1),y=Math.Clamp((int)(p.Y/h*cloth.Rows),0,cloth.Rows-1);
        float v=cloth.Weights?.Sample(Map,x+y*cloth.Columns)??ClothWeights.Default(Map);
        status.Text=$"第 {y+1} 行，第 {x+1} 列    "+(v<0?"自由":v.ToString("F2"));
    }
    void Draw()
    {
        double w=grid.ActualWidth/cloth.Columns,h=grid.ActualHeight/cloth.Rows;
        for(int i=0;i<tiles.Length;i++){
            var t=tiles[i];float v=cloth.Weights?.Sample(Map,i)??ClothWeights.Default(Map);
            double k=Math.Clamp(v/4,0,1);
            t.Fill=v<0?Brushes.SlateGray:new SolidColorBrush(Color.FromRgb((byte)(29+220*k),(byte)(97+99*k),(byte)(152-77*k)));
            t.Width=Math.Max(.1,w-1);t.Height=Math.Max(.1,h-1);Canvas.SetLeft(t,i%cloth.Columns*w);Canvas.SetTop(t,i/cloth.Columns*h);
        }
    }
}

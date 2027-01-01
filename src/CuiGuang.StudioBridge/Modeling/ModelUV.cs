using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static CuiGuang.Editor.Kit;
using Point=System.Windows.Point;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    void UvPanel()
    {
        UvSetPanel();
        Section(inspector,"UV 编辑");
        const double size=224;
        var canvas=new Grid{Width=size,Height=size,ClipToBounds=true,Background=B("#15191E"),Margin=new(2)};
        int slot=view.Face<0?activeSlot:model.FaceMaterials[view.Face];
        if(model.Materials[slot].Albedo is {} albedo)
        {
            using var stream=new MemoryStream(albedo.Data);
            var img=new BitmapImage();img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;
            img.DecodePixelWidth=448;img.StreamSource=stream;img.EndInit();img.Freeze();
            canvas.Children.Add(new Image{Source=img,Opacity=.64,Stretch=Stretch.Fill});
        }
        var image=new DrawingGroup();
        var chosen=HasSelection?SelectedVertices().ToHashSet():null;
        Point At(int i)=>new(model.UV[i].X*size,model.UV[i].Y*size);
        using(var dc=image.Open())
        {
            var grid=new Pen(B("#42536370"),.6);
            for(int i=1;i<8;i++)
            {
                double x=i*size/8;
                dc.DrawLine(grid,new Point(x,0),new Point(x,size));
                dc.DrawLine(grid,new Point(0,x),new Point(size,x));
            }
            Heat(dc,At);
            foreach(bool selected in new[]{false,true})
            {
                var geometry=new StreamGeometry();
                using(var g=geometry.Open())
                for(int i=0;i<model.Indices.Count;i+=3)
                {
                    if(view.Hidden.Contains(i/3))continue;
                    int a=model.Indices[i],b=model.Indices[i+1],c=model.Indices[i+2];
                    if(selected!=(chosen!=null && chosen.Contains(a)&&chosen.Contains(b)&&chosen.Contains(c)))continue;
                    g.BeginFigure(At(a),false,true);g.LineTo(At(b),true,false);g.LineTo(At(c),true,false);
                }
                dc.DrawGeometry(null,new Pen(B(selected?"#FFD082":"#91C9F8"),selected?1.5:.65),geometry);
            }
            if(chosen is {Count:<4000})
                foreach(var i in chosen)dc.DrawEllipse(B("#FFD082"),null,At(i),2,2);
            dc.DrawRectangle(null,new Pen(B("#586471"),1),new Rect(0,0,size,size));
        }
        canvas.Children.Add(new System.Windows.Shapes.Path{Data=new RectangleGeometry(new Rect(0,0,size,size)),
            Fill=new DrawingBrush(image){ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,size,size)}});
        Point? start=null;
        canvas.MouseLeftButtonDown+=(_,e)=>{start=e.GetPosition(canvas);canvas.CaptureMouse();};
        canvas.MouseLeftButtonUp+=(_,e)=>
        {
            canvas.ReleaseMouseCapture();
            if(start is not {} p)return;
            var d=e.GetPosition(canvas)-p;start=null;
            if(d.Length<=1)Guard(()=>PickIsland(p,size));
            else Guard(()=>ChangeUv(new((float)(d.X/size),(float)(d.Y/size)),Vector2.One,0));
        };
        inspector.Children.Add(canvas);
        inspector.Children.Add(Note("拖动 UV 画布移动选区。左侧选点、边或面，未选时调整所有可见顶点。"));
        var u=Numeric(inspector,"U 缩放",1,"uv.u");var v=Numeric(inspector,"V 缩放",1,"uv.v");
        var angle=Numeric(inspector,"旋转 °",0,"uv.angle");
        inspector.Children.Add(Wrap("应用选区变换",()=>ChangeUv(default,new(u(),v()),angle())));
        UvDiagnostics();
        Section(inspector,"全模展开");
        Duo(inspector,Wrap("智能展开",()=>ApplyOperation("smart",.01f)),Wrap("排列 UV 岛",()=>ApplyOperation("pack",.01f)));
        inspector.Children.Add(Wrap("沿选中边切缝并展开",()=>
        {
            if(view.Edges.Count==0)throw new InvalidOperationException("请先在边模式选择切缝。");
            ApplyOperation("unwrap",.01f);
        }));
        inspector.Children.Add(Note("展开会拆分接缝两侧的共享顶点，可能改变连通部件。"));
    }

    void ChangeUv(Vector2 offset,Vector2 scale,float angle)
    {
        int[] ids=SelectedVertices();
        if(ids.Length==0)throw new InvalidOperationException("请先创建网格。");
        var center=ids.Aggregate(Vector2.Zero,(sum,i)=>sum+model.UV[i])/ids.Length;
        var matrix=Matrix3x2.CreateRotation(angle*Rad);
        Edit(()=>
        {
            foreach(int i in ids)
                model.UV[i]=center+offset+Vector2.Transform((model.UV[i]-center)*scale,matrix);
        },"已调整 UV。");
    }
}

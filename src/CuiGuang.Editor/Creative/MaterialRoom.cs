using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Numerics;
using CuiGuang.Core;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

abstract partial class MaterialWorkspace
{
    Window RoomWindow(string title,FrameworkElement body,double width,double height)
    {
        var parent=Window.GetWindow(this);
        var dialog=new Window { Owner=parent, Title=title,Content=body,Background=B(Pane),Foreground=B(Fg),
            FontFamily=parent.FontFamily,Width=width,Height=height,MinWidth=320,MinHeight=360,
            WindowStartupLocation=WindowStartupLocation.Manual,
            Left=Math.Clamp(parent.Left+parent.ActualWidth-width-45,SystemParameters.VirtualScreenLeft,
                Math.Max(SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth-width)),
            Top=Math.Max(SystemParameters.VirtualScreenTop,parent.Top+60) };
        dialog.PreviewKeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Escape)dialog.Close();};
        return dialog;
    }
    void StudioLights()
    {
        OpenEnginePreview();
        var list=new StackPanel{Margin=new(16)};
        var dialog=RoomWindow("预览室  ·  灯光与环境",Scroll(list),365,670);
        void Value(string label,float start,float low,float high,Action<float> apply)
        {
            var value=Text(start.ToString("0.##"),Accent);value.Width=52;value.TextAlignment=TextAlignment.Right;
            var slider=new Slider {Minimum=low,Maximum=high,Value=Math.Clamp(start,low,high),VerticalAlignment=VerticalAlignment.Center};
            var caption=Text(label,Soft);caption.Width=62;
            slider.ValueChanged+=(_,_)=>{value.Text=slider.Value.ToString("0.##");apply((float)slider.Value);};
            list.Children.Add(Docked(caption,value,slider).Margin(2,6));
        }
        void Refresh()
        {
            list.Children.Clear();
            var env=engine.EnvironmentSettings;
            list.Children.Add(Text("全景环境",Accent,14,true).Margin(0,6));
            list.Children.Add(Text(env.Panorama?.Name??"程序天空",Soft,11).Margin(0,6));
            list.Children.Add(Row(Btn("导入全景图…","Radiance HDR 或经纬展开的图片",()=>{
                var pick=new OpenFileDialog{Filter="全景图|*.hdr;*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff"};
                if(pick.ShowDialog(dialog)!=true)return;
                try{engine.Panorama(pick.FileName);Refresh();}catch(Exception ex){MessageBox.Show(dialog,ex.Message);}
            }),Btn("恢复天空","",()=>{engine.Panorama(null);Refresh();})));
            Value("旋转",env.SkyRotation,0,360,x=>engine.RotateSky(x,env.SkyBrightness));
            Value("亮度",env.SkyBrightness,0,5,x=>engine.RotateSky(env.SkyRotation,x));
            var add=Btn("＋ 添加点光源","坐标按预览模型半径归一化",()=>{engine.AddLamp();Refresh();});
            add.IsEnabled=engine.Lamps.Count<8;
            list.Children.Add(add.Margin(0,10));
            foreach(var lamp in engine.Lamps)
            {
                var light=lamp.Get<PointLightComponent>()!;
                var p=engine.LampPosition(lamp);
                list.Children.Add(Docked(null,Btn("移除","",()=>{engine.RemoveLamp(lamp);Refresh();}),Text(lamp.Name,Accent,13,true)).Margin(0,8));
                Value("X",p.X,-4,4,x=>{p.X=x;engine.MoveLamp(lamp,p);});
                Value("Y",p.Y,-4,4,x=>{p.Y=x;engine.MoveLamp(lamp,p);});
                Value("Z",p.Z,-4,4,x=>{p.Z=x;engine.MoveLamp(lamp,p);});
                Value("强度",light.Intensity,0,Math.Max(100,light.Intensity*3),x=>engine.LampColor(lamp,light.Color,x));
                Value("红",light.Color.X,0,1,x=>engine.LampColor(lamp,light.Color with {X=x},light.Intensity));
                Value("绿",light.Color.Y,0,1,x=>engine.LampColor(lamp,light.Color with {Y=x},light.Intensity));
                Value("蓝",light.Color.Z,0,1,x=>engine.LampColor(lamp,light.Color with {Z=x},light.Intensity));
            }
        }
        Refresh();dialog.ShowDialog();
    }

    void UVInspector()
    {
        OpenEnginePreview();
        if(engine.Subject is not {} subject || subject.Meshes.Count==0)throw new InvalidOperationException("请先载入模型。");
        var box=new ComboBox{Width=159,ItemsSource=Enumerable.Range(1,subject.Meshes.Count).Select(i=>"网格  "+i).ToList()};
        var second=new CheckBox{Content="第二套 UV",Foreground=B(Fg),VerticalAlignment=VerticalAlignment.Center};
        var canvas=new Image{Stretch=Stretch.Uniform};
        var info=Text("",Soft,12);info.TextWrapping=TextWrapping.Wrap;
        void Rebuild()
        {
            int index=box.SelectedIndex;
            if(index<0)return;
            var mesh=subject.Meshes[index];
            var vertices=mesh.Vertices;var indices=mesh.Indices;
            var extra=subject.MaterialSlots.GetValueOrDefault(index)?.SecondaryUV;
            second.IsEnabled=extra?.Length==vertices.Length;
            Vector2 Uv(int i)=>second.IsEnabled && second.IsChecked==true ? extra![i]:vertices[i].UV;
            var edges=new Dictionary<(Vector3,Vector3),(Vector2 a,Vector2 b)>();
            var lines=new StreamGeometry();var seams=new StreamGeometry();
            using(var line=lines.Open())
            using(var seam=seams.Open())
            {
                int count=0;
                static Point At(Vector2 p)=>new(p.X*800,(1-p.Y)*800);
                static void Draw(StreamGeometryContext ctx,Vector2 a,Vector2 b)
                {
                    ctx.BeginFigure(At(a),false,false);ctx.LineTo(At(b),true,false);
                }
                void Edge(int i,int j)
                {
                    var p=vertices[i].Position;var q=vertices[j].Position;var a=Uv(i);var b=Uv(j);
                    if(p.X>q.X || p.X==q.X && (p.Y>q.Y || p.Y==q.Y && p.Z>q.Z))
                    {(p,q)=(q,p);(a,b)=(b,a);}
                    if(!edges.TryGetValue((p,q),out var existing)){edges[(p,q)]=(a,b);Draw(line,a,b);}
                    else if(Vector2.DistanceSquared(a,existing.a)>1e-10f || Vector2.DistanceSquared(b,existing.b)>1e-10f)
                    {Draw(seam,a,b);Draw(seam,existing.a,existing.b);count++;}
                }
                int end=Math.Min(indices.Length,300000);
                for(int i=0;i+2<end;i+=3)
                {
                    int a=indices[i],b=indices[i+1],c=indices[i+2];Edge(a,b);Edge(b,c);Edge(c,a);
                }
                info.Text=$"青色为 UV 边，橙色为接缝  ·  {count} 条接缝  ·  {end/3:N0} 个三角面"+
                    (end<indices.Length?"  ·  仅显示前 10 万面":"");
            }
            var drawing=new DrawingGroup();
            using(var dc=drawing.Open())
            {
                dc.DrawRectangle(B("#13191F"),null,new Rect(0,0,800,800));
                var grid=new Pen(B("#314250"),1);
                for(int i=0;i<=800;i+=50){dc.DrawLine(grid,new(i,0),new(i,800));dc.DrawLine(grid,new(0,i),new(800,i));}
                dc.DrawGeometry(null,new Pen(B("#70C7CB"),1.15),lines);dc.DrawGeometry(null,new Pen(B("#FF9240"),4),seams);
            }
            drawing.Freeze();canvas.Source=new DrawingImage(drawing);
        }
        box.SelectionChanged+=(_,_)=>Rebuild();second.Click+=(_,_)=>Rebuild();
        box.SelectedIndex=Math.Min(engine.ActiveSlotIndex,subject.Meshes.Count-1);
        var root=Below(Row(box,second.Margin(12)).Margin(12,8),Below(info.Margin(15,4),canvas.Margin(14,12)));
        RoomWindow("UV 检查  ·  "+subject.Name,root,675,790).ShowDialog();
    }
}

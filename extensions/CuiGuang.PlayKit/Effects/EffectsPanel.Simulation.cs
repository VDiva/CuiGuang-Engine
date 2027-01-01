using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    void AddSimulationControls(FxLayer? layer,int stage,Action<FrameworkElement> add,Action<string> heading,
        Action<string,FrameworkElement> field,Action<string,float,double,double,Action<float>,bool> number)
    {
        if(layer==null)return;
        void Change(Action action){BeforeEdit();action();Refresh();}
        void Select(string label,string[] options,int index,Action<int> set)=>
            field(label,Choices(options,index,i=>Change(()=>set(i))));
        void Value(string key,float v,double lo,double hi,Action<float> set)=>number(key,v,lo,hi,set,false);
        void Name(string caption,string current,Action<string> set)
        {
            var box=new TextBox{ Text=current,MaxLength=256,Padding=new Thickness(4),ToolTip="输入名称，按 Enter 或移出输入框生效"};
            box.LostKeyboardFocus+=(_,_)=>{var text=box.Text.Trim();if(text!=current){BeforeEdit(box);set(text);current=text;Edited();}};
            box.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;box.MoveFocus(new(System.Windows.Input.FocusNavigationDirection.Next));}};
            field(caption,box);
        }
        void FileButton(string caption,string filter,Action<string> read)=>add(Act(caption,()=>Guard(()=>
        {
            var dialog=new OpenFileDialog{Filter=filter};
            if(dialog.ShowDialog()==true)read(dialog.FileName);
        })));
        void Note(string text)=>add(new TextBlock{Text=text,Foreground=Dim,TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new(1,3,0,5)});
        if(stage==0)
        {
            var e=layer.Emit;
            heading("发射器挂点");
            Name("对象名称",e.Anchor,v=>e.Anchor=v);
            Name("骨骼名称",e.Bone,v=>e.Bone=v);
            Note("对象留空时使用挂载对象。在游戏场景中跟随动画骨骼坐标。");
            if(e.Path!=FxPath.Spline)return;
            heading("样条控制点");
            Value("路径周期",e.PathSeconds,.01,120,v=>e.PathSeconds=v);
            Select("到达终点",["停留","闭环循环"],e.PathLoop?1:0,i=>e.PathLoop=i==1);
            var data=e.PathPoints??FxEmitter.DefaultPath;
            var points=new TextBox{AcceptsReturn=true,MaxHeight=146,MinHeight=80,TextWrapping=TextWrapping.NoWrap,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
                Text=string.Join(Environment.NewLine,data.Chunk(3).Select(p=>string.Join(" ",p.Select(v=>v.ToString("G6",CultureInfo.InvariantCulture)))))};
            add(points);
            add(Act("应用路径 · 每行 X Y Z",()=>Guard(()=>
            {
                var rows=points.Text.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
                if(rows.Length is <2 or >128)throw new InvalidDataException("请填写 2 至 128 个控制点。");
                var values=new List<float>();
                foreach(var line in rows)
                {
                    var xyz=Floats(line);
                    if(xyz.Length!=3 || xyz.Any(v=>Math.Abs(v)>10000))throw new InvalidDataException("每行填写三个坐标。");
                    values.AddRange(xyz);
                }
                Change(()=>e.PathPoints=values.ToArray());
            })));
        }
        if(stage==1)
        {
            var m=layer.Move;
            heading("环境初速度");
            Value("场景风区",m.WindInfluence,0,2,v=>m.WindInfluence=v);
            Value("水流",m.CurrentInfluence,0,2,v=>m.CurrentInfluence=v);
            Note("采样游戏场景中的风区和水流，为新生粒子叠加初速度。0 关闭，1 为原速。");
            heading("向量场");
            Select("场类型",m.FieldData==null ? ["关闭","涡流","三维环流"] : ["关闭","涡流","三维环流","FGA 网格"],
                (int)m.Field,i=>m.Field=(FxField)i);
            FileButton("导入向量场 · FGA","向量场|*.fga",path=>
            {
                if(new FileInfo(path).Length>8_000_000)throw new InvalidDataException("向量场文件过大。");
                var data=Floats(File.ReadAllText(path));
                if(data.Length<12 || data.Take(3).Any(v=>v is <1 or >64 || v!=(int)v))
                    throw new InvalidDataException("FGA 三个维度均须为 1 至 64。");
                int[] size=data.Take(3).Select(v=>(int)v).ToArray();
                if(data.Length!=9+3*size[0]*size[1]*size[2] || data.Skip(9).Any(v=>Math.Abs(v)>100))
                    throw new InvalidDataException("FGA 数据长度或向量范围无效。");
                Change(()=>{m.FieldGrid=size;m.FieldData=data[9..];m.Field=FxField.Grid;});
            });
            if(m.Field!=FxField.None)
            {
                Value("速度倍率",m.FieldStrength,-50,50,v=>m.FieldStrength=v);
                Value("区域半径",m.FieldScale,.01,100,v=>m.FieldScale=v);
            }
            heading("粒子吸附");
            var text=new TextBox{Text="淬光",MaxLength=24,Padding=new(4)};
            field("目标文字",text);
            void SetTargets(string title,float[] targets)=>Change(()=>{m.TargetName=title;m.Targets=targets;});
            add(Act("生成文字点阵",()=>Guard(()=>SetTargets(text.Text,TextPoints(text.Text)))));
            FileButton("从图像提取点阵","透明或黑底图案|*.png;*.jpg;*.bmp",path=>
            {
                var image=new BitmapImage();
                using(var stream=File.OpenRead(path))
                {
                    image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.DecodePixelWidth=256;image.EndInit();
                }
                if(image.PixelHeight>2048)throw new InvalidDataException("图案过高，请裁剪后导入。");
                SetTargets(Path.GetFileName(path),BitmapPoints(new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0)));
            });
            FileButton("从 OBJ 采样表面","三角形网格|*.obj",path=>
            {
                var mesh=new FxMesh(FxMesh.Import(path));var random=new Random(graph.Seed);
                var cloud=new float[4096*3];
                for(int i=0;i<cloud.Length;i+=3)
                {
                    var p=mesh.Sample(random.NextSingle(),random.NextSingle(),random.NextSingle());
                    cloud[i]=p.X;cloud[i+1]=p.Y;cloud[i+2]=p.Z;
                }
                SetTargets(Path.GetFileName(path),cloud);
            });
            if(m.Targets!=null)
            {
                Note($"{m.TargetName} · {m.Targets.Length/3} 个目标点");
                Value("聚合时刻",m.GatherTime,.01,1,v=>m.GatherTime=v);
                Value("目标缩放",m.TargetScale,.01,100,v=>m.TargetScale=v);
                add(Act("移除吸附目标",()=>Change(()=>{m.Targets=null;m.TargetName="";})));
            }
            heading("场景碰撞");
            Select("碰撞响应",["关闭","反弹","停留","销毁","滑动"],(int)m.Collision,i=>m.Collision=(FxCollision)i);
            if(m.Collision!=FxCollision.None)
            {
                Value("反弹",m.Bounce,0,1,v=>m.Bounce=v);Value("摩擦",m.Friction,0,1,v=>m.Friction=v);
                number("最大接触次数",m.MaxContacts,1,8,v=>m.MaxContacts=(int)v,true);
                Note("在游戏场景内扫描轨迹，与网格、地形或非触发碰撞体首次接触时响应。");
            }
            heading("粒子间作用");
            Select("邻域模型",["默认","吸引","排斥","集群","流体压力"],(int)m.Interaction,i=>m.Interaction=(FxInteraction)i);
            Value("作用半径",m.NeighbourRadius,.01,10,v=>m.NeighbourRadius=v);
            Value("强度",m.InteractionStrength,0,10,v=>m.InteractionStrength=v);
            Value("黏度",m.Viscosity,0,1,v=>m.Viscosity=v);
            Note("粒子间作用与场景碰撞请切换到游戏渲染查看。");
        }
        if(stage!=3)return;
        var d=layer.Draw;
        heading("渲染细节");
        Select("半透明排序",["发射顺序","从远到近"],d.SortBackToFront?1:0,i=>d.SortBackToFront=i==1);
        if(d.Style==FxStyle.Beam)
        {
            Name("目标对象",d.BeamTarget,v=>d.BeamTarget=v);
            Value("终点 X",d.BeamX,-50,50,v=>d.BeamX=v);
            Value("终点 Y",d.BeamY,-50,50,v=>d.BeamY=v);
            Value("终点 Z",d.BeamZ,-50,50,v=>d.BeamZ=v);
            Note("存在同名场景对象时使用其世界位置，否则使用局部终点。");
        }
        if(d.Style is FxStyle.Ribbon or FxStyle.Streak or FxStyle.Beam or FxStyle.Lightning)
        {
            Value("尾端宽度",d.TailWidth,0,3,v=>d.TailWidth=v);
            Value("贴图重复",d.Tiling,.1,64,v=>d.Tiling=v);
            Value("纹理流动",d.Flow,-30,30,v=>d.Flow=v);
        }
        if(d.Style==FxStyle.Mesh)
        {
            FileButton("导入粒子模型 · OBJ","三角形网格|*.obj",path=>
            {
                var faces=FxMesh.Import(path);
                Change(()=>d.MeshFaces=faces);
            });
            if(d.MeshFaces!=null)add(Act($"恢复晶体 · 当前 {d.MeshFaces.Length/9} 面",()=>Change(()=>d.MeshFaces=null)));
        }
        if(d.Style is FxStyle.Mesh or FxStyle.Decal)Value("转速（圈/s）",d.Spin,-30,30,v=>d.Spin=v);
        if(d.Style==FxStyle.Decal) Value("向下投射",d.ProjectDistance,0,100,v=>d.ProjectDistance=v);
        if(d.Style is FxStyle.VolumeSmoke or FxStyle.Fluid)Value("密度",d.Density,.01,15,v=>d.Density=v);
        heading("粒子点光源");
        Value("光强",d.LightPower,0,100,v=>d.LightPower=v);
        Value("照射范围",d.LightRange,.01,100,v=>d.LightRange=v);
        heading("距离与质量");
        Select("最低画质",["低","中","高","极高"],(int)d.MinQuality,i=>d.MinQuality=(FxQuality)i);
        Value("最远距离",d.CullDistance,0,500,v=>d.CullDistance=v);
        Note("距离为 0 时不裁剪，接近最远距离时逐步减少粒子。");
    }

    static float[] Floats(string text)=>text.Split([' ',',','\t','\r','\n'],StringSplitOptions.RemoveEmptyEntries)
        .Select(v=>float.TryParse(v,NumberStyles.Float,CultureInfo.InvariantCulture,out var f) && float.IsFinite(f)
            ? f : throw new InvalidDataException("数值格式无效。")).ToArray();

    static float[] TextPoints(string text)
    {
        if(string.IsNullOrWhiteSpace(text))throw new InvalidDataException("请输入文字。");
        var type=new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei"),90,Brushes.White,1);
        int width=(int)Math.Ceiling(type.Width+10),height=(int)Math.Ceiling(type.Height+10);
        var visual=new DrawingVisual();
        using(var dc=visual.RenderOpen())dc.DrawText(type,new Point(5,5));
        var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        image.Render(visual);
        return BitmapPoints(image);
    }
    static float[] BitmapPoints(BitmapSource image)
    {
        int w=image.PixelWidth,h=image.PixelHeight;
        var data=new byte[w*h*4];image.CopyPixels(data,4*w,0);
        var points=new List<float>();
        int step=Math.Max(1,(int)Math.Ceiling(Math.Sqrt(w*h/16384d)));
        float scale=4f/Math.Max(w,h);
        bool alpha=false;
        for(int i=3;i<data.Length;i+=4)if(data[i]<128){alpha=true;break;}
        for(int y=0;y<h && points.Count<16384*3;y+=step)
        for(int x=0;x<w && points.Count<16384*3;x+=step)
        {
            int i=(y*w+x)*4;
            if(data[i+3]<100 || !alpha && data[i]+data[i+1]+data[i+2]<240)continue;
            points.Add((x-w*.5f)*scale);points.Add((h*.5f-y)*scale);points.Add(0);
        }
        if(points.Count==0)throw new InvalidDataException("目标中没有可采样的像素。");
        return points.ToArray();
    }
}

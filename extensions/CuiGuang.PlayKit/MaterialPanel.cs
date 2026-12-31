using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;

namespace CuiGuang.PlayKit;

// Edits an isolated material document. Textures are immutable so the saved snapshot shares their pixel buffers.
internal sealed class MaterialPanel : UserControl
{
    MaterialAsset saved, material;
    readonly ComboBox slots=new(){Padding=new Thickness(7,5,6,5),Foreground=Brushes.Black,Background=Brushes.White};
    readonly StackPanel edits=new();
    readonly TextBlock info=Text("",12);
    readonly Border swatch=new(){Height=24,Margin=new Thickness(0,4,0,8),CornerRadius=new CornerRadius(4)};
    const int Side=360;
    readonly WriteableBitmap bitmap=new(Side,Side,96,96,PixelFormats.Pbgra32,null);
    readonly int[] pixels=new int[Side*Side];
    int current=-1;
    int[] ids=[];
    bool refreshing,queued;
    float yaw=.65f,lightAngle=-.85f;
    static readonly Brush Light=BrushOf(224,232,242),Mint=BrushOf(103,224,199),Dark=BrushOf(15,26,39);
    MaterialSlot? Slot=>material.Slots.GetValueOrDefault(current);
    Vector4 Tint=>Slot?.Tint??material.Tint;
    float Roughness=>Slot is {Roughness:>=0} s?s.Roughness:material.Roughness>=0?material.Roughness:.65f;
    float Metal=>Slot is {Metallic:>=0} s?s.Metallic:Math.Max(0,material.Metallic);

    static MaterialAsset Clone(MaterialAsset src)=>src with {Slots=src.Slots.ToDictionary(k=>k.Key,k=>k.Value.Clone())};
    static bool Same(MaterialSlot a,MaterialSlot b)=>a.Tint==b.Tint && a.Metallic==b.Metallic && a.Roughness==b.Roughness &&
        a.Emission==b.Emission && a.NormalStrength==b.NormalStrength && a.Tiling==b.Tiling && a.Offset==b.Offset &&
        a.Albedo==b.Albedo && a.Normal==b.Normal && a.Orm==b.Orm;

    public bool IsDirty=>material.Tint!=saved.Tint || material.Metallic!=saved.Metallic || material.Roughness!=saved.Roughness ||
        material.Slots.Count!=saved.Slots.Count || material.Slots.Any(p=>!saved.Slots.TryGetValue(p.Key,out var other)||!Same(p.Value,other));

    public static void CreateAsset(string path)
    {
        var asset=new MaterialAsset(Vector4.One,0,.65f,[]);
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{asset.Save(temp); File.Move(temp,path,false);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public void SaveAsset(string path)
    {
        material.Save(path);
        saved=Clone(material);
    }
    static Brush BrushOf(byte r,byte g,byte b)
    {
        var brush=new SolidColorBrush(Color.FromRgb(r,g,b));brush.Freeze();return brush;
    }
    static TextBlock Text(string content,double size=13,bool accent=false)=>new()
    {
        Text=content,FontSize=size,Foreground=accent?Mint:Light,VerticalAlignment=VerticalAlignment.Center,
        TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,5,0,5)
    };
    static Button ButtonFor(string name,Action act)
    {
        var b=new Button{Content=name,Background=Mint,Foreground=Dark,Cursor=Cursors.Hand,
            Padding=new Thickness(9,5,9,5),Margin=new Thickness(2,4,2,4),BorderThickness=new Thickness(0)};
        b.Click+=(_,_)=>act();return b;
    }
    static void Dock(DockPanel panel,UIElement item,Dock edge)
    {
        DockPanel.SetDock(item,edge);panel.Children.Add(item);
    }

    public MaterialPanel(string path)
    {
        saved=MaterialAsset.Load(path);material=Clone(saved);
        foreach(var type in new[]{typeof(Button),typeof(ComboBox),typeof(ComboBoxItem),typeof(Slider),typeof(ScrollViewer),
            typeof(System.Windows.Controls.Primitives.ScrollBar)})Resources[type]=new Style(type);
        Background=Dark;Foreground=Light;FontSize=13;FontFamily=new FontFamily("Microsoft YaHei UI");
        var grid=new Grid{Margin=new Thickness(14)};
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(310)});
        var preview=new Grid{Margin=new Thickness(0,0,12,0),Background=new RadialGradientBrush(Color.FromRgb(47,64,81),Color.FromRgb(9,17,28))};
        var image=new Image{Source=bitmap,Margin=new Thickness(22,44,22,44),Stretch=Stretch.Uniform,Cursor=Cursors.SizeWE};
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
        Point last=default;
        image.MouseLeftButtonDown+=(_,e)=>{last=e.GetPosition(image);image.CaptureMouse();};
        image.MouseLeftButtonUp+=(_,_)=>image.ReleaseMouseCapture();
        image.MouseMove+=(_,e)=>{
            if(!image.IsMouseCaptured)return;
            var now=e.GetPosition(image);yaw+=(float)(now.X-last.X)*.009f;lightAngle+=(float)(now.Y-last.Y)*.012f;
            last=now;QueueRender();
        };
        preview.Children.Add(image);
        var heading=Text("   材质球    /    STUDIO",15,true);heading.VerticalAlignment=VerticalAlignment.Top;
        heading.Margin=new Thickness(10,12,0,0);preview.Children.Add(heading);
        var help=Text("横向拖动旋转贴图，纵向拖动改变光照。",12);
        help.VerticalAlignment=VerticalAlignment.Bottom;help.HorizontalAlignment=HorizontalAlignment.Center;
        help.Margin=new Thickness(5,0,5,14);preview.Children.Add(help);
        grid.Children.Add(preview);
        var body=new StackPanel{Margin=new Thickness(14,8,14,14)};
        body.Children.Add(Text("材质参数",17,true));body.Children.Add(slots);
        var bar=new WrapPanel();
        bar.Children.Add(ButtonFor("新增覆盖槽",()=>{
            int id=0;while(material.Slots.ContainsKey(id))id++;
            material.Slots[id]=new MaterialSlot();Select(id);
        }));
        bar.Children.Add(ButtonFor("还原已保存版本",()=>{material=Clone(saved);Select(current);}));
        body.Children.Add(bar);body.Children.Add(edits);body.Children.Add(info);
        var right=new ScrollViewer{Content=body,Background=BrushOf(24,37,51),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        Grid.SetColumn(right,1);grid.Children.Add(right);Content=grid;
        slots.SelectionChanged+=(_,_)=>{
            if(!refreshing && slots.SelectedIndex>=0){current=ids[slots.SelectedIndex];Inspect();}
        };
        Select(-1);
        RenderSphere();
    }

    void Select(int id)
    {
        refreshing=true;
        ids=[-1,..material.Slots.Keys.Order()];
        current=material.Slots.ContainsKey(id)?id:-1;
        slots.ItemsSource=ids.Select(i=>i<0?"基础材质":$"材质槽  {(long)i+1:D2}").ToArray();
        slots.SelectedIndex=Array.IndexOf(ids,current);
        refreshing=false; Inspect();
    }
    void Inspect()
    {
        edits.Children.Clear();
        var s=Slot;
        var items=edits.Children;
        void Number(string label,float value,float min,float max,Action<float> assign,float step=.01f)
        {
            var row=new DockPanel{Margin=new Thickness(0,1,0,1)};
            var name=Text(label);name.Width=65;
            var output=Text(value.ToString("0.00"),12,true);output.Width=52;output.TextAlignment=TextAlignment.Right;
            Dock(row,name,System.Windows.Controls.Dock.Left);Dock(row,output,System.Windows.Controls.Dock.Right);
            var slider=new Slider {Minimum=min,Maximum=max,Value=value,TickFrequency=step,IsSnapToTickEnabled=true,
                IsMoveToPointEnabled=true,VerticalAlignment=VerticalAlignment.Center,ToolTip=label};
            slider.ValueChanged+=(_,_)=>{
                assign((float)slider.Value);
                output.Text=slider.Value.ToString("0.00");QueueRender();
            };
            row.Children.Add(slider);items.Add(row);
        }
        items.Add(Text(s==null?"基础色 RGB":"此槽的独立颜色与表面属性",14,true));
        items.Add(swatch);
        void Channel(int channel,float v)
        {
            var color=Tint;color[channel]=v;
            if(s==null)material=material with{Tint=color};else s.Tint=color;
        }
        Number("红  R",Tint.X,0,1,n=>Channel(0,n),1f/255);
        Number("绿  G",Tint.Y,0,1,n=>Channel(1,n),1f/255);
        Number("蓝  B",Tint.Z,0,1,n=>Channel(2,n),1f/255);
        Number("粗糙度",Roughness,0,1,n=>{if(s==null)material=material with{Roughness=n};else s.Roughness=n;});
        Number("金属度",Metal,0,1,n=>{if(s==null)material=material with{Metallic=n};else s.Metallic=n;});
        if(s!=null)
        {
            items.Add(ButtonFor("继承基础颜色、金属度和粗糙度",()=>{
                s.Tint=null;s.Metallic=s.Roughness=-1;Inspect();
            }));
            Number("自发光",Math.Max(0,s.Emission),0,8,n=>s.Emission=n);
            if(s.Normal!=null) Number("法线强度",s.NormalStrength,0,3,n=>s.NormalStrength=n);
            Number("平铺 U",s.Tiling.X,.01f,16,n=>s.Tiling=new(n,s.Tiling.Y));
            Number("平铺 V",s.Tiling.Y,.01f,16,n=>s.Tiling=new(s.Tiling.X,n));
            Number("偏移 U",s.Offset.X,-1,1,n=>s.Offset=new(n,s.Offset.Y));
            Number("偏移 V",s.Offset.Y,-1,1,n=>s.Offset=new(s.Offset.X,n));
            items.Add(Text("内嵌贴图",14,true));
            static string Map(TextureMap? tex)=>tex==null?"未指定":$"{tex.Name}  ·  {tex.Width} × {tex.Height}";
            items.Add(Text($"基础色   {Map(s.Albedo)}\n法线       {Map(s.Normal)}\nORM       {Map(s.Orm)}",12));
            if(!saved.Slots.ContainsKey(current))
                items.Add(ButtonFor("取消新增槽",()=>{material.Slots.Remove(current);Select(-1);}));
        }
        info.Text=s==null?"基础参数作用于没有覆盖的槽位。选择材质槽可预览对应贴图。":"修改只影响此槽，内嵌贴图随材质一同保存。";
        QueueRender();
    }
    void QueueRender()
    {
        static byte Value(float v)=>(byte)Math.Clamp((int)MathF.Round(v*255),0,255);
        var t=Tint;
        swatch.Background=BrushOf(Value(t.X),Value(t.Y),Value(t.Z));
        swatch.ToolTip=$"#{Value(t.X):X2}{Value(t.Y):X2}{Value(t.Z):X2}";
        if(queued)return;
        queued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>{queued=false;RenderSphere();}));
    }

    static Vector3 Read(TextureMap map,Vector2 uv)
    {
        static int Index(float t,int size)=>Math.Clamp((int)((t-MathF.Floor(t))*size),0,size-1);
        int p=(Index(uv.Y,map.Height)*map.Width+Index(uv.X,map.Width))*4;
        var bytes=map.Bgra;
        return new Vector3(bytes[p+2],bytes[p+1],bytes[p])/255;
    }

    // Orthographic sphere with an analytic GGX highlight and a soft studio reflection.
    void RenderSphere()
    {
        var slot=Slot;var tint=Tint;
        Vector3 surface=new(tint.X,tint.Y,tint.Z);
        var light=Vector3.Normalize(new Vector3(MathF.Sin(lightAngle),.76f,MathF.Cos(lightAngle)));
        var half=Vector3.Normalize(light+Vector3.UnitZ);
        float baseMetal=Math.Clamp(Metal,0,1),baseRough=Math.Clamp(Roughness,0,1),emission=Math.Max(0,slot?.Emission??0);
        static float Dot(Vector3 a,Vector3 b)=>Math.Clamp(Vector3.Dot(a,b),0,1);
        static int Byte(float f)=>(int)(255.5f*MathF.Pow(Math.Clamp(f/(1+f*.64f),0,1),1/2.2f));
        Parallel.For(0,Side,y=>{
            for(int x=0;x<Side;x++)
            {
                int i=y*Side+x;
                float u=(2*x+1-Side)/(Side*.935f),v=(Side-2*y-1)/(Side*.935f),d=1-u*u-v*v;
                if(d<=0){pixels[i]=0;continue;}
                Vector3 n=new(u,v,MathF.Sqrt(d)),albedo=surface;
                float metal=baseMetal,rough=baseRough,ao=1;
                if(slot!=null)
                {
                    var uv=new Vector2(.5f+(MathF.Atan2(n.X,n.Z)+yaw)/MathF.Tau,MathF.Acos(v)/MathF.PI)*slot.Tiling+slot.Offset;
                    if(slot.Albedo!=null)albedo*=Read(slot.Albedo,uv);
                    if(slot.Orm!=null)
                    {
                        var orm=Read(slot.Orm,uv);
                        ao=orm.X;rough*=orm.Y;metal*=orm.Z;
                    }
                    if(slot.Normal!=null)
                    {
                        var tn=Read(slot.Normal,uv)*2-Vector3.One;
                        var tangent=Vector3.Normalize(new Vector3(n.Z,0,-n.X));
                        var world=n*tn.Z+slot.NormalStrength*(tn.X*tangent+tn.Y*Vector3.Cross(n,tangent));
                        if(world.LengthSquared()>1e-8f)n=Vector3.Normalize(world);
                    }
                }
                albedo*=albedo;
                var f0=Vector3.Lerp(new Vector3(.04f),albedo,metal);
                float nl=Dot(n,light),nv=Math.Max(.01f,n.Z),nh=Dot(n,half);
                float a=Math.Max(.004f,rough*rough),q=nh*nh*(a*a-1)+1,k=(rough+1)*(rough+1)/8;
                float spec=a*a/(MathF.PI*q*q*4*(nv*(1-k)+k)*(nl*(1-k)+k));
                var reflection=Vector3.Reflect(-Vector3.UnitZ,n);
                float band=MathF.Exp(-MathF.Pow((reflection.Y-.4f)/(.11f+.36f*rough),2));
                float studio=.12f+.38f*MathF.Max(0,reflection.Y)+band*(1.8f-rough);
                var fresnel=Vector3.Lerp(f0,Vector3.One,MathF.Pow(1-nv,5));
                var color=albedo*((1-metal)*(.2f*ao+nl*.88f)+emission)+f0*(nl*spec*2.1f)+fresnel*(studio*ao);
                pixels[i]=unchecked((int)0xff000000)|(Byte(color.X)<<16)|(Byte(color.Y)<<8)|Byte(color.Z);
            }
        });
        bitmap.WritePixels(new Int32Rect(0,0,Side,Side),pixels,Side*4,0);
    }
}

using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Editor;

namespace CuiGuang.PlayKit;

// Edits an isolated material document. Textures are immutable so the saved snapshot shares their pixel buffers.
internal sealed class MaterialPanel : UserControl
{
    MaterialAsset saved, material;
    readonly ComboBox slots=new(){Margin=new Thickness(0,0,8,0)};
    readonly StackPanel edits=new();
    readonly TextBlock info=Ui.Text("",12,"#A5AFBE"), hex=Ui.Text("",12,"#A5AFBE");
    readonly Border swatch=new(){Width=48,Height=16,Margin=new Thickness(8,0,0,0),CornerRadius=new CornerRadius(2)};
    readonly Border colorHeader;
    readonly MaterialPreview preview=new(360);
    int current=-1;
    int[] ids=[];
    bool refreshing,queued;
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
    static Button ButtonFor(string name,Action act)
    {
        var b=new Button{Content=name,Background=Ui.Ink("#3B414B"),Foreground=Ui.Ink("#E5E9EF"),Cursor=Cursors.Hand,
            Padding=new Thickness(9,4,9,4),BorderThickness=new Thickness(0)};
        b.Click+=(_,_)=>act();return b;
    }
    static Border Header(string title,UIElement? tools=null)
    {
        var line=new DockPanel();
        if(tools!=null) Ui.Dock(line,tools,Dock.Right);
        line.Children.Add(Ui.Text(title,12,"#E5E9EF",true));
        return new Border{Background=Ui.Ink("#2C3037"),Padding=new Thickness(12,5,8,5),Child=line};
    }

    public MaterialPanel(string path)
    {
        saved=MaterialAsset.Load(path);material=Clone(saved);
        Resources=(ResourceDictionary)XamlReader.Parse(Effects.EffectsPanel.ControlStyles);
        FontSize=12;FontFamily=new FontFamily("Microsoft YaHei UI");UseLayoutRounding=true;

        var stage=new DockPanel{Background=Ui.Ink("#202328")};
        var sphere=ButtonFor("球体",()=>{if(preview.IsFlat)preview.ToggleSurface();});
        var plane=ButtonFor("平面",()=>{if(!preview.IsFlat)preview.ToggleSurface();});
        var hint=Ui.Text("",11,"#A5AFBE");
        hint.Margin=new Thickness(12,5,12,8);
        void SurfaceChanged()
        {
            sphere.Background=preview.IsFlat?Brushes.Transparent:Ui.Ink("#294F71");
            plane.Background=preview.IsFlat?Ui.Ink("#294F71"):Brushes.Transparent;
            hint.Text=preview.IsFlat?"底色贴图    ·    右键切换到球体":"横向拖动旋转贴图    ·    纵向拖动调节光照    ·    右键查看底色";
        }
        preview.SurfaceChanged+=SurfaceChanged;
        SurfaceChanged();
        Ui.Dock(stage,Header("材质预览",Ui.Line(sphere,plane)),Dock.Top);
        Ui.Dock(stage,hint,Dock.Bottom);
        RenderOptions.SetBitmapScalingMode(preview,BitmapScalingMode.HighQuality);
        stage.Children.Add(new Viewbox{Child=preview,Stretch=Stretch.Uniform,Margin=new Thickness(14)});

        var details=new DockPanel{Background=Ui.Ink("#24272D")};
        colorHeader=Header("基础色",Ui.Line(hex,swatch));
        swatch.Cursor=Cursors.Hand;
        swatch.ToolTip="单击调色";
        swatch.MouseLeftButtonDown+=(_,e)=>
        {
            e.Handled=true;
            var tint=Tint;
            var initial=ColorPicker.Hex(tint,false);
            var sample=Slot?.Clone()??new MaterialSlot();
            var result=ColorPicker.Pick(swatch,initial,false,s=>
            {
                sample.Tint=UiRichText.SceneColor(s) with {W=tint.W};
                preview.Show(material,s==initial?Slot:sample);
            });
            if(result==null || result==initial)return;
            var color=UiRichText.SceneColor(result) with {W=tint.W};
            if(Slot is {} slot) slot.Tint=color;
            else material=material with {Tint=color};
            Inspect();
        };
        var restore=ButtonFor("还原已保存版本",()=>{material=Clone(saved);Select(current);});
        Ui.Dock(details,Header("材质参数",restore),Dock.Top);
        var add=ButtonFor("新增覆盖槽",()=>{
            int id=0;while(material.Slots.ContainsKey(id))id++;
            material.Slots[id]=new MaterialSlot();Select(id);
        });
        var selector=Ui.Split((0,slots),(-1,add));
        selector.Margin=new Thickness(12,10,12,10);
        Ui.Dock(details,selector,Dock.Top);
        info.Margin=new Thickness(12);
        var body=new StackPanel();
        body.Children.Add(edits);body.Children.Add(info);
        details.Children.Add(new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var divider=new GridSplitter{ResizeDirection=GridResizeDirection.Columns,ResizeBehavior=GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment=HorizontalAlignment.Stretch,Background=Ui.Ink("#17191D"),Cursor=Cursors.SizeWE};
        var grid=Ui.Split((0,stage),(5,divider),(340,details));
        grid.ColumnDefinitions[2].MinWidth=285;grid.ColumnDefinitions[2].MaxWidth=465;
        Content=grid;
        slots.SelectionChanged+=(_,_)=>{
            if(!refreshing && slots.SelectedIndex>=0){current=ids[slots.SelectedIndex];Inspect();}
        };
        Select(-1);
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
            var row=new DockPanel{Margin=new Thickness(12,0,12,0),Height=30};
            var name=Ui.Text(label,12,"#CDD4DF");name.Width=70;
            var output=Ui.Text(value.ToString("0.00"),12,"#69BDFC");output.Width=52;output.TextAlignment=TextAlignment.Right;
            Ui.Dock(row,name,Dock.Left);Ui.Dock(row,output,Dock.Right);
            var slider=new Slider {Minimum=min,Maximum=max,Value=value,TickFrequency=step,IsSnapToTickEnabled=true,
                IsMoveToPointEnabled=true,VerticalAlignment=VerticalAlignment.Center,ToolTip=label};
            slider.ValueChanged+=(_,_)=>{
                assign((float)slider.Value);
                output.Text=slider.Value.ToString("0.00");QueueRender();
            };
            row.Children.Add(slider);items.Add(row);
        }
        items.Add(colorHeader);
        void Channel(int channel,float v)
        {
            var color=Tint;color[channel]=v;
            if(s==null)material=material with{Tint=color};else s.Tint=color;
        }
        Number("红  R",Tint.X,0,1,n=>Channel(0,n),1f/255);
        Number("绿  G",Tint.Y,0,1,n=>Channel(1,n),1f/255);
        Number("蓝  B",Tint.Z,0,1,n=>Channel(2,n),1f/255);
        items.Add(Header("表面属性"));
        Number("粗糙度",Roughness,0,1,n=>{if(s==null)material=material with{Roughness=n};else s.Roughness=n;});
        Number("金属度",Metal,0,1,n=>{if(s==null)material=material with{Metallic=n};else s.Metallic=n;});
        if(s!=null)
        {
            var inherit=ButtonFor("继承基础颜色、金属度和粗糙度",()=>{
                s.Tint=null;s.Metallic=s.Roughness=-1;Inspect();
            });
            inherit.Margin=new Thickness(12,4,12,6);
            items.Add(inherit);
            Number("自发光",Math.Max(0,s.Emission),0,8,n=>s.Emission=n);
            if(s.Normal!=null) Number("法线强度",s.NormalStrength,0,3,n=>s.NormalStrength=n);
            items.Add(Header("纹理坐标"));
            Number("平铺 U",s.Tiling.X,.01f,16,n=>s.Tiling=new(n,s.Tiling.Y));
            Number("平铺 V",s.Tiling.Y,.01f,16,n=>s.Tiling=new(s.Tiling.X,n));
            Number("偏移 U",s.Offset.X,-1,1,n=>s.Offset=new(n,s.Offset.Y));
            Number("偏移 V",s.Offset.Y,-1,1,n=>s.Offset=new(s.Offset.X,n));
            items.Add(Header("内嵌贴图"));
            void Map(string channel,TextureMap? tex)
            {
                string detail=tex==null?"未指定":$"{tex.Name}  ·  {tex.Width} × {tex.Height}";
                var row=Ui.Split((70,Ui.Text(channel,12,"#CDD4DF")),(0,Ui.Text(detail,12,"#A5AFBE")));
                row.Margin=new Thickness(12,5,12,5);items.Add(row);
            }
            Map("基础色",s.Albedo);Map("法线",s.Normal);Map("ORM",s.Orm);
            if(!saved.Slots.ContainsKey(current))
            {
                var cancel=ButtonFor("取消新增槽",()=>{material.Slots.Remove(current);Select(-1);});
                cancel.Margin=new Thickness(12,6,12,0);items.Add(cancel);
            }
        }
        info.Text=s==null?"基础参数作用于没有覆盖的槽位。选择材质槽可预览对应贴图。":"修改只影响此槽，内嵌贴图随材质一同保存。";
        QueueRender();
    }
    void QueueRender()
    {
        static byte Value(float v)=>(byte)Math.Clamp((int)MathF.Round(v*255),0,255);
        var t=Tint;
        swatch.Background=new SolidColorBrush(Color.FromRgb(Value(t.X),Value(t.Y),Value(t.Z)));
        hex.Text=$"#{Value(t.X):X2}{Value(t.Y):X2}{Value(t.Z):X2}";
        if(preview.Source==null){preview.Show(material,Slot);return;}
        if(queued)return;
        queued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>{queued=false;preview.Show(material,Slot);}));
    }
}

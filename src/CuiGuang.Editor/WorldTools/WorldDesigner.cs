using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed class WorldDesigner : UserControl
{
    enum Page { Ground, Plants, Spline, Blocks, Generate, Sky }
    readonly WorldMap map;
    readonly StackPanel tools = new();
    readonly TextBlock position = Text("X  0.0     Z  0.0     高度  0.0 m",Soft,11.5);
    readonly TextBlock stats = Text("",Soft);
    readonly TextBlock hint = Text("",Accent,12);
    readonly Button[] tabs = new Button[6];
    readonly List<State> past=[],future=[];
    int revision, nextRevision, saved;
    record State(WorldPlan Plan,ClimateComponent Sky,bool Enabled,WorldLine Draft,int Revision);
    WorldPlan Plan => map.Plan;
    ClimateComponent sky;
    bool useSky;
    int ground, foliage, line, block, rotate, density=6, steps=8, trees=120, cabins=4, seed;
    int dragIndex=-1;
    float relief=7,radius=2.6f,strength=.44f,scale=1,width=2,speed=3,level;
    Vector3 size = new(4,2.7f,.24f);
    Page page;
    Random random;
    Vector2? last;

    public WorldDesigner(string title,WorldAsset asset,Action<WorldAsset>? newScene, string mode="terrain")
    {
        Background=B(Dark); Foreground=B(Fg);
        HorizontalContentAlignment=HorizontalAlignment.Stretch;
        VerticalContentAlignment=VerticalAlignment.Stretch;
        var (initial, weather) = asset;
        initial.Validate();
        map=new(initial.Copy());
        seed=initial.Seed; random=new(seed);
        sky=(ClimateComponent?)weather?.Clone() ?? new();
        useSky=weather!=null;
        var grid=Tool("grid","切换 4 米网格",()=>{map.GridLines=!map.GridLines; map.InvalidateVisual();});
        var heading=Row(Icon("scene",Accent,21),Text("世界搭建",Fg,16,true).Margin(9,0,14),
            Text(title,Soft));
        var fresh=Btn("在新场景打开","使用草稿创建带主摄像机的新场景",()=>
        {
            try { newScene?.Invoke(Export()); }
            catch(Exception ex) { hint.Text=ex.Message; }
        });
        var top = Box(Docked(heading,newScene == null ? grid : Row(fresh,Line(),grid),stats.Margin(20,0)).Margin(16),Header,49);
        var switcher=new UniformGrid{Columns=3,Rows=2};
        string[] labels=["地形","植被","样条","白盒","生成","天气"];
        string[] keys=["scene","leaf","move","cube","sliders","sun"];
        for(int i=0;i<tabs.Length;i++)
        {
            int j=i;
            var button=Btn(Caption(keys[i],labels[i]),"",()=>SelectPage((Page)j));
            button.Height=36;
            tabs[i]=button;
            switcher.Children.Add(button.Margin(2,2));
        }
        var side=Box(Below(switcher.Margin(10,11,10,5),Scroll(tools.Margin(17,2,17,12))),Bg);
        side.Width=323;
        var mapCell=new Grid();
        mapCell.Children.Add(new Viewbox{Stretch=Stretch.Uniform, Child=map});
        var legend=Row(Text("俯视  /  48 × 48 m",Fg,12,true),Line(),Text("北  −Z     东  +X",Soft,11.5));
        var center=Below(Docked(legend,position,Text("")).Margin(0,0,0,10),mapCell);
        var root=new DockPanel();
        DockPanel.SetDock(top,Dock.Top); root.Children.Add(top);
        var bottom=Box(hint.Margin(15),Header,33);
        DockPanel.SetDock(bottom,Dock.Bottom); root.Children.Add(bottom);
        DockPanel.SetDock(side,Dock.Right); root.Children.Add(side);
        root.Children.Add(center.Margin(16,13,16,15));
        Content=root;
        map.MouseLeftButtonDown+=(_,e)=>Down(WorldMap.ToLocal(e.GetPosition(map)),e.ClickCount);
        map.MouseMove+=(_,e)=>Move(WorldMap.ToLocal(e.GetPosition(map)));
        map.MouseLeftButtonUp+=(_,_)=>map.ReleaseMouseCapture();
        map.LostMouseCapture+=(_,_)=>{last=null;dragIndex=-1;};
        map.MouseLeave+=(_,_)=>{if(!map.IsMouseCaptured){map.CursorAt=null;map.Ghost=null;map.InvalidateVisual();}};
        map.MouseRightButtonDown+=(_,e)=>Erase(WorldMap.ToLocal(e.GetPosition(map)));
        PreviewKeyDown+=(_,e)=>
        {
            if(e.Key==Key.Enter && page==Page.Spline) Finish();
            else if(e.Key==Key.Escape && map.Draft.Count>0) {Remember();map.Draft.Clear();Refresh();}
            else return;
            e.Handled=true;
        };
        SelectPage(mode switch { "foliage" => Page.Plants, "spline" => Page.Spline, "blocks" => Page.Blocks,
            _ => Page.Ground }); Refresh();
    }

    void Remember()
    {
        if(past.Count>=32) past.RemoveAt(0);
        past.Add(Snapshot());future.Clear();revision=++nextRevision;
    }
    WorldLine DraftLine()=>new((LineKind)line,[..map.Draft],width,
        (LineKind)line==LineKind.River ? map.RiverSpeed : speed);
    State Snapshot()=>new(Plan.Copy(),(ClimateComponent)sky.Clone(),useSky,DraftLine(),revision);
    void History(bool redoMode)
    {
        var source=redoMode?future:past;
        if(source.Count==0) return;
        (redoMode?past:future).Add(Snapshot());
        var state=source[^1];source.RemoveAt(source.Count-1);
        map.Plan=state.Plan;seed=Plan.Seed;random=new(seed);
        sky=state.Sky;useSky=state.Enabled;revision=state.Revision;
        map.Draft.Clear();
        if (state.Draft.Nodes.Length>0) RestoreDraft(state.Draft);
        SelectPage(page);Refresh(true);
    }
    void Refresh(bool surface=false)
    {
        if(surface) map.RefreshHeight(); else map.InvalidateVisual();
        stats.Text=$"植被  {Plan.Plants.Count}      路径  {Plan.Lines.Count}      建筑  {Plan.Blocks.Count}";
    }
    WorldAsset Export()
    {
        if (map.Draft.Count>0)
        {
            SelectPage(Page.Spline);
            throw new InvalidOperationException("还有未完成的线条，请完成或按 Esc 放弃。");
        }
        Plan.Validate();
        return new(Plan,useSky?sky:null);
    }
    public EditorPage Document(Action<WorldAsset>? apply=null)
    {
        void Save(string path)
        {
            var data=Export();
            if (path.Length>0) data.Save(path);
            else if (apply!=null) apply(data);
            else throw new InvalidOperationException("请指定世界草图的保存路径。");
            saved=revision;
        }
        return new(this,()=>revision!=saved,Save,undo:()=>History(false),redo:()=>History(true));
    }
    void TitleRow(string label) => tools.Children.Add(Text(label,Fg,13,true).Margin(0,15,0,8));
    void Note(string label)
    {
        var t=Text(label,Soft,12);t.TextWrapping=TextWrapping.Wrap;t.TextTrimming=TextTrimming.None;t.LineHeight=21;
        tools.Children.Add(t.Margin(0,11,0,2));
    }
    void Command(string label, Action run,bool primary=false)
    {
        var b=Btn(label,"",run);
        b.Background=B(primary?"#68432A":"#333840");b.Height=32;
        tools.Children.Add(b.Margin(0,6,0,1));
    }
    void Choice(string[] names, int selected,Action<int> set,int columns=2)
    {
        var options=new UniformGrid{ Columns=columns };
        for(int i=0;i<names.Length;i++)
        {
            int j=i;
            var button=Btn(names[j],"",()=>{set(j);SelectPage(page);Refresh();});
            bool active=i==selected;
            button.Background=B(active?Active:"#30343A");button.Foreground=B(active?Accent:Fg);
            button.Height=31;options.Children.Add(button.Margin(2,2));
        }
        tools.Children.Add(options);
    }
    void Range(string label,float value,float lo,float hi,float step,Action<float> set,bool changesData=false)
    {
        var number=Text(value.ToString("0.##"),Accent,12,true);
        var slider=new Slider{ Minimum=lo, Maximum=hi, Value=value, TickFrequency=step,IsSnapToTickEnabled=true };
        if(changesData)
        {
            slider.PreviewMouseLeftButtonDown+=(_,_)=>Remember();
            slider.PreviewKeyDown+=(_,e)=>{if(!e.IsRepeat)Remember();};
        }
        slider.ValueChanged+=(_,_)=>{number.Text=slider.Value.ToString("0.##");set((float)slider.Value);map.InvalidateVisual();};
        tools.Children.Add(Docked(Text(label,Soft),number,Text("")).Margin(1,11,1,1));
        tools.Children.Add(slider);
    }
    void SelectPage(Page next)
    {
        page=next;
        tools.Children.Clear();
        for(int i=0;i<tabs.Length;i++) Highlight(tabs[i],(int)next==i);
        map.Ghost=null;
        map.BrushRadius=page is Page.Ground or Page.Plants ? radius : 0;
        switch(page)
        {
            case Page.Ground:
                hint.Text="左键拖绘地形与地表材质  ·  右键取样高度";
                TitleRow("地形笔刷");
                Choice(["抬高","压低","平滑","整平","草皮","沙土","山石","积雪"],ground,i=>ground=i);
                Range("半径  /  m",radius,.5f,9,.1f,v=>radius=map.BrushRadius=v);
                Range("强度",strength,.05f,1,.01f,v=>strength=v);
                if(ground==(int)GroundTool.Level) Range("目标高度  /  m",level,-32,32,.1f,v=>level=v);
                TitleRow("生成地表网格");
                Choice(["开启","仅生成物件"],Plan.IncludeTerrain?0:1,i=>{Remember();Plan.IncludeTerrain=i==0;});
                Note("每格 4 米，等高线间隔 1 米。草皮、沙土、山石和积雪以顶点颜色混合。");
                break;
            case Page.Plants:
                hint.Text="左键拖动种植  ·  右键擦除范围内的植被";
                TitleRow("植被笔刷");
                Choice(["松树","草丛","擦除"],foliage,i=>foliage=i,3);
                Range("半径  /  m",radius,.5f,9,.1f,v=>radius=map.BrushRadius=v);
                if(foliage<2)
                {
                    Range("每次播种数量",density,1,32,1,v=>density=(int)v);
                    Range("基础大小",scale,.3f,2.5f,.1f,v=>scale=v);
                }
                Note("每株随机旋转，大小浮动 ±28%。自动避开深洼和过近的同类植株，每张草图最多 2500 株。");
                Command("清空植被",()=>{Remember();Plan.Plants.Clear();Refresh();});
                break;
            case Page.Spline:
                hint.Text="单击添加节点  ·  拖动编辑  ·  右键退点  ·  Enter 完成";
                TitleRow("样条类型");
                Choice(["道路","河流","围栏","移动路径"],line,i=>{line=i;if(i==2)width=1.2f;});
                map.Tool=(LineKind)line;map.LineWidth=width;
                if (line==3) Range("巡游速度  /  m·s⁻¹",speed,.1f,15,.1f,v=>speed=v);
                else Range(line==2?"围栏高度  /  m":"线宽  /  m",width,.2f,8,.1f,v=>width=map.LineWidth=v);
                if (map.Tool==LineKind.River)
                    Range("流速  /  m·s⁻¹",map.RiverSpeed,-50,50,.1f,v=>map.RiverSpeed=v);
                Command("完成线条   Enter",Finish,true);
                Command("编辑最后一条",EditLast);
                Command("放弃当前线条   Esc",()=>{Remember();map.Draft.Clear();Refresh();});
                Note(map.Tool==LineKind.River
                    ? "至少放置两个点。箭头显示水流方向，正值沿绘制方向，负值逆向。流速为 0 时水流停止。"
                    : "至少放置两个点。移动路径会生成一颗往返运行的光球，进入预览后可以看到。");
                break;
            case Page.Blocks:
                hint.Text="单击放置  ·  右键移除附近的建筑";
                TitleRow("白盒搭建");
                Choice(["墙体","楼梯","房间","谷仓"],block,i=>
                {
                    block=i;size=i switch {0=>new(4,2.7f,.24f),1=>new(2,1.6f,4),_=>new(4,2.8f,4)};
                });
                Range("宽度  /  m",size.X,.5f,14,.1f,v=>size.X=v);
                Range("高度  /  m",size.Y,.2f,9,.1f,v=>size.Y=v);
                Range("深度  /  m",size.Z,.1f,14,.1f,v=>size.Z=v);
                if (block==1) Range("踏步数量",steps,2,24,1,v=>steps=(int)v);
                Range("朝向  /  °",rotate,-180,180,15,v=>rotate=(int)v);
                Note("墙体、地面和踏步自带静态碰撞体。生成后可以在层级中调整每个部件。");
                break;
            case Page.Generate:
                hint.Text="种子相同，参数相同，生成结果相同";
                TitleRow("程序化生成  ·  松风谷");
                Range("种子",seed,0,9999,1,v=>seed=(int)v);
                Range("山地起伏  /  m",relief,0,15,.5f,v=>relief=v);
                Range("松树上限",trees,0,350,1,v=>trees=(int)v);
                Range("谷仓数量",cabins,0,8,1,v=>cabins=(int)v);
                Command("按参数生成",Generate,true);
                Command("更换种子并生成",()=>{seed=Random.Shared.Next(10000);Generate();});
                Command("清空草图",()=>{Remember();map.Plan=new();map.Draft.Clear();Refresh(true);});
                Note("生成会替换当前草图。可按 Ctrl+Z 撤销，也可以在生成后继续画地形、植物和路径。");
                break;
            case Page.Sky:
                hint.Text="天气和日照在游戏预览或独立运行时生效";
                TitleRow("昼夜天气");
                Choice(["启用","关闭"],useSky?0:1,i=>{Remember();useSky=i==0;});
                if (useSky)
                {
                    TitleRow("天空");
                    Choice(Enum.GetNames<SkyWeather>().Select(SceneComponentField.Option).ToArray(),(int)sky.Weather,i=>{Remember();sky.Weather=(SkyWeather)i;});
                    Range("天气强度",sky.Density,0,1,.01f,v=>sky.Density=v,true);
                    Range("风速",sky.Wind,-5,5,.1f,v=>sky.Wind=v,true);
                    TitleRow("立体云层");
                    Choice(["开启","关闭"],sky.Clouds?0:1,i=>{Remember();sky.Clouds=i==0;});
                    TitleRow("日照");
                    Choice(["昼夜循环","保留布光"],sky.DriveSun?0:1,i=>{Remember();sky.DriveSun=i==0;});
                    if (sky.DriveSun)
                    {
                        Range("起始时间  /  时",sky.Hour,0,23.9f,.1f,v=>sky.Hour=v,true);
                        Range("一天时长  /  秒",sky.DaySeconds,0,900,5,v=>sky.DaySeconds=v,true);
                    }
                }
                Note("开启昼夜循环后，运行时会按时刻调整全场景日照。一天时长设为 0 可固定时刻。雷雨模式含短暂闪光。");
                break;
        }
        map.InvalidateVisual();
    }

    void Generate()
    {
        Remember();map.Plan=WorldPlan.Generate(seed,relief,trees,cabins);random=new(seed);
        map.Draft.Clear();SelectPage(Page.Generate);Refresh(true);
    }
    void EditLast()
    {
        if (Plan.Lines.Count==0 || map.Draft.Count>0) {hint.Text="请先完成当前线条，且草图中需已有路径。";return;}
        Remember(); var curve=Plan.Lines[^1];Plan.Lines.RemoveAt(Plan.Lines.Count-1);
        RestoreDraft(curve);SelectPage(Page.Spline);Refresh();
    }
    void RestoreDraft(WorldLine curve)
    {
        line=(int)curve.Kind;width=curve.Width;
        if (curve.Kind==LineKind.River) map.RiverSpeed=curve.Speed;
        else speed=curve.Speed;
        map.Draft.AddRange(curve.Nodes);
    }
    void Finish()
    {
        if (Plan.Lines.Count>=64) { hint.Text="每张草图最多 64 条路径。";return; }
        if(map.Draft.Count<2 || WorldPlan.PathSamples([..map.Draft]).Length<2)
        {hint.Text="至少放置两个不同的点。";return;}
        Remember();Plan.Lines.Add(DraftLine());map.Draft.Clear();
        SelectPage(Page.Spline);Refresh();
    }
    void Dab(Vector2 p,bool erase=false)
    {
        if (page==Page.Ground) Plan.Brush((GroundTool)ground,p,radius,strength,level);
        else if (erase || foliage==2) Plan.Plants.RemoveAll(item=>Vector2.Distance(item.At,p)<=radius);
        else Plan.Scatter((Foliage)foliage,p,radius,density,scale,random);
    }
    WorldBlock BlockAt(Vector2 p)=>new((BlockKind)block,p,size,rotate,steps);
    void Down(Vector2 p,int clicks)
    {
        if(page is Page.Generate or Page.Sky) return;
        if(page==Page.Spline && clicks==2) {Finish();return;}
        Remember();
        if(page==Page.Spline)
        {
            dragIndex=map.Draft.FindIndex(q=>Vector2.Distance(q,p)<.52f);
            if(dragIndex<0 && map.Draft.Count<96)
            {
                dragIndex=map.Draft.Count;map.Draft.Add(p);
            }
            if(dragIndex>=0) map.CaptureMouse();
        }
        else if(page==Page.Blocks)
        {
            if(Plan.Blocks.Count<200) Plan.Blocks.Add(BlockAt(p));
            else hint.Text="每张草图最多 200 座建筑。";
        }
        else
        {
            map.CaptureMouse();last=p;Dab(p);
        }
        Refresh(page==Page.Ground);
    }
    void Move(Vector2 p)
    {
        map.CursorAt=p;
        map.Ghost=page==Page.Blocks?BlockAt(p):null;
        position.Text=$"X  {p.X:0.0}     Z  {p.Y:0.0}     高度  {Plan.Height(p):0.0} m";
        if(map.IsMouseCaptured && dragIndex>=0 && dragIndex<map.Draft.Count) map.Draft[dragIndex]=p;
        else if (map.IsMouseCaptured && last is { } from && page is Page.Ground or Page.Plants)
        {
            float step=Math.Max(.12f,radius*(page==Page.Ground?.17f:.35f));
            var distance=Vector2.Distance(from,p);
            if(distance>=step)
            {
                var delta=(p-from)*(step/distance);
                for(int i=1;i<=distance/step;i++) {last=from+i*delta;Dab(last.Value);}
                Refresh(page==Page.Ground);
            }
        }
        map.InvalidateVisual();
    }
    void Erase(Vector2 p)
    {
        if(page==Page.Ground) { level=Plan.Height(p);ground=(int)GroundTool.Level;SelectPage(page);return; }
        if(page==Page.Spline && map.Draft.Count>0) {Remember();map.Draft.RemoveAt(map.Draft.Count-1);}
        if(page==Page.Plants) {Remember();Dab(p,true);}
        if(page==Page.Blocks)
        {
            var closest=Plan.Blocks.MinBy(b=>Vector2.DistanceSquared(b.At,p));
            if(closest!=null && Vector2.Distance(closest.At,p)<Math.Max(1,closest.Size.Length()*.5f))
            {Remember();Plan.Blocks.Remove(closest);}
        }
        Refresh();
    }
    public void CheckTools()
    {
        if (Content is not FrameworkElement root) throw new InvalidOperationException("缺少世界面板。");
        foreach(Page item in Enum.GetValues<Page>())
        {
            SelectPage(item);root.Measure(new Size(970,735));root.Arrange(new Rect(0,0,970,735));root.UpdateLayout();
            if (map.ActualWidth<=0 || tools.Children.Count<2) throw new InvalidOperationException("世界面板布局异常。");
        }
        Generate();var count=Plan.Lines.Count;
        SelectPage(Page.Spline);map.Draft.AddRange([new(-2,0),new(0,2),new(3,3)]);Finish();
        if(Plan.Lines.Count!=count+1) throw new InvalidOperationException("样条创建失败。");
        History(false);
        if(Plan.Lines.Count!=count || map.Draft.Count!=3) throw new InvalidOperationException("草图撤销失败。");
        History(true);
        if(Plan.Lines.Count!=count+1) throw new InvalidOperationException("草图重做失败。");
        EditLast();line=(int)LineKind.River;SelectPage(Page.Spline);
        tools.Children.OfType<Slider>().Last().Value=-2.5;
        Finish();
        if (Plan.Lines[^1] is not {Kind:LineKind.River, Speed:-2.5f} || speed<=0)
            throw new InvalidOperationException("河流速度或巡游速度错误。");
        map.RiverSpeed=0;
        EditLast();
        if (map.RiverSpeed!=-2.5f) throw new InvalidOperationException("重新编辑时未恢复河流速度。");
        Finish();
        SelectPage(Page.Blocks);Down(default,1);Erase(default);
        SelectPage(Page.Ground);Dab(default);
        var sample=WorldBuilder.CreateScene(Plan,sky);
        if(sample.Objects.Count<10 || sample.Objects.All(o=>o.Get<WorldKitComponent>()==null))
            throw new InvalidOperationException("世界生成失败。");
    }
}

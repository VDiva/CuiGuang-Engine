using System.Globalization;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CuiGuang.Editor;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    const string PanelBg="#21252B", Head="#191D22", Blue="#87C2FF";
    readonly StackPanel actions=new(), inspector=new();
    readonly TextBlock status=Text(""),stats=Text("",Soft),sceneTitle=Text("",Fg,13,true);
    readonly TextBlock tick=Text("",Blue,13,true);
    readonly List<Button> tabs=[];
    ScrollViewer leftScroll=null!, rightScroll=null!;
    Border timelinePanel=null!;
    readonly Canvas timeline=new() { Height=50, Background=B("#181C22"), ClipToBounds=true };
    Button play=null!,back=null!,forward=null!,save=null!,saveAs=null!;
    TextBox? frameInput;
    TextBlock? angles;

    Button Command(string label,string icon,Action action,bool on=false,string? tip=null)
    {
        var button=Btn(icon.Length==0 ? Text(label,on?"#F5FAFF":Fg) : Caption(icon,label,on?"#F5FAFF":Fg),
            tip??label,()=> Guard(action));
        button.Height=30;
        button.Background=B(on ? Active : "#30363F");
        button.Margin=new(2);
        button.Focusable=false;
        return button;
    }
    static TextBlock Note(string text)
    {
        var label=Text(text,"#ADB8C5",12);
        label.TextWrapping=TextWrapping.Wrap;
        label.LineHeight=20;
        return label.Margin(4,7);
    }
    static void Section(StackPanel panel,string label)
    {
        panel.Children.Add(Text(label,"#D8E3EE",12.5,true).Margin(4,13,2,7));
    }
    static void Duo(StackPanel p,Button first,Button second)
    {
        var row=new UniformGrid {Columns=2};
        row.Children.Add(first);row.Children.Add(second);
        p.Children.Add(row);
    }
    Button Wrap(string label,Action action,bool on=false)=>Command(label,"",action,on);

    void Build()
    {
        var d=new DockPanel();
        Content=d;
        void Bar(UIElement bar,Dock position) {DockPanel.SetDock(bar,position);d.Children.Add(bar);}
        var commands=Row(Caption("cube","模型工作台",Blue).Margin(8),Line(),
            Command("新建","plus",()=> { if(MayDiscard()) Replace(new(),"新模型"); }),
            Command("打开","folder",Open,false,"打开 GLB、glTF、OBJ 或 FBX   Ctrl+O"),
            save=Command("保存 GLB","save",()=>_=Save(),true,"Ctrl+S"),
            saveAs=Wrap("另存 GLB",()=>_=Save(choose:true)),Line(),
            Wrap("导出 OBJ",()=>_=Save("obj")),Wrap("导出 FBX",()=>_=Save("fbx")),
            Wrap("在 Blender 中继续",()=>_=Save(continueInBlender:true)),Line(),
            Text("示例",Soft).Margin(4), Wrap("机器人",OpenRobot),
            Wrap("机械臂",()=>{if(MayDiscard()){Replace(Demo(),"机械臂"); SetStage(Stage.Pose);}}));
        back=Tool("undo","撤销   Ctrl+Z",()=>Guard(()=>History(false)));
        forward=Tool("redo","重做   Ctrl+Y",()=>Guard(()=>History(true)));
        Bar(Box(Docked(commands,Row(back,forward).Margin(9),new Border()),Head,46),Dock.Top);

        var modes=Row();
        string[] labels=["网格建模","造型","雕刻","材质","骨骼绑定","权重绘制","关键帧动画"];
        string[] symbols=["cube","sphere","hand","material","tree","sliders","clock"];
        for(int i=0;i<labels.Length;i++)
        {
            var mode=(Stage)i;
            var tab=Command(labels[i],symbols[i],()=>SetStage(mode));
            tabs.Add(tab);
            modes.Children.Add(tab);
        }
        var views=Row(Wrap("正视",()=>Look(0,0)), Wrap("侧视",()=>Look(1.5708f,0)),Wrap("后视",()=>Look(MathF.PI,0)),Wrap("顶视",()=>Look(0,1.569f)),
            Wrap("斜视",()=>Look(.60f,.32f)),Tool("target","聚焦全部   F",view.Fit));
        Bar(Box(Docked(modes,views,new Border()).Margin(8,0),PanelBg,43),Dock.Top);
        Bar(Box(Docked(null,stats.Margin(10,0),status.Margin(12,0)),Head,30),Dock.Bottom);
        play=Command("播放","play",TogglePlay);
        tick.Width=93;
        var transport=Row(play,Wrap("上一帧",()=>Scrub(frame-1)),Wrap("下一帧",()=>Scrub(frame+1)),Line(),tick,
            Wrap("上一关键帧",()=>Jump(false)),Wrap("下一关键帧",()=>Jump(true)),Line(),
            Command("插帧   I","plus",InsertKey),Command("删帧","trash",RemoveKey));
        timeline.SizeChanged+=(_,_)=>UpdateTimeline();
        void ClickTime(MouseEventArgs e)
        {
            if(timeline.ActualWidth<=32) return;
            Scrub((int)Math.Round((e.GetPosition(timeline).X-16)/(timeline.ActualWidth-32)*endFrame));
        }
        timeline.MouseLeftButtonDown+=(_,e)=> {timeline.CaptureMouse();Guard(()=>ClickTime(e));};
        timeline.MouseMove+=(_,e)=> { if(timeline.IsMouseCaptured) Guard(()=>ClickTime(e)); };
        timeline.MouseLeftButtonUp+=(_,_)=>timeline.ReleaseMouseCapture();
        Bar(timelinePanel=Box(Below(transport.Margin(9,4),timeline),PanelBg,89),Dock.Bottom);
        Bar(new Border { Width=180,Background=B(PanelBg),Child=leftScroll=Scroll(actions.Margin(8,2,8,12)) },Dock.Left);
        Bar(new Border { Width=250,Background=B(PanelBg),Child=rightScroll=Scroll(inspector.Margin(11,2,11,15)) },Dock.Right);
        var central=new Grid();
        central.Children.Add(view);
        var caption=new Border {Background=B("#B91E242B"),CornerRadius=new(4),Margin=new(12),
            Child=sceneTitle.Margin(10,6),IsHitTestVisible=false,HorizontalAlignment=HorizontalAlignment.Left,
            VerticalAlignment=VerticalAlignment.Top};
        central.Children.Add(caption);
        d.Children.Add(central);
    }

    void Look(float yaw,float pitch) {view.Yaw=yaw;view.Pitch=pitch;view.Camera();}
    void SetStage(Stage mode)
    {
        Stop();
        stage=mode;
        drawingBone=false;
        if(!SelectsFaces) view.SelectFace(-1);
        if(stage!=Stage.Mesh) { view.Vertex=-1; pointMode=false; }
        if(stage==Stage.Material && view.Face>=0) activeSlot=model.FaceMaterials[view.Face];
        if(stage==Stage.Shape) view.PartMode=true;
        leftScroll.ScrollToTop();rightScroll.ScrollToTop();
        if(view.Bone<0 && model.Bones.Count>0) view.Bone=0;
        Refresh();
        Tell(stage switch
        {
            Stage.Mesh=>"拖动选中面或顶点  ·  E 挤出  ·  X / Y / Z 限制轴向",
            Stage.Shape=>"左侧创建曲面部件  ·  在视口选择部件后可倒圆角、镜像或阵列",
            Stage.Material=>"点选网格查看材质  ·  新建材质可单独为选区上色  ·  点击色块打开色盘",
            Stage.Sculpt=>"按住左键雕刻  ·  Ctrl 反向  ·  Shift 平滑  ·  [ ] 改变半径",
            Stage.Rig=>"选择「绘制骨链」后拖动鼠标创建骨骼，完成后使用自动权重。",
            Stage.Weight=>"蓝色表示权重低，红色表示权重高。左键增加，Ctrl 减少。",
            _=>"拖动骨骼自动记录旋转  ·  I 插入姿态  ·  空格播放"
        });
    }

    void Range(StackPanel p,string label,double value,double min,double max,Action<double> set)
    {
        var n=Text(value.ToString("0.00"),Blue);
        p.Children.Add(Docked(null,n,Text(label,Soft)).Margin(4,7,4,1));
        var s=new Slider {Minimum=min,Maximum=max,Value=value,Height=24,IsMoveToPointEnabled=true};
        s.ValueChanged+=(_,_)=> {set(s.Value);n.Text=s.Value.ToString("0.00");};
        p.Children.Add(s.Margin(3,0));
    }
    static TextBox Field(string value)=>new() {Text=value,Height=27,Margin=new(2),VerticalContentAlignment=VerticalAlignment.Center};
    void VectorEditor(string title,Vector3 initial,Action<Vector3> apply)
    {
        Section(inspector,title);
        var row=new UniformGrid {Columns=3};
        var xyz=new TextBox[3];
        for(int i=0;i<3;i++)
        {
            var box=xyz[i]=Field(initial[i].ToString("0.####",CultureInfo.InvariantCulture));
            box.ToolTip="XYZ"[i].ToString();
            row.Children.Add(Below(Text(box.ToolTip.ToString()!,new[]{"#FB858C","#8BD896","#8FBFFF"}[i],11).Margin(4,0),box));
        }
        inspector.Children.Add(row);
        void CommitFields()
        {
            float Get(int i)=>float.TryParse(xyz[i].Text,NumberStyles.Float,CultureInfo.InvariantCulture,out float val) &&
                float.IsFinite(val)?val:throw new InvalidDataException("请填写有效数值。");
            apply(new(Get(0),Get(1),Get(2)));
        }
        foreach(var box in xyz) box.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Guard(CommitFields);}};
        inspector.Children.Add(Wrap("应用"+title,CommitFields));
    }

    void RefreshPanel()
    {
        Title=$"{(Modified?"* ":"")}{stem}{(EditingFbx?".fbx":"")}    /    淬光 Studio · 模型工作台";
        save.Content=Caption("save",EditingFbx?"保存 FBX":"保存 GLB","#F5FAFF");
        saveAs.Content=Text(EditingFbx?"另存 GLB":"另存为",Fg);
        sceneTitle.Text=stem+"    /    "+new[]{"网格","造型","雕刻","材质","骨架","权重","姿态"}[(int)stage];
        stats.Text=$"{model.Vertices.Count:N0} 顶点     {model.FaceCount:N0} 三角形     {model.Bones.Count} 骨骼     {model.Keys.Count} 关键帧";
        back.IsEnabled=undo.Count>0;
        forward.IsEnabled=redo.Count>0;
        timelinePanel.Visibility=model.Bones.Count!=0 || stage is Stage.Rig or Stage.Weight or Stage.Pose
            ? Visibility.Visible : Visibility.Collapsed;
        for(int i=0;i<tabs.Count;i++) Highlight(tabs[i],(int)stage==i);
        actions.Children.Clear();inspector.Children.Clear();frameInput=null;angles=null;
        if(stage==Stage.Shape) ShapePanel();
        if(stage==Stage.Material) MaterialPanel();
        if(stage==Stage.Mesh)
        {
            Section(actions,"添加网格");
            foreach(var (kind,name,icon) in new[]{("cube","立方体","cube"),("sphere","球体","sphere"),
                ("cylinder","圆柱体","material"),("plane","平面","grid")})
                actions.Children.Add(Command(name,icon,()=>AddShape(kind)));
            actions.Children.Add(Command("圆角与曲管","sphere",()=>SetStage(Stage.Shape)));
            Section(actions,"编辑");
            var selection=new UniformGrid { Columns=3 };
            selection.Children.Add(Wrap("面",()=>ChooseSelection(),!pointMode && !view.PartMode));
            selection.Children.Add(Wrap("顶点",()=>ChooseSelection(points:true),pointMode));
            selection.Children.Add(Wrap("部件",()=>ChooseSelection(parts:true),view.PartMode));
            actions.Children.Add(selection);
            if(!view.PartMode && !pointMode) actions.Children.Add(Command("挤出面   E","plus",Extrude));
            if(!pointMode) actions.Children.Add(Command(view.PartMode?"删除部件":"删除面","trash",DeleteFace));
            actions.Children.Add(Command("细分网格","grid",Subdivide));
            actions.Children.Add(Command("平滑细分","sphere",SmoothSelection));
            actions.Children.Add(Command("编辑材质","material",()=>SetStage(Stage.Material)));
            Section(inspector,view.Vertex>=0?$"顶点  {view.Vertex}":view.Face<0?"网格工具":view.PartMode?"连通部件":$"面  {view.Face}");
            var axes=new UniformGrid {Columns=4};
            for(int i=0;i<4;i++)
            {
                int selectedAxis=i;
                axes.Children.Add(Wrap(new[]{"自由","X","Y","Z"}[i],()=>SetAxis(selectedAxis),axis==i));
            }
            inspector.Children.Add(axes);
            if(!view.PartMode && !pointMode)
            {
                Range(inspector,"挤出距离",extrusion,-3,3,v=>extrusion=v);
                InsetPanel();
            }
            if(view.PartMode) inspector.Children.Add(Wrap("圆角、镜像与阵列",()=>SetStage(Stage.Shape)));
            if(view.PartMode && model.Bones.Count!=0)
            {
                var bones=new ComboBox {ItemsSource=model.Bones.Select(b=>b.Name).ToArray(),
                    SelectedIndex=Math.Max(0,view.Bone),Height=28,Margin=new(2,8,2,2)};
                inspector.Children.Add(bones);
                inspector.Children.Add(Wrap("绑定选中部件到此骨",()=>Edit(()=>
                {
                    if(view.Face<0) throw new InvalidOperationException("请在视口选中部件。");
                    model.BindPart(view.Face,bones.SelectedIndex);
                    view.Bone=bones.SelectedIndex;
                },"部件已刚性绑定到所选骨骼。")));
            }
            VectorEditor("位移",Vector3.Zero,v=>Edit(()=>Translate(v),"已应用位移。"));
            if(view.Vertex<0)
            {
                VectorEditor("缩放",Vector3.One,v=>Edit(()=>Transform(v,false),"已应用缩放。"));
                VectorEditor("旋转（度）",Vector3.Zero,v=>Edit(()=>Transform(v,true),"已应用旋转。"));
            }
            inspector.Children.Add(Note("点击空白处取消选择。无选择时，数值变换作用于全部网格。"));
        }
        if(stage==Stage.Sculpt || stage==Stage.Weight)
        {
            Section(actions,stage==Stage.Sculpt?"雕刻笔刷":"权重");
            if(stage==Stage.Sculpt)
            {
                foreach(var (mode,name,icon) in new[]{("draw","堆积","hand"),("inflate","膨胀","sphere"),("smooth","平滑","water")})
                    actions.Children.Add(Command(name,icon,()=>{brush=mode; RefreshPanel();},brush==mode));
                actions.Children.Add(Command("细分网格","grid",Subdivide));
                actions.Children.Add(Note("笔刷只作用于半径内的顶点。先细分粗糙的网格。"));
            }
            else WeightTools();
            Section(inspector,"笔刷设置");
            if(stage==Stage.Sculpt)
                inspector.Children.Add(Wrap("X 轴对称",()=>{mirrorX=!mirrorX;RefreshPanel();},mirrorX));
            Range(inspector,"半径",radius,.01,Math.Max(3,view.Span*.7),v=> {radius=v;view.Radius=v;view.Overlay();});
            Range(inspector,"力度",power,.01,1,v=>power=v);
            inspector.Children.Add(Note(stage==Stage.Sculpt?"左键绘制，Ctrl 反向，Shift 临时平滑。":"选择骨骼后绘制权重。每个顶点保留两个骨骼影响。"));
        }
        if(stage==Stage.Rig)
        {
            Section(actions,"编辑骨架");
            actions.Children.Add(Command("选择骨骼","pointer",()=>{drawingBone=false;RefreshPanel();},!drawingBone));
            actions.Children.Add(Command("绘制骨链","plus",()=>{drawingBone=true;RefreshPanel();},drawingBone));
            actions.Children.Add(Wrap("新建根骨",()=>{view.Bone=-1;drawingBone=true;RefreshPanel();view.Overlay();}));
            actions.Children.Add(Wrap("快速双骨",QuickRig));
            WeightTools();
            actions.Children.Add(Note("先用正视图拖出第一根骨骼，再拖出子骨骼。选中父骨后从它的末端接续。"));
        }
        if(stage==Stage.Pose)
        {
            Section(actions,"关键帧");
            actions.Children.Add(Command("插入姿态   I","plus",InsertKey));
            actions.Children.Add(Command("删除关键帧","trash",RemoveKey));
            actions.Children.Add(Wrap("复制姿态",()=>{clipboard=model.Sample(frame);Tell("已复制当前姿态。");}));
            actions.Children.Add(Wrap("粘贴姿态",()=>Edit(()=>model.SetKey(frame,clipboard??throw new InvalidOperationException("请先复制姿态。")),"已粘贴姿态。")));
            actions.Children.Add(Wrap("恢复静止姿态",()=>Edit(()=>model.SetKey(frame,Enumerable.Repeat(Quaternion.Identity,model.Bones.Count).ToArray()),"已设置静止姿态帧。")));
            Section(actions,"时间范围");
            frameInput=Field(frame.ToString());
            var end=Field(endFrame.ToString());
            var fps=Field(model.Fps.ToString());
            foreach(var (box,label) in new[]{(frameInput,"当前帧"),(end,"结束帧"),(fps,"帧率")})
                actions.Children.Add(Docked(Text(label,Soft).Margin(4,0),null,box));
            actions.Children.Add(Wrap("应用时间",()=>
            {
                if(!int.TryParse(frameInput.Text,out var f) || !int.TryParse(end.Text,out var n) ||
                    !int.TryParse(fps.Text,out var rate) || n<Math.Max(1,model.Keys.Keys.LastOrDefault()) ||
                    n>ModelDocument.MaxFrame || f<0 || f>n || rate is <1 or >240)
                    throw new InvalidDataException("帧范围需要包含全部关键帧，帧率为 1 至 240。");
                endFrame=n; Scrub(f);
                if(rate!=model.Fps) Edit(()=>model.Fps=rate,"已更新帧率。");
            }));
        }
        if(stage is Stage.Rig or Stage.Weight or Stage.Pose) BonesPanel();
        Section(actions,"显示");
        EnginePanel();
        Duo(actions,Wrap("线框",()=>{view.Wire=!view.Wire;Refresh();},view.Wire),
            Wrap("平滑",()=>{smooth=!smooth;Refresh();},smooth || stage==Stage.Sculpt));
        SkyPanel();
        if(stage is Stage.Mesh or Stage.Shape) ReferencePanel();
        UpdateTimeline();
    }

    void WeightTools()
    {
        actions.Children.Add(Wrap("自动权重",()=>Edit(model.AutoWeights,"已按骨段距离分配权重。")));
        actions.Children.Add(Wrap("整模绑定到当前骨",()=>Edit(()=>model.BindRigid(view.Bone),"全部顶点已绑定。")));
    }
    void BonesPanel()
    {
        Section(inspector,"骨骼层级");
        if(model.Bones.Count==0)
        {
            inspector.Children.Add(Note("尚未建立骨架。进入骨骼绑定模式绘制骨链，或创建快速双骨。"));
            inspector.Children.Add(Wrap("进入骨骼绑定",()=>SetStage(Stage.Rig)));
            return;
        }
        var list=new ListBox {MaxHeight=180,Margin=new(2)};
        for(int i=0;i<model.Bones.Count;i++)
        {
            var b=model.Bones[i];
            int depth=0;
            for(int j=b.Parent;j>=0;j=model.Bones[j].Parent)depth++;
            list.Items.Add(new string(' ',Math.Min(depth,8)*3)+(depth==0?"◇  ":"└  ")+b.Name);
        }
        list.SelectedIndex=view.Bone;
        list.SelectionChanged+=(_,_)=> { if(list.SelectedIndex>=0) ChooseBone(list.SelectedIndex); };
        inspector.Children.Add(list);
        if(view.Bone<0) return;
        var bone=model.Bones[view.Bone];
        if(stage==Stage.Rig)
        {
            var rename=Field(bone.Name);
            inspector.Children.Add(Docked(null,Wrap("改名",()=>Edit(()=>
            {
                string name=rename.Text.Trim();
                if(name.Length is 0 or >96 || model.Bones.Any(b=>b!=bone && b.Name==name)) throw new InvalidDataException("请填写未使用的骨名。");
                model.Bones[view.Bone]=bone with {Name=name};
            },"已更新骨名。")),rename));
            VectorEditor("骨头位置",bone.Head,v=>Edit(()=>model.Bones[view.Bone]=bone with {Head=v},"已修改骨头。"));
            VectorEditor("骨尾位置",bone.Tail,v=>Edit(()=>model.Bones[view.Bone]=bone with {Tail=v},"已修改骨尾。"));
        }
        if(stage==Stage.Pose)
        {
            angles=Text("",Blue);
            inspector.Children.Add(angles.Margin(4,8));
            VectorEditor("增量旋转（度）",Vector3.Zero,v=>Edit(()=>RotateBone(v),"已记录骨骼旋转。"));
            inspector.Children.Add(Note("在视口拖动骨骼绕局部 Z 轴旋转并自动插帧。拖动底部时间轴预览插值。"));
        }
    }
}

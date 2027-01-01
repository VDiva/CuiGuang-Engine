using System.IO;
using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using CuiGuang.Core;
using CuiGuang.Rendering;
using static CuiGuang.PlayKit.Ui;

namespace CuiGuang.PlayKit;

internal sealed class Workshop : UserControl,IDisposable
{
    Options settings=null!;
    public Options Settings {get=>settings;set{settings=value;Audio.Mix=value;}}
    public SpatialBus Audio {get;}=new();
    public int Frames {get;private set;}
    public string Status=>status.Text;
    readonly bool check;
    readonly bool player;
    readonly bool document;
    public bool IsDirty { get; private set; }
    public Func<bool>? CanPlay { get; set; }
    bool menu;
    bool retryHeld;
    public Action? OpenSettings { get; set; }
    readonly Grid stage=new(){ClipToBounds=true,Focusable=true,Background=Ink("#0B1722")};
    readonly Image view=new(){Stretch=Stretch.Fill};
    readonly GameSurface surface=new();
    readonly Effects.SceneFx trail=new();
    readonly Atlas mini=new(){Width=196,Height=157,Margin=new Thickness(16),HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Top,IsHitTestVisible=false};
    readonly Atlas atlas=new(){Full=true,Visibility=Visibility.Collapsed,Margin=new Thickness(12)};
    readonly TextBlock goal=Text("",16,"#FFF0B7",true),lives=Text("",14,"#8EF4D8");
    readonly TextBlock note=Text("",16,"#FFFFFF",true),status=Text("",12,"#88A5BD"),hint=Text("",13,"#C5D7E6"),heading=Text("",18,"#E6F1F6",true);
    readonly StackPanel list=new();
    readonly TextBox seed=new(){Text="2718",Padding=new Thickness(7),Margin=new Thickness(2),VerticalContentAlignment=VerticalAlignment.Center,FontSize=15};
    readonly ComboBox dimensions=new(){ItemsSource=new[]{"紧凑  4 × 4","标准  6 × 5","大型  8 × 7"},SelectedIndex=1,Margin=new Thickness(2),Padding=new Thickness(6)};
    readonly ComboBox floors=new(){ItemsSource=new[]{"1 层","2 层","3 层","4 层","5 层"},SelectedIndex=2,Margin=new Thickness(2),Padding=new Thickness(6)};
    readonly ProgressBar bar=new(){Height=3,Maximum=1,Foreground=Ink("#5FE6C7"),Background=Ink("#203345"),BorderThickness=new Thickness(0)};
    readonly Button pause;
    readonly Border toast;
    readonly InputRouter input=new();
    readonly FlyCamera camera=new();
    readonly Stopwatch watch=new();
    readonly float[] pickup=SpatialBus.Cue(false),impact=SpatialBus.Cue(true);
    readonly StackPanel summary=new();
    readonly Border finish;
    Renderer? renderer;
    WriteableBitmap? frame;
    byte[] pixels=[];
    Campaign campaign=new();
    Expedition? run;
    GameObject? cam,sun;
    int current;
    double previous,nextMap;
    bool busy,disposed;
    readonly List<Button> levelBtns=[];
    public Workshop(Options o,bool testing,bool playerMode=false,bool documentMode=false)
    {
        Settings=o;check=testing;player=playerMode;document=documentMode;
        var root=new DockPanel();Content=root;
        var tools=new StackPanel();
        void Label(string caption)
        {
            var t=Text(caption,13,"#8DAEC2",true);t.Margin=new Thickness(3,15,0,6);tools.Children.Add(t);
        }
        tools.Children.Add(Text(document?"关卡集":"星钥回廊",24,"#E4F4F6",true));
        tools.Children.Add(Text(document?"点击视口开始试玩，移开焦点暂停":"多场景冒险    /    3D 地牢",13,"#6ACDBF"));
        Label("生成种子");tools.Children.Add(Split((0,seed),(-1,Btn("换一组",()=>seed.Text=Random.Shared.Next(1000,999999).ToString()))));
        tools.Children.Add(Split((0,dimensions),(74,floors)));
        tools.Children.Add(Btn("生成并试玩",()=> _=Generate(),true));
        Label("关卡    /    单击切换");tools.Children.Add(list);
        tools.Children.Add(Split((0,Btn("追加场景",()=>Import(false))),(0,Btn("叠加场景",()=>Import(true)))));
        tools.Children.Add(Split((0,Btn("挂载特效",()=>SetTrail(false))),(0,Btn("默认特效",()=>SetTrail(true)))));
        Label(document?"导出":"项目与关卡包");
        tools.Children.Add(Btn("导出可编辑项目",Export));
        if(!document)
        {
            tools.Children.Add(Btn("导出 Windows 游戏",ExportPlayer,true));
            tools.Children.Add(Split((0,Btn("项目或包",Open)),(0,Btn("打包",Pack))));
        }
        tools.Children.Add(Text("导出 .cgproject 可回到主编辑器修改场景。关卡包保留地图和切关规则。",12,"#90ABB9"));
        var side=Card(new ScrollViewer{Content=tools,VerticalScrollBarVisibility=ScrollBarVisibility.Auto},"#122131",15);
        side.Width=252;side.Margin=new Thickness(0,0,12,0);Ui.Dock(root,side,System.Windows.Controls.Dock.Left);
        var viewport=new DockPanel();
        root.Children.Add(viewport);
        pause=Btn("暂停",()=>{if(run!=null)run.Game.Paused=!run.Game.Paused;});
        var commands=Line(Btn("地图",()=>{if(run?.Map!=null)run.ShowMap=!run.ShowMap;}),Btn("路线",()=>{if(run!=null)run.ShowRoute=!run.ShowRoute;}),pause,Btn("重试",()=>_=Switch(current,true)));
        commands.Children.Add(Btn("主菜单",Menu));
        if(player)side.Visibility=Visibility.Collapsed;
        var title=Card(Split((0,heading),(-1,commands)),"#132232",8);
        title.Margin=new Thickness(0,0,0,8);Ui.Dock(viewport,title,System.Windows.Controls.Dock.Top);
        var foot=new StackPanel();foot.Children.Add(hint);foot.Children.Add(status);
        var footer=Card(foot,"#132232",11);footer.Margin=new Thickness(0,8,0,0);
        Ui.Dock(viewport,footer,System.Windows.Controls.Dock.Bottom);
        Ui.Dock(viewport,bar,System.Windows.Controls.Dock.Bottom);
        viewport.Children.Add(stage);stage.Children.Add(view);stage.Children.Add(surface);
        stage.Children.Add(trail);
        var info=new StackPanel();info.Children.Add(goal);info.Children.Add(lives);
        var box=Card(info,"#DB0A1524");
        box.Margin=new Thickness(16);box.HorizontalAlignment=HorizontalAlignment.Left;box.VerticalAlignment=VerticalAlignment.Top;
        stage.Children.Add(box);stage.Children.Add(mini);
        toast=Card(note,"#ED152538");toast.HorizontalAlignment=HorizontalAlignment.Center;toast.VerticalAlignment=VerticalAlignment.Bottom;
        toast.Margin=new Thickness(14);stage.Children.Add(toast);stage.Children.Add(atlas);
        finish=Card(summary,"#F4112234",28);finish.HorizontalAlignment=HorizontalAlignment.Center;finish.VerticalAlignment=VerticalAlignment.Center;
        finish.Visibility=Visibility.Collapsed;stage.Children.Add(finish);
        stage.PreviewMouseDown+=(_,_)=>stage.Focus();
        stage.SizeChanged+=(_,_)=>frame=null;
        stage.MouseWheel+=(_,e)=>{
            if(run is {ShowMap:false} && cam?.Get<CameraFollowComponent>() is {} follow)
                follow.Offset=Vector3.Normalize(follow.Offset)*Math.Clamp(follow.Offset.Length()-e.Delta/120f*(float)Settings.Sensitivity,6,30);
        };
        IsVisibleChanged+=(_,_)=>{
            if(disposed)return;
            if(IsVisible){watch.Restart();previous=nextMap=0;CompositionTarget.Rendering-=Tick;CompositionTarget.Rendering+=Tick;}
            else {CompositionTarget.Rendering-=Tick;input.Pulse(0);Audio.Stop(true);}
        };
    }
    public void LoadDocument(string path)
    {
        var pack=Campaign.Read(path);
        ActivateScene(pack,0,true,pack.Levels[0].Assemble());
        SyncGenerator();
        IsDirty=false;
    }
    public void SaveAsset(string path)
    {
        if(busy)throw new InvalidOperationException("请等关卡加载完成后再保存。");
        campaign.Pack(path);
        IsDirty=false;
    }
    void SyncGenerator()
    {
        if(campaign.Levels[0].Plan is not {} p)return;
        seed.Text=p.Seed.ToString();
        floors.SelectedIndex=Math.Min(4,campaign.Levels.Count-1);
        dimensions.SelectedIndex=p.Width==4?0:p.Width==8?2:1;
    }
    async Task Do(Func<Task> job)
    {
        if(busy||disposed)return;
        busy=true;bar.IsIndeterminate=true;input.Pulse(0);
        try{await job();if(!disposed)stage.Focus();}
        catch(Exception e)
        {
            status.Text=e.GetBaseException().Message;
            if(check)throw;
            if(!disposed)MessageBox.Show(status.Text,document?"关卡集":"淬光工坊",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally{busy=false;bar.IsIndeterminate=false;bar.Value=0;}
    }
    public async Task Boot(string? path)
    {
        if(path==null)await Generate();else await Load(path);
        if(player&&run!=null)Menu();
    }
    public void Menu()
    {
        if(run==null||busy)return;
        if(menu){menu=false;finish.Visibility=Visibility.Collapsed;stage.Focus();return;}
        menu=true;input.Pulse(0);
        summary.Children.Clear();
        var label=Text("星钥回廊",30,"#77EDD1",true);
        label.Margin=new Thickness(0,0,0,4);summary.Children.Add(label);
        var summaryText=Text("收集星钥，击退镇守者，踏上紫色传送阵。",14);
        summaryText.Margin=new Thickness(0,0,0,16);summary.Children.Add(summaryText);
        if(!run.Finished)summary.Children.Add(Btn(run.Game.Elapsed<.5f?"开始冒险":"继续冒险",Menu,true));
        var levels=new StackPanel();
        for(int i=0;i<campaign.Levels.Count;i++)
        {
            int to=i;
            levels.Children.Add(Btn(campaign.Levels[to].Name,()=>_=Switch(to,true)));
        }
        summary.Children.Add(new ScrollViewer{Content=levels,MaxHeight=240,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        if(player)
        {
            summary.Children.Add(Btn("设置与声音",()=>OpenSettings?.Invoke()));
            summary.Children.Add(Btn("退出游戏",()=>Window.GetWindow(this)?.Close()));
        }
        finish.Visibility=Visibility.Visible;
    }
    Task Generate()=>Do(async ()=>{
        if(!int.TryParse(seed.Text,out int key))throw new InvalidDataException("种子需要整数");
        int count=floors.SelectedIndex+1;
        var (w,h)=new[]{(4,4),(6,5),(8,7)}[dimensions.SelectedIndex];
        var chapters=await Task.Run(()=>Campaign.Generate(key,count,w,h));
        await Activate(chapters,0,true);
    });
    Task Load(string path)=>Do(async ()=>{
        bar.IsIndeterminate=false;
        var progress=new Progress<double>(v=>{if(busy)bar.Value=v;});
        var pack=await Task.Run(()=>Path.GetExtension(path).Equals(".cgproject",StringComparison.OrdinalIgnoreCase)?
            Campaign.ReopenProject(path,progress):Campaign.Read(path,progress));
        await Activate(pack,0,true);
        SyncGenerator();
    });
    void Open()
    {
        var dlg=new OpenFileDialog{Filter="工坊导出的项目或关卡包|*.cgplay;*.cgproject"};
        if(!busy&&dlg.ShowDialog()==true)_=Load(dlg.FileName);
    }
    void Import(bool overlay)
    {
        var dlg=new OpenFileDialog{Filter="淬光场景|*.cgs",Title=overlay?"替换当前装饰层（保留原主相机和灯光）":"追加独立场景（仅内嵌组件）"};
        if(busy||dlg.ShowDialog()!=true)return;
        _=Do(async ()=>{
            string path=dlg.FileName;
            var incoming=await Task.Run(()=>SceneFile.Load(path));
            var next=new Campaign{Trail=campaign.Trail};next.Levels.AddRange(campaign.Levels);
            if(overlay)next.Levels[current]=next.Levels[current] with{Overlay=incoming};
            else next.Levels.Add(new(incoming.Name,null,incoming));
            await Activate(next,overlay?current:next.Levels.Count-1,true);
        });
    }
    void SetTrail(bool reset)
    {
        if(busy)return;
        var dlg=new OpenFileDialog{Filter="淬光特效|*.cgfx"};
        if(!reset&&dlg.ShowDialog()!=true)return;
        try
        {
            var graph=reset?null:Effects.FxGraph.Load(dlg.FileName);
            if(document && (graph!=null || campaign.Trail!=null))IsDirty=true;
            campaign.Trail=graph;
            trail.SetGraph(campaign.Trail);
            status.Text=reset?"已恢复默认星屑":"已挂载至玩家并将随关卡打包  ·  "+Path.GetFileName(dlg.FileName);
        }
        catch(Exception ex){status.Text=ex.Message;}
    }
    void Pack()
    {
        var dlg=new SaveFileDialog{Filter="淬光关卡包|*.cgplay",FileName="Adventure.cgplay"};
        if(!busy&&dlg.ShowDialog()==true)_=Do(async ()=>{
            string path=dlg.FileName;await Task.Run(()=>campaign.Pack(path));status.Text="已打包到 "+path;
        });
    }
    void Export()
    {
        var dlg=new OpenFolderDialog{Title="选择上级目录，将在其中创建独立项目"};
        if(!busy&&dlg.ShowDialog()==true)_=Do(async ()=>{
            string root=Path.Combine(dlg.FolderName,"PlayKit-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            string path=await Task.Run(()=>campaign.Export(root));status.Text="已导出 "+path;
        });
    }
    void ExportPlayer()
    {
        var dlg=new OpenFolderDialog{Title="选择上级目录，游戏将写入新文件夹"};
        if(!busy&&dlg.ShowDialog()==true)_=Do(async ()=>{
            string target=dlg.FolderName;
            string path=await Task.Run(()=>campaign.ExportPlayer(target));
            status.Text="游戏已导出  ·  "+path;
            MessageBox.Show("游戏已导出，请保留整个文件夹。\n"+path,"淬光工坊");
        });
    }
    Task Switch(int i,bool reset)=>Do(()=>Activate(campaign,i,reset));
    async Task Activate(Campaign next,int index,bool reset)
    {
        var scene=await Task.Run(next.Levels[index].Assemble);
        if(disposed)return;
        ActivateScene(next,index,reset,scene);
    }
    void ActivateScene(Campaign next,int index,bool reset,Scene scene)
    {
        var chapter=next.Levels[index];
        var eye=scene.Objects.Single(o=>o.Source==World.Camera);
        var light=scene.Objects.Single(o=>o.Source==World.Light);
        if(!document)renderer??=new Renderer();
        var upcoming=new Expedition(chapter,scene,reset||run==null?new ProgressState():run.Progress);
        if(document && campaign!=next)IsDirty=true;
        run?.Dispose();run=upcoming;menu=false;
        Audio.Stop(true);campaign=next;current=index;
        cam=eye;sun=light;surface.Bind(upcoming.Game,null);
        upcoming.Sound+=(position,hit)=>{
            if(check)return;
            Audio.Start();Audio.Add(hit?impact:pickup,position);
            if(input.Pad&&Settings.Rumble)input.Pulse(hit?120:65);
        };
        if(!document)run.Game.Start();
        mini.Run=atlas.Run=run;
        trail.SetGraph(campaign.Trail);
        atlas.Visibility=Visibility.Collapsed;finish.Visibility=Visibility.Collapsed;
        mini.Visibility=run.Map==null?Visibility.Collapsed:Visibility.Visible;
        list.Children.Clear();levelBtns.Clear();
        for(int i=0;i<campaign.Levels.Count;i++)
        {
            int to=i;
            var b=Btn(campaign.Levels[i].Name,()=>_=Switch(to,true),i==current);
            b.HorizontalContentAlignment=HorizontalAlignment.Left;list.Children.Add(b);levelBtns.Add(b);
        }
        heading.Text="  "+chapter.Name+"    /    "+(index+1)+" · "+next.Levels.Count;
        status.Text=run.Map is {} m?$"{renderer?.DeviceName??"关卡预览"}    ·    {m.Count} 间    ·    种子 {m.Seed}    ·    通路已验证":
            "外部场景预览    ·    仅运行内嵌组件，不加载外部脚本与音频";
        previous=0;nextMap=0;watch.Restart();
        frame=null;view.Source=null;UpdateHud();
    }
    public async Task VerifySwitch()
    {
        if(run==null)throw new Exception("场景启动失败");
        var state=run.Progress;state.Treasure=2;
        await Switch(campaign.Levels.Count-1,false);
        if(run.Progress!=state||run.Progress.Treasure!=2)throw new Exception("切关丢失进度");
    }
    internal bool ToggleAtlasForCheck()
    {
        if(!check||run?.Map==null)return false;
        run.ShowMap=!run.ShowMap;UpdateHud();
        return run.ShowMap;
    }
    void Finish()
    {
        if(finish.IsVisible)return;
        var p=run!.Progress;
        summary.Children.Clear();
        bool last=current==campaign.Levels.Count-1;
        summary.Children.Add(Text(last?"星门已启   ·   全部通关":"通过  "+run.Chapter.Name,24,"#73E2C7",true));
        var txt=Text($"用时  {p.Seconds:0.0} 秒     琥珀  {p.Treasure}     击退  {p.Defeated}     复活  {p.Deaths}",15);
        txt.Margin=new Thickness(0,14,0,18);summary.Children.Add(txt);
        summary.Children.Add(Btn(last?"再玩一轮":"进入下一关",()=>_=Switch(last?0:current+1,last),true));
        finish.Visibility=Visibility.Visible;
    }
    void UpdateHud()
    {
        if(run==null)return;
        var p=run.Progress;
        pause.Content=run.Game.Paused?"继续":"暂停";
        goal.Text=run.TaskText;goal.FontSize=Settings.FontSize;
        goal.Foreground=Ink(Settings.Contrast?"#FFFF99":"#FFF0B7");
        lives.Text=run.Map==null?"":$"体力  {p.Health} / 5     琥珀  {p.Treasure}     探索  {run.Seen.Count*100/run.Map.Count}%";
        note.Text=run.Game.Paused?"已暂停":run.Note;note.FontSize=Settings.FontSize;
        note.Foreground=Ink(Settings.SubtitleColor switch {1=>"#FFF0A9",2=>"#8EF4D8",_=>"#FFFFFF"});
        toast.Visibility=note.Text==""?Visibility.Collapsed:Visibility.Visible;
        var b=Settings.Schemes[Settings.Scheme];
        hint.Text=input.Pad?"左摇杆移动    A 跳跃    X 攻击    Y 地图    B 路线    Start 暂停    Back 重试":
            $"{b["W"]} {b["A"]} {b["S"]} {b["D"]} 移动    {b["Space"]} 跳跃    {b["E"]} 按住攻击    {b["M"]} 地图    {b["F"]} 路线    {b["P"]} 暂停    {b["R"]} 重试";
        if(Audio.DeviceError!=null)status.Text="当前音频设备不可用  ·  "+Audio.DeviceError;
        mini.Contrast=atlas.Contrast=Settings.Contrast;
        atlas.Visibility=run.ShowMap?Visibility.Visible:Visibility.Collapsed;
        mini.InvalidateVisual();atlas.InvalidateVisual();
    }
    void Tick(object? sender,EventArgs args)
    {
        if(disposed||busy||run==null||!IsVisible||stage.ActualWidth<=2||stage.ActualHeight<=2)return;
        var now=watch.Elapsed.TotalSeconds;
        var diff=now-previous;
        if(diff<1d/Settings.Fps-.0015)return;
        previous=now;
        try
        {
            bool active=Window.GetWindow(this)?.IsActive==true && Keyboard.FocusedElement is not TextBox && !check;
            if(document)
            {
                // Input and PlaySession.Current are shared with the scene and other open documents.
                active &= stage.IsKeyboardFocusWithin && CanPlay?.Invoke()!=false;
                if(active && PlaySession.Current!=run.Game)run.Game.Start();
            }
            renderer??=new Renderer();
            var actions=input.Read(Settings,active);
            if(!actions.Contains("R"))retryHeld=false;
            if(retryHeld)actions.Remove("R");
            float dt=Math.Min((float)diff,.09f);
            if(!active&&!check)dt=0;
            if(!run.Finished&&!menu&&(!document||active))
            {
                run.Step(dt,actions);
                if(run.Game.RestartRequested||Input.GetKeyDown("R")){retryHeld=true;_=Switch(current,true);return;}
                if(run.Finished)Finish();
            }
            else if(run.Finished&&!menu&&!finish.IsVisible)Finish();
            if(run.Hero!=null)Audio.Listen(run.Hero.WorldPosition);
            if(now>=nextMap){UpdateHud();nextMap=now+.08;}
            if((menu||run.ShowMap||run.Game.Paused||run.Finished||(!active&&!check))&&frame!=null&&view.Source!=null)return;
            camera.Match(cam!);
            if(run.Map is {} map && cam!.Get<CameraFollowComponent>() is {} target)
            {
                // Ease the view toward the interior near the outside walls.
                float radius=target.Offset.Length();
                float x=Math.Max(0,map.Width*2-radius*.54f);
                float z=Math.Max(0,map.Height*2-radius*.345f);
                camera.Position.X=Math.Clamp(camera.Position.X,-x,x);
                camera.Position.Z=Math.Clamp(camera.Position.Z-target.Offset.Z,-z,z)+target.Offset.Z;
            }
            if(run.Shake>0)camera.Position+=Vector3.UnitX*(float)(Math.Sin(now*94)*run.Shake*Settings.Shake);
            surface.Draw(camera,dt);
            Draw();
        }
        catch(Exception e)
        {
            CompositionTarget.Rendering-=Tick;status.Text=e.GetBaseException().Message;
            if(check)throw;
        }
    }
    void Draw()
    {
        var scene=run!.Game.Scene;
        var cap=renderer!.IsSoftware?720:Settings.Width;
        double scale=Math.Min(VisualTreeHelper.GetDpi(stage).DpiScaleX,cap/stage.ActualWidth)*(Settings.Quality==0?.62:Settings.Quality==1?.82:1);
        int w=Math.Max(2,(int)(stage.ActualWidth*scale)),h=Math.Max(2,(int)(stage.ActualHeight*scale));
        var spec=new RenderFrame(w,h,camera.View,camera.Projection((float)w/h),camera.Position,World.Sun(sun!),
            sun!.ActiveInHierarchy?scene.SunIntensity:0,run.Game.Elapsed,scene.Shadows&&Settings.Quality>0&&sun.ActiveInHierarchy,false,false,null);
        if(run.Hero!=null)trail.Draw(spec.View*spec.Projection,run.Hero.WorldPosition,run.Game.Elapsed);
        if(frame==null||frame.PixelWidth!=w||frame.PixelHeight!=h)
        {
            frame=new WriteableBitmap(w,h,96,96,PixelFormats.Bgra32,null);pixels=new byte[w*h*4];
            var data=surface.SceneEffects is {} particles ? renderer.RenderParticles(scene,spec,particles) : renderer.Render(scene,spec);
            frame.WritePixels(new Int32Rect(0,0,w,h),data,w*4,0);view.Source=frame;Frames++;
        }
        else if(renderer.HasPendingFrame&&renderer.TryReadLatest(pixels,w*4,out _))
        {
            frame.WritePixels(new Int32Rect(0,0,w,h),pixels,w*4,0);Frames++;
        }
        renderer.TrySubmit(scene,spec,surface.SceneEffects);
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;CompositionTarget.Rendering-=Tick;input.Pulse(0);
        Audio.Dispose();surface.Dispose();run?.Dispose();renderer?.Dispose();
    }
}

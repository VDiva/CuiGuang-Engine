using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CuiGuang.Studio2D;

public partial class Studio2DPanel : UserControl
{
    Stage stage = Stage.Demo();
    readonly Simulation sim = new();
    readonly Raster scene = new(), portrait = new();
    readonly Stopwatch watch = new();
    readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval=TimeSpan.FromMilliseconds(33) };
    readonly List<(Stage value,int revision)> history = [], future = [];
    readonly List<Button> brushes = [];
    readonly Slider angle, duration, radius, gravity, jump;
    int selected, tool = 1, cx=165, cy=158, zoomFactor=2;
    int revision, savedRevision, latest;
    int hoverX=-1,hoverY=-1,lastX=-1,lastY=-1;
    int startX,startY;
    Point panStart;
    bool playing, animating=true, syncing, dragging, panning, pendingJump;
    bool strokeChanged;
    Slider? sliding;
    Window? host;
    string? path;
    double seconds, elapsed;
    const string Tip="左键画图，右键擦除，中键平移，滚轮缩放。按 F5 试玩。";
    static readonly string[] Names=["擦除","苔地","岩石","灯笼","星晶","精灵","出生点"];
    static readonly string[] Colors=["#A6B3C3","#23987B","#655D88","#F68632","#EAB824","#2782B0","#E75E75"];

    public Studio2DPanel()
    {
        InitializeComponent();
        for(int i=0;i<Names.Length;i++)
        {
            int index=i;
            var row=new StackPanel {Orientation=Orientation.Horizontal};
            row.Children.Add(new Border { Width=11, Height=11, Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(Colors[i])),
                CornerRadius=new CornerRadius(2),Margin=new Thickness(0,0,7,0) });
            row.Children.Add(new TextBlock { Text=Names[i] });
            var button=new Button { Content=row, Margin=new Thickness(0,2,4,3), Padding=new Thickness(8,7,3,7),
                HorizontalContentAlignment=HorizontalAlignment.Left };
            button.Click+=(_,_)=>PickTool(index);
            palette.Children.Add(button); brushes.Add(button);
        }
        joint.ItemsSource=new[]{"躯干","左上臂","左前臂","右上臂","右前臂","左腿","右腿"};
        joint.SelectedIndex=1;
        zoom.ItemsSource=new[]{"1×","2×","3×","4×","5×","6×"};
        zoom.SelectedIndex=1;
        duration=Field(durationBox,"时长",40,1000,5," ms",n=>Current.Millis=n,true);
        angle=Field(angleBox,"相对角度",-180,180,1,"°",n=>Current.Angles[joint.SelectedIndex]=n,true);
        radius=Field(radiusBox,"灯笼半径",32,128,1," px",n=>stage.LampRadius=n);
        gravity=Field(physicsBox,"重力",200,800,5," px/s²",n=>stage.Gravity=n);
        jump=Field(physicsBox,"起跳速度",80,240,1," px/s",n=>stage.Jump=n);
        preview.Click+=(_,_)=> {
            bool stop=animating;
            if(stop) sequence.SelectedIndex=stage.Locate(elapsed).index;
            Animate(!stop);
        };
        joint.SelectionChanged+=(_,_)=> { if(!syncing) SyncPose(); };
        sequence.SelectionChanged+=(_,_)=>
        {
            if(syncing || sequence.SelectedIndex<0) return;
            selected=sequence.SelectedIndex;
            Animate(false);
            SyncPose();
        };
        skin.SelectionChanged+=(_,_)=> {
            if(syncing || skin.SelectedIndex<0 || Current.Sprite==skin.SelectedIndex) return;
            Push();
            Animate(false);
            Current.Sprite=skin.SelectedIndex;
            SyncFrames();
        };
        deco.SelectionChanged+=(_,_)=> {
            if(syncing || deco.SelectedIndex<0) return;
            PickTool((int)Tile.Sprite);
            ShowSprite();
        };
        duplicate.Click+=(_,_)=> {
            if(stage.Frames.Count>=128) { Info("每段动画最多 128 帧。"); return; }
            Push(); Animate(false);
            stage.Frames.Insert(selected+1,Current.Copy()); selected++;
            SyncFrames();
        };
        remove.Click+=(_,_)=> {
            if(stage.Frames.Count<2) return;
            Push(); Animate(false);
            stage.Frames.RemoveAt(selected);
            selected=Math.Min(selected,stage.Frames.Count-1);
            SyncFrames();
        };
        up.Click+=(_,_)=>MovePose(-1);
        down.Click+=(_,_)=>MovePose(1);
        zoom.SelectionChanged+=(_,_)=> { zoomFactor=Math.Max(1,zoom.SelectedIndex+1); Resize(); };
        camera.ValueChanged+=(_,_)=> { if(!syncing) cx=(int)camera.Value; };
        home.Click+=(_,_)=>Home();
        fit.Click+=(_,_)=> { Center(Stage.W/2,Stage.H/2); zoom.SelectedIndex=0; };
        light.Click+=(_,_)=> { Push(); stage.Lighting=light.IsChecked==true; };
        depth.Click+=(_,_)=> { Push(); stage.Parallax=depth.IsChecked==true; };
        clear.Click+=(_,_)=> { Push(); Array.Clear(stage.Tiles); Array.Clear(stage.Decorations); MapInfo(); Info("已清空，可撤销。"); };
        undo.Click+=(_,_)=>History(history,future);
        redo.Click+=(_,_)=>History(future,history);
        play.Click+=(_,_)=>Play(!playing);
        newStage.Click+=(_,_)=>Replace(false);
        sample.Click+=(_,_)=>Replace(true);
        open.Click+=(_,_)=>Try(Open);
        save.Click+=(_,_)=>Try(()=>Save(false));
        saveAs.Click+=(_,_)=>Try(()=>Save(true));
        import.Click+=(_,_)=>Try(Import);
        pack.Click+=(_,_)=>Try(Pack);
        screen.MouseDown+=StartStroke;
        screen.MouseMove+=ContinueStroke;
        screen.MouseUp+=(_,_)=>EndStroke();
        screen.LostMouseCapture+=(_,_)=>EndStroke();
        screen.MouseLeave+=(_,_)=> { if(!dragging) hoverX=hoverY=-1; };
        screen.MouseWheel+=(_,e)=> {
            if(playing) return;
            zoom.SelectedIndex=Math.Clamp(zoom.SelectedIndex+Math.Sign(e.Delta),0,5);
            e.Handled=true;
        };
        frameBox.SizeChanged+=(_,_)=>Resize();
        PreviewKeyDown+=OnKey;
        Loaded+=(_,_)=> {
            var window=Window.GetWindow(this);
            if(!document && host!=window)
            {
                if(host!=null) host.Closing-=Closing;
                host=window;
                if(host!=null) host.Closing+=Closing;
            }
            Resize(); watch.Restart(); timer.Start();
        };
        Unloaded+=(_,_)=> { timer.Stop(); watch.Stop(); EndStroke(); if(playing) Play(false); };
        timer.Tick+=(_,_)=> {
            double dt=Math.Min(.1,watch.Elapsed.TotalSeconds);
            watch.Restart();
            if(IsVisible) Tick(dt);
        };
        Refresh();
        Info(Tip);
    }

    void Closing(object? sender,System.ComponentModel.CancelEventArgs e)
    {
        if(!e.Cancel && !CanReplace()) e.Cancel=true;
    }

    Pose Current=>stage.Frames[selected];
    void Info(string message)=>status.Text=message;
    void Try(Action work)
    {
        try { work(); }
        catch(Exception e) { Info("操作未完成  ·  "+e.GetBaseException().Message); }
    }

    Slider Field(StackPanel host,string name,int min,int max,int snap,string unit,Action<int> set,bool pose=false)
    {
        var label=new TextBlock { Margin=new Thickness(0,5,0,3) };
        var value=new Slider { Minimum=min, Maximum=max, TickFrequency=snap, IsSnapToTickEnabled=true,
            Margin=new Thickness(0,0,0,5) };
        host.Children.Add(label);
        host.Children.Add(value);
        label.Text=name+"    "+min+unit;
        value.PreviewMouseLeftButtonDown+=(_,_)=>sliding=null;
        value.LostMouseCapture+=(_,_)=>sliding=null;
        value.ValueChanged+=(_,_)=> {
            label.Text=name+"    "+(int)value.Value+unit;
            if(syncing) return;
            if(sliding!=value) Push();
            sliding=value.IsMouseCaptureWithin ? value : null;
            set((int)value.Value);
            if(pose)
            {
                Animate(false);
                if(value==duration) UpdateRow();
            }
        };
        return value;
    }

    void Animate(bool value)
    {
        if(!value && animating)
            elapsed=stage.Frames.Take(selected).Sum(f=>f.Millis)*.001;
        animating=value;
        preview.Content=value ? "暂停" : "播放";
    }

    void MovePose(int delta)
    {
        int other=selected+delta;
        if((uint)other>=stage.Frames.Count) return;
        Push(); Animate(false);
        (stage.Frames[other],stage.Frames[selected])=(stage.Frames[selected],stage.Frames[other]);
        selected=other;
        SyncFrames();
    }

    string Row(int i)
    {
        var pose=stage.Frames[i];
        return $"{i+1:00}   {pose.Millis} ms   {stage.Library[pose.Sprite].Name}";
    }

    void UpdateRow()
    {
        bool before=syncing; syncing=true;
        sequence.Items[selected]=Row(selected);
        sequence.SelectedIndex=selected;
        syncing=before;
    }

    void SyncFrames()
    {
        bool before=syncing; syncing=true;
        selected=Math.Clamp(selected,0,stage.Frames.Count-1);
        sequence.Items.Clear();
        for(int i=0;i<stage.Frames.Count;i++) sequence.Items.Add(Row(i));
        sequence.SelectedIndex=selected;
        sequence.ScrollIntoView(sequence.SelectedItem);
        up.IsEnabled=selected>0;
        down.IsEnabled=selected<stage.Frames.Count-1;
        remove.IsEnabled=stage.Frames.Count>1;
        duplicate.IsEnabled=stage.Frames.Count<128;
        SyncPose();
        syncing=before;
    }

    void SyncPose()
    {
        bool before=syncing; syncing=true;
        skin.SelectedIndex=Current.Sprite;
        duration.Value=Current.Millis;
        angle.Value=Current.Angles[joint.SelectedIndex];
        syncing=before;
    }

    void PickTool(int index)
    {
        tool=index;
        for(int i=0;i<brushes.Count;i++)
        {
            bool active=i==index;
            brushes[i].Background=active ? new SolidColorBrush(Color.FromRgb(222,237,255)) : Brushes.White;
            brushes[i].BorderBrush=active ? Brushes.DodgerBlue : Brushes.LightSteelBlue;
            brushes[i].FontWeight=active ? FontWeights.Bold : FontWeights.Normal;
        }
        Info(index==6 ? "点击空中的瓦片设置出生点，地形不能覆盖出生点。" : Tip);
    }

    void ShowSprite()
    {
        var p=stage.Library[deco.SelectedIndex];
        decoImage.Source=BitmapSource.Create(p.Width,p.Height,96,96,PixelFormats.Bgra32,null,p.Pixels,p.Width*4);
    }

    void MapInfo() => mapInfo.Text=$"56 × 18 格    ·    精灵 {stage.Library.Count}    ·    星晶 {stage.Tiles.Count(t=>t==(byte)Tile.Crystal)}";

    void Refresh()
    {
        syncing=true;
        int old=deco.SelectedIndex;
        skin.ItemsSource=null;
        deco.ItemsSource=null;
        skin.ItemsSource=stage.Library.ToArray();
        deco.ItemsSource=stage.Library.ToArray();
        deco.SelectedIndex=old<0 ? Math.Min(3,stage.Library.Count-1) : Math.Min(old,stage.Library.Count-1);
        radius.Value=stage.LampRadius;
        light.IsChecked=stage.Lighting;
        depth.IsChecked=stage.Parallax;
        gravity.Value=stage.Gravity;
        jump.Value=stage.Jump;
        SyncFrames(); ShowSprite();
        MapInfo(); PickTool(tool); Caption();
        syncing=false;
    }

    void Caption()
    {
        undo.IsEnabled=history.Count>0;
        redo.IsEnabled=future.Count>0;
        title.Text=(path==null ? "星灯群岛" : Path.GetFileNameWithoutExtension(path))+
            (revision!=savedRevision ? " *" : "")+"   ·   "+(playing ? "试玩" : "2D 工作区");
    }

    void Push()
    {
        history.Add((stage.Copy(),revision));
        if(history.Count>60) history.RemoveAt(0);
        future.Clear();
        revision=++latest;
        Caption();
    }

    void History(List<(Stage value,int revision)> from,List<(Stage value,int revision)> to)
    {
        if(from.Count==0 || playing) return;
        to.Add((stage,revision));
        (stage,revision)=from[^1];
        from.RemoveAt(from.Count-1);
        Refresh();
    }

    void Center(int x,int y)
    {
        cx=Math.Clamp(x,0,Stage.W);
        cy=Math.Clamp(y,0,Stage.H);
        camera.Value=cx;
    }

    void Home()=>Center(stage.SpawnX*16+8,stage.SpawnY*16-16);

    void Resize()
    {
        double w=frameBox.ActualWidth, h=frameBox.ActualHeight;
        if(w<=1 || h<=1) return;
        int width=Math.Clamp((int)(w/zoomFactor),1,Stage.W), height=Math.Clamp((int)(h/zoomFactor),1,Stage.H);
        scene.Resize(width,height);
        screen.Width=width*zoomFactor;
        screen.Height=height*zoomFactor;
        screen.Source=scene.Image;
        Tick(0);
    }

    void Tick(double dt)
    {
        if(scene.W<=0) return;
        seconds+=dt;
        if(playing || animating) elapsed+=dt;
        (int frame,float phase)=playing || animating ? stage.Locate(elapsed) : (selected,0f);
        if(playing)
        {
            if(screen.IsKeyboardFocusWithin && !sim.Cleared)
            {
                int dir=(Keyboard.IsKeyDown(Key.Right)||Keyboard.IsKeyDown(Key.D) ? 1 : 0)-
                        (Keyboard.IsKeyDown(Key.Left)||Keyboard.IsKeyDown(Key.A) ? 1 : 0);
                sim.Tick(stage,dt,dir,pendingJump);
            }
            pendingJump=false;
            score.Text=screen.IsKeyboardFocusWithin
                ? $"◆  {sim.Collected.Count} / {sim.Total}     ·     坠落 {sim.Deaths}" : "已暂停，点击画面继续";
            victory.Visibility=sim.Cleared ? Visibility.Visible : Visibility.Collapsed;
        }
        int focusX=playing ? (int)sim.X : cx, focusY=playing ? (int)sim.Y-34 : cy;
        scene.Draw(stage,sim,focusX,focusY,seconds,frame,phase,playing,showGrid.IsChecked==true,hoverX,hoverY);
        if(tabs.SelectedIndex==1)
        {
            portrait.Preview(stage,frame,phase,rig.IsChecked==true);
            poseImage.Source=portrait.Image;
            frameTitle.Text=$"第 {frame+1} / {stage.Frames.Count} 帧";
        }
        cell.Text=playing ? $"X  {(int)sim.X} px" : hoverX>=0 ? $"格  {hoverX}, {hoverY}" : $"X  {scene.OriginX} px";
    }

    void StartStroke(object sender,MouseButtonEventArgs e)
    {
        screen.Focus();
        if(playing || dragging || e.ChangedButton is not (MouseButton.Left or MouseButton.Right or MouseButton.Middle)) return;
        dragging=true; panning=e.ChangedButton==MouseButton.Middle;
        strokeChanged=false;
        lastX=lastY=-1;
        panStart=e.GetPosition(screen); startX=scene.OriginX+scene.W/2; startY=scene.OriginY+scene.H/2;
        Mouse.Capture(screen);
        ContinueStroke(sender,e); e.Handled=true;
    }

    void EndStroke()
    {
        dragging=panning=false;
        if(strokeChanged) MapInfo();
        strokeChanged=false;
        if(screen.IsMouseCaptured) Mouse.Capture(null);
    }

    void ContinueStroke(object sender,MouseEventArgs e)
    {
        if(playing) return;
        var pos=e.GetPosition(screen);
        int u=(int)Math.Floor(pos.X/zoomFactor), v=(int)Math.Floor(pos.Y/zoomFactor);
        if(panning)
        {
            Center(startX-(int)((pos.X-panStart.X)/zoomFactor),startY-(int)((pos.Y-panStart.Y)/zoomFactor));
            hoverX=hoverY=-1;
            return;
        }
        if((uint)u>=scene.W || (uint)v>=scene.H) { hoverX=hoverY=-1; return; }
        hoverX=(u+scene.OriginX)/16;
        hoverY=(v+scene.OriginY)/16;
        if(!dragging || (hoverX==lastX && hoverY==lastY)) return;
        int brush=e.RightButton==MouseButtonState.Pressed ? 0 : tool;
        if(lastX<0 || brush==6) { lastX=hoverX; lastY=hoverY; }
        int count=Math.Max(1,Math.Max(Math.Abs(lastX-hoverX),Math.Abs(lastY-hoverY)));
        for(int i=1;i<=count;i++)
        {
            int x=lastX+(hoverX-lastX)*i/count, y=lastY+(hoverY-lastY)*i/count;
            if(brush==6 && stage.Solid(x,y)) continue;
            if((brush==1 || brush==2) && x==stage.SpawnX && y==stage.SpawnY) continue;
            if(!strokeChanged) { Push(); strokeChanged=true; }
            if(brush==6) { stage.SpawnX=x; stage.SpawnY=y; }
            else stage.Put(x,y,(Tile)brush,deco.SelectedIndex);
        }
        lastX=hoverX; lastY=hoverY;
    }

    void Play(bool value)
    {
        EndStroke();
        playing=value;
        commands.IsEnabled=tabs.IsEnabled=camera.IsEnabled=home.IsEnabled=showGrid.IsEnabled=!value;
        play.Content=value ? "■  停止" : "▶  试玩";
        scoreBox.Visibility=value ? Visibility.Visible : Visibility.Collapsed;
        victory.Visibility=Visibility.Collapsed;
        pendingJump=false;
        sim.Reset(stage);
        screen.Cursor=value ? Cursors.Arrow : Cursors.Cross;
        Caption();
        screen.Focus();
        Info(value ? "A / D 或方向键移动，空格跳跃，收集全部星晶。按 R 重开，Esc 退出试玩。" : Tip);
    }

    void OnKey(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.F5 && !e.IsRepeat) Play(!playing);
        else if(playing)
        {
            if(e.Key==Key.Escape) Play(false);
            else if(e.Key==Key.R && !e.IsRepeat) sim.Reset(stage);
            else if(e.Key is Key.Space or Key.Up or Key.W) pendingJump|=!e.IsRepeat;
            else if(e.Key is not (Key.A or Key.D or Key.Left or Key.Right)) return;
        }
        else if(!document && Keyboard.Modifiers==ModifierKeys.Control)
        {
            if(e.Key==Key.Z) History(history,future);
            else if(e.Key==Key.Y) History(future,history);
            else if(e.Key==Key.S && !e.IsRepeat) Try(()=>Save(false));
            else return;
        }
        else return;
        e.Handled=true;
    }

    bool CanReplace()
    {
        if(revision==savedRevision) return true;
        var answer=MessageBox.Show("保存对当前 2D 工程的修改吗？","星灯群岛",MessageBoxButton.YesNoCancel,MessageBoxImage.Question);
        if(answer==MessageBoxResult.Yes) Try(()=>Save(false));
        return answer==MessageBoxResult.No || revision==savedRevision;
    }

    void LoadStage(Stage world,string? source)
    {
        stage=world;
        path=source;
        history.Clear(); future.Clear();
        selected=revision=savedRevision=latest=0;
        tool=1;
        elapsed=0;
        Center(165,158);
        Animate(true);
        Refresh();
        if(source!=null) { Home(); Info("已打开  ·  "+source); }
    }

    void Replace(bool demo)
    {
        if(document)
        {
            Push();
            stage=Stage.Demo();
            selected=0; elapsed=0;
            Refresh(); Home();
            Info("已恢复示例，可撤销。");
            return;
        }
        if(!CanReplace()) return;
        var world=Stage.Demo();
        if(!demo)
        {
            Array.Clear(world.Tiles);
            for(int i=0;i<Stage.Columns;i++) world.Put(i,14,Tile.Moss);
            Array.Clear(world.Decorations);
        }
        LoadStage(world,null);
    }

    const string Filter="淬光 2D 工程 (*.cg2d)|*.cg2d";

    void Save(bool choose)
    {
        var target=path;
        if(choose || target==null)
        {
            var d=new SaveFileDialog { Filter=Filter, FileName=target==null ? "星灯群岛" : Path.GetFileName(target), DefaultExt=".cg2d" };
            if(d.ShowDialog()!=true) return;
            target=d.FileName;
        }
        SaveAsset(target);
    }

    void Open()
    {
        var d=new OpenFileDialog { Filter=Filter };
        if(d.ShowDialog()!=true || !CanReplace()) return;
        LoadStage(Stage.Read(d.FileName),d.FileName);
    }

    void Import()
    {
        var d=new OpenFileDialog { Filter="精灵 PNG|*.png", Multiselect=true };
        if(d.ShowDialog()!=true) return;
        var next=stage.Copy();
        foreach(var file in d.FileNames)
        {
            if(new FileInfo(file).Length>4_194_304) throw new InvalidDataException("单张 PNG 不得超过 4 MiB。");
            next.Library.Add(Picture.Load(Path.GetFileNameWithoutExtension(file),File.ReadAllBytes(file)));
            next.CheckBudget();
        }
        Push(); stage=next;
        Refresh();
        deco.SelectedIndex=stage.Library.Count-d.FileNames.Length;
        tabs.SelectedIndex=0;
        Info($"已导入 {d.FileNames.Length} 张精灵。点击画面绘制，或在「帧与骨骼」选作角色精灵。");
    }

    void Pack()
    {
        var d=new SaveFileDialog { Filter="精灵图集 PNG|*.png", FileName="星灯图集.png",DefaultExt=".png" };
        if(d.ShowDialog()!=true) return;
        string meta=Path.ChangeExtension(d.FileName,".json");
        if(!Path.GetExtension(d.FileName).Equals(".png",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("图集文件应使用 .png 扩展名。");
        if(File.Exists(meta) && MessageBox.Show("同时覆盖坐标表 "+meta+"？","导出图集",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
        var atlas=Atlas.Pack(stage.Library);
        atlas.Export(d.FileName,stage.Frames);
        Info($"图集已导出  ·  {atlas.Width}×{atlas.Height}，精灵 {stage.Library.Count} 张，坐标和动作帧见 {meta}");
    }
}

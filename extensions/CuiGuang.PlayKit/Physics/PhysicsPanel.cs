using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace CuiGuang.PlayKit.Physics;

/// <summary>Pauses on tab changes. Closing the owning window frees the simulation's pooled memory.</summary>
public sealed partial class PhysicsPanel : UserControl, IDisposable
{
    readonly PerspectiveCamera camera=new() { FieldOfView=52,NearPlaneDistance=.12,FarPlaneDistance=145 };
    readonly Viewport3D view=new() { IsHitTestVisible=false, ClipToBounds=true };
    readonly Grid stage=new() { Background=Ink(0x101b28),ClipToBounds=true,Focusable=true };
    readonly TextBlock readout=new() { FontSize=13,Foreground=Ink(0x73e2ca),TextWrapping=TextWrapping.Wrap };
    readonly DispatcherTimer timer=new(DispatcherPriority.Render) { Interval=TimeSpan.FromMilliseconds(16) };
    readonly Stopwatch clock=new();
    readonly Dictionary<string,Button> controls=[];
    WorkshopWorld? world;
    YardModel? model;
    Window? owner;
    bool paused, orbit, following, disposed, suppressDrive, document;
    int mode, frames;
    Point cursor;
    float yaw=.28f, pitch=.57f, distance=34, plane;
    Vector3 eye, forward, side, up;
    double debt;
    static SolidColorBrush Ink(int hex) => new(Color.FromRgb((byte)(hex>>16),(byte)(hex>>8),(byte)hex));

    public PhysicsPanel()
    {
        Background=Ink(0x101b28);
        var main=new DockPanel { LastChildFill=true };
        var bar=new WrapPanel { Margin=new(10,8,8,7) };
        void Tool(string name,Action perform,bool edits=false)
        {
            var b=new Button
            {
                Content=name,Margin=new(0,2,6,2),Padding=new(11,6,11,6),FontSize=13,
                Foreground=Ink(0x102731),Background=Ink(0xd6e3e9),BorderThickness=new(0),
                Cursor=Cursors.Hand,MinHeight=31
            };
            b.Click+=(_,_)=>{ if(world==null) return; perform(); IsDirty|=edits; Status(); stage.Focus(); };
            controls[name]=b;
            bar.Children.Add(b);
        }
        Tool("抓取",()=>mode=0);
        Tool("放木箱",()=>mode=1);
        Tool("放胶囊",()=>mode=2);
        Tool("放晶体",()=>mode=3);
        Tool("放球",()=>mode=4);
        Tool("拆除",()=>mode=5);
        Tool("扳动门闩",()=>world!.Lever=!world.Lever,true);
        Tool("开合宝箱",()=>world!.ChestOpen=!world.ChestOpen,true);
        Tool("风场",()=>world!.Wind=!world.Wind,true);
        Tool("跟车",()=>{ following=!following; distance=following ? 10 : 34; CameraPose(); });
        Tool("车辆归位",()=>world!.ResetCar(),true);
        Tool("暂停",()=>paused=!paused);
        Tool("重置",Reset,true);
        Tool("导出 .cgs 快照",SaveSnapshot);
        controls["导出 .cgs 快照"].ToolTip="保留当前形态和可编辑物体，不附带动力学与约束。";
        DockPanel.SetDock(bar,Dock.Top);
        main.Children.Add(bar);
        var footer=new StackPanel{Margin=new(16,7,12,10)};
        footer.Children.Add(readout);
        footer.Children.Add(new TextBlock
        {
            Text="左键拖放或甩出物体，木箱压住黄黑踏板可开门。右键环视，滚轮缩放或调抓取距离。点击场地后按 W / S 前进倒车，A / D 转向。",
            FontSize=13,TextWrapping=TextWrapping.Wrap,Foreground=Ink(0xa7bdce),Margin=new(0,4,0,0)
        });
        DockPanel.SetDock(footer,Dock.Bottom);
        main.Children.Add(footer);
        stage.Children.Add(new Border{IsHitTestVisible=false,Background=new LinearGradientBrush(Color.FromRgb(24,44,62),Color.FromRgb(10,20,28),90)});
        stage.Children.Add(view);
        view.Camera=camera;
        main.Children.Add(stage);
        Content=main;

        stage.MouseDown+=Down;
        stage.MouseMove+=Move;
        stage.MouseUp+=(_,_)=>CancelGesture();
        stage.LostMouseCapture+=(_,_)=>{orbit=false;world?.Drop();};
        stage.MouseWheel+=(_,e)=>
        {
            if(world?.Held!=null)
            {
                plane=Math.Clamp(plane-e.Delta*.008f,1,72);
                Pull(e.GetPosition(stage));
            }
            else
            {
                distance=Math.Clamp(distance*MathF.Pow(.88f,e.Delta/120f),4,58);
                CameraPose();
            }
            e.Handled=true;
        };
        stage.PreviewKeyDown+=(_,e)=>
        {
            if(e.Key is Key.W or Key.S or Key.A or Key.D) e.Handled=true;
        };
        timer.Tick+=Tick;
        Loaded+=(_,_)=>{
            if(disposed) return;
            if (!document && owner!=null) owner.Closed-=CloseWorkshop;
            owner=Window.GetWindow(this);
            // A floating document can return to its original tab when its window closes.
            if (!document && owner!=null) owner.Closed+=CloseWorkshop;
            if(world==null) Reset();
            VisibilityChanged();
        };
        Unloaded+=(_,_)=>{ timer.Stop(); CancelGesture(); if(!document && owner==null) Release(); };
        stage.SizeChanged+=(_,_)=> CameraPose();
        IsVisibleChanged+=(_,_)=>VisibilityChanged();
    }

    void CloseWorkshop(object? sender, EventArgs e) => Dispose();

    public void Dispose()
    {
        disposed=true;
        timer.Stop();
        if (owner!=null) owner.Closed-=CloseWorkshop;
        owner=null;
        CancelGesture();
        Release();
    }

    void SaveSnapshot()
    {
        if(model==null) return;
        // File dialogs run a nested dispatcher. Stop ticking until the file has been written.
        timer.Stop();
        try
        {
            var dialog=new Microsoft.Win32.SaveFileDialog
            {
                Title="导出物理工坊静态快照", Filter="淬光场景 (*.cgs)|*.cgs",
                DefaultExt=".cgs", FileName=$"物理工坊-{DateTime.Now:yyyyMMdd-HHmmss}.cgs"
            };
            if(dialog.ShowDialog(owner)!=true) return;
            var scene=model.Snapshot(eye,forward);
            Core.SceneFile.Save(scene,dialog.FileName);
            MessageBox.Show(owner,$"已保存 {scene.Objects.Count-2} 个可编辑物体。可用淬光主编辑器打开此场景。\n\n快照不含动力学和机关行为。\n{dialog.FileName}",
                "导出完成",MessageBoxButton.OK,MessageBoxImage.Information);
        }
        catch(Exception ex)
        {
            MessageBox.Show(owner,ex.Message,"无法导出物理快照",MessageBoxButton.OK,MessageBoxImage.Warning);
        }
        finally { VisibilityChanged(); }
    }

    void VisibilityChanged()
    {
        if(IsLoaded && IsVisible && world!=null)
        {
            clock.Restart();
            timer.Start();
        }
        else
        {
            timer.Stop();
            CancelGesture();
        }
    }

    void Release()
    {
        view.Children.Clear();
        model=null;
        world?.Dispose();
        world=null;
    }
    void Reset()
    {
        CancelGesture();
        Release();
        world=new WorkshopWorld();
        for(int i=0;i<4;i++) world.Step();
        yaw=.28f; pitch=.57f; distance=34;
        paused=following=false;
        BuildView();
    }
    void BuildView()
    {
        model=new YardModel(world!);
        view.Children.Add(model.Scene);
        mode=0;
        debt=0;
        clock.Restart();
        CameraPose();
        Status();
    }
    void Status()
    {
        if(world==null) return;
        var w=world;
        string[] modes=["抓取","放木箱","放胶囊","放晶体","放球","拆除"];
        void Light(string name,bool lit)
        {
            controls[name].Background=Ink(lit ? 0x69d8bf : 0xd6e3e9);
        }
        for(int k=0;k<modes.Length;k++) Light(modes[k],k==mode);
        Light("扳动门闩",w.Lever);
        Light("开合宝箱",w.ChestOpen);
        Light("风场",w.Wind);
        Light("跟车",following);
        Light("暂停",paused);
        controls["暂停"].Content=paused ? "继续" : "暂停";
        readout.Text=$"{(paused?"已暂停":modes[mode])}    ·    闸门 {(w.GateOpen?"开启":"关闭")}    ·    踏板 {(w.Pressed?"受压":"空闲")}    ·    车速 {w.Chassis.Body.Velocity.Linear.Length()*3.6f:0.0} km/h    ·    击碎 {w.Fractured}    ·    刚体 {w.Parts.Count} / {WorkshopWorld.Budget}";
    }

    void Tick(object? sender,EventArgs e)
    {
        if(world==null || model==null || !IsVisible) return;
        double elapsed=clock.Elapsed.TotalSeconds;
        clock.Restart();
        if(paused) return;
        debt+=Math.Min(.07,elapsed);
        // Ctrl+S / Ctrl+W are document commands. Releasing Ctrl first must not move the car.
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) suppressDrive=true;
        else if (suppressDrive && !Keyboard.IsKeyDown(Key.S) && !Keyboard.IsKeyDown(Key.W))
            suppressDrive=false;
        float Axis(Key a,Key b) => suppressDrive || !stage.IsKeyboardFocusWithin || owner?.IsActive==false ? 0 :
            (Keyboard.IsKeyDown(a) ? 1 : 0) - (Keyboard.IsKeyDown(b) ? 1 : 0);
        float throttle=Axis(Key.W,Key.S), turn=Axis(Key.A,Key.D);
        if (debt>=WorkshopWorld.Dt && (throttle!=0 || turn!=0)) IsDirty=true;
        while (debt>=WorkshopWorld.Dt) { world.Step(throttle,turn); debt-=WorkshopWorld.Dt; }
        model.Update();
        if(following) CameraPose();
        if(++frames%9==0) Status();
    }

    void CameraPose()
    {
        var center=following && world!=null ? world.Chassis.Position : new Vector3(0,1.4f,0);
        float azimuth=yaw;
        if(following && world!=null)
        {
            var heading=Vector3.Transform(Vector3.UnitX,world.Chassis.Rotation);
            azimuth+=MathF.Atan2(-heading.X,-heading.Z);
        }
        forward=-new Vector3(MathF.Sin(azimuth)*MathF.Cos(pitch),MathF.Sin(pitch),MathF.Cos(azimuth)*MathF.Cos(pitch));
        var aspect=(float)(stage.ActualWidth/Math.Max(1,stage.ActualHeight));
        eye=center-forward*distance*Math.Max(1,aspect/1.92f);
        side=Vector3.Normalize(Vector3.Cross(forward,Vector3.UnitY));
        up=Vector3.Cross(side,forward);
        camera.Position=new(eye.X,eye.Y,eye.Z);
        camera.LookDirection=new(forward.X,forward.Y,forward.Z);
        camera.UpDirection=new(up.X,up.Y,up.Z);
    }

    Vector3 Ray(Point pt)
    {
        var scale=(float)(2*Math.Tan(camera.FieldOfView*Math.PI/360)/Math.Max(1,stage.ActualWidth));
        return Vector3.Normalize(forward+scale*((float)(pt.X-stage.ActualWidth*.5)*side+(float)(stage.ActualHeight*.5-pt.Y)*up));
    }
    void Down(object sender,MouseButtonEventArgs e)
    {
        if(world==null) return;
        stage.Focus();
        cursor=e.GetPosition(stage);
        if (e.ChangedButton==MouseButton.Right) { orbit=true; stage.CaptureMouse(); return; }
        if (e.ChangedButton!=MouseButton.Left) return;
        var part=world.Pick(eye,Ray(cursor),out var point,out var n);
        if(part==null) return;
        if(mode==0)
        {
            if(part.Kind==WorkshopWorld.Role.Lid) { world.ChestOpen=!world.ChestOpen; IsDirty=true; }
            else if(part.Kind==WorkshopWorld.Role.Door) { world.Lever=!world.Lever; IsDirty=true; }
            else if(part.Draggable)
            {
                plane=Vector3.Dot(point-eye,forward);
                world.Grab(part,point);
                stage.CaptureMouse();
            }
        }
        else if(mode==5) IsDirty|=world.Dismantle(part,false);
        else
        {
            var form=mode switch
            {
                2=> WorkshopWorld.Form.Capsule,3=>WorkshopWorld.Form.Crystal,
                4=>WorkshopWorld.Form.Sphere,_=>WorkshopWorld.Form.Box
            };
            var pos=point+n*(form==WorkshopWorld.Form.Box ? .56f : 1);
            if (form==WorkshopWorld.Form.Box)
            {
                pos.X=MathF.Round(pos.X/1.12f)*1.12f;
                pos.Z=MathF.Round(pos.Z/1.12f)*1.12f;
            }
            IsDirty|=world.Spawn(form,pos)!=null;
        }
        model?.Update();
        Status();
    }
    void Pull(Point p)
    {
        var ray=Ray(p);
        world?.Pull(eye+ray*(plane/Math.Max(.01f,Vector3.Dot(ray,forward))));
        if(world?.Held!=null && !paused) IsDirty=true;
    }
    void Move(object sender,MouseEventArgs e)
    {
        var next=e.GetPosition(stage);
        if (orbit)
        {
            yaw-=(float)(next.X-cursor.X)*.008f;
            pitch=Math.Clamp(pitch+(float)(next.Y-cursor.Y)*.008f,.08f,1.53f);
            CameraPose();
        }
        else if(world?.Held!=null) Pull(next);
        cursor=next;
    }
    void CancelGesture()
    {
        orbit=false;
        world?.Drop();
        if (stage.IsMouseCaptured) stage.ReleaseMouseCapture();
    }
}

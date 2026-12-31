using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Input;
using System.Diagnostics;
using CuiGuang.Rendering;

sealed class LiveWindow:Window
{
    readonly Feast stage=new();
    readonly Renderer renderer=new(false,RenderProfile.Studio);
    readonly GameHost native=new(){IsEnabled=false,Focusable=false,IsHitTestVisible=false};
    readonly Grid host=new(){Background=Brushes.Black};
    Renderer.WindowOutput? output;
    bool fallback;
    readonly Image image=new(){Stretch=Stretch.Uniform};
    readonly Stopwatch watch=new();
    readonly List<double> intervals=[];
    readonly bool test;
    readonly System.Windows.Threading.DispatcherTimer pulse=new(System.Windows.Threading.DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(1)};
    double previous,lastSwap,refreshed;
    int frames;
    int width,height,submittedWidth;
    WriteableBitmap? back,front;
    float time;
    Point? drag;
    bool stopped;

    public static void Launch(string[] args)
    {
        int exit=0;
        var thread=new Thread(()=>
        {
            bool test=args.FirstOrDefault()=="--window-check";
            try
            {
                var app=new Application();
                exit=app.Run(new LiveWindow(test,args.Length>1?int.Parse(args[1]):1600));
            }
            catch(Exception ex)
            {
                exit=1;
                if(test)File.WriteAllText("window-error.txt",ex.ToString());
                else MessageBox.Show(ex.Message,"淬光引擎");
            }
        });
        thread.SetApartmentState(ApartmentState.STA);thread.Start();thread.Join();
        Environment.ExitCode=exit;
    }
    LiveWindow(bool test,int requestedWidth)
    {
        this.test=test;
        Background=Brushes.Black;
        Title="淬光  /  黄油滑行    ·    正在准备场景";
        Width=Math.Min(1480,SystemParameters.WorkArea.Width*.93);
        Height=Width*9/16+38;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        if(test)
        {
            WindowStartupLocation=WindowStartupLocation.Manual;
            Left=SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth-32;
            Top=SystemParameters.VirtualScreenTop;
            ShowInTaskbar=false;ShowActivated=false;
        }
        host.Children.Add(image);
        host.Children.Add(native);
        host.SizeChanged+=(_,_)=>{
            native.Width=Math.Min(host.ActualWidth,host.ActualHeight*16/9);
            native.Height=native.Width*9/16;
        };
        Content=host;
        ResizeTargets(requestedWidth);
        PreviewKeyDown+=(_,e)=>
        {
            if(e.IsRepeat)return;
            switch(e.Key)
            {
                case Key.Escape: Close();break;
                case Key.Space: stopped=!stopped;break;
                case Key.Tab: e.Handled=true;stage.Tracking=!stage.Tracking;stage.Zoom=1;break;
                case Key.R: stage.Tracking=false;stage.Angle=stage.Elevation=time=0;stage.Zoom=1;break;
                case Key.D1: ResizeTargets(1280);break;
                case Key.D2: ResizeTargets(1600);break;
                case Key.D3: ResizeTargets(1920);break;
                case Key.F11:
                    bool full=WindowStyle==WindowStyle.None;WindowState=WindowState.Normal;
                    WindowStyle=full?WindowStyle.SingleBorderWindow:WindowStyle.None;
                    if(!full)WindowState=WindowState.Maximized;
                    break;
            }
        };
        MouseLeftButtonDown+=(_,e)=>{drag=e.GetPosition(this);CaptureMouse();};
        MouseLeftButtonUp+=(_,_)=>{drag=null;ReleaseMouseCapture();};
        LostMouseCapture+=(_,_)=>drag=null;
        MouseMove+=(_,e)=>
        {
            if(drag is not { } last)return;
            var now=e.GetPosition(this);var d=now-last;drag=now;
            stage.Angle=Math.Clamp(stage.Angle-(float)d.X*.002f,-.48f,.48f);
            stage.Elevation=Math.Clamp(stage.Elevation+(float)d.Y*.008f,-.52f,2.3f);
            stage.Tracking=false;
        };
        MouseWheel+=(_,e)=>stage.Zoom=Math.Clamp(stage.Zoom-e.Delta/2100f,.65f,1.23f);
        Loaded+=(_,_)=>{ watch.Start();pulse.Tick+=Draw;pulse.Start(); };
        Closed+=(_,_)=>{ pulse.Stop();output?.Dispose();native.Dispose();renderer.Dispose(); };
    }
    void ResizeTargets(int w)
    {
        width=w;height=w*9/16;
    }
    void AllocateBuffers()
    {
        back=new(width,height,96,96,PixelFormats.Bgra32,null);front=new(width,height,96,96,PixelFormats.Bgra32,null);
        submittedWidth=0;
    }
    unsafe void Draw(object? sender,EventArgs e)
    {
        if(WindowState==WindowState.Minimized) { pulse.Interval=TimeSpan.FromMilliseconds(100);return; }

        double now=watch.Elapsed.TotalSeconds;
        double dt=Math.Clamp(now-previous,0,.067);previous=now;
        if(!stopped && now>.65)time+=(float)dt;
        if(test)stage.Angle=.08f*MathF.Sin(time*2);
        bool ready=false;
        var data=stage.Update(time,width,height);
        if(!fallback && native.Handle!=0)
        {
            try
            {
                output??=new Renderer.WindowOutput(renderer,native.Handle,width,height);
                ready=output.Present(stage.scene,data);
            }
            catch(Exception ex)
            {
                output?.Dispose();output=null;fallback=true;native.Visibility=Visibility.Collapsed;
                if(test)File.WriteAllText("fallback.log",ex.ToString());
            }
        }
        if(output==null && (back==null || back.PixelWidth!=width))AllocateBuffers();
        if(output==null && submittedWidth==width && renderer.HasPendingFrame && back!=null && back.TryLock(new Duration(TimeSpan.Zero)))
        {
            try
            {
                var span=new Span<byte>(back.BackBuffer.ToPointer(),back.BackBufferStride*height);
                ready=renderer.TryReadLatest(span,back.BackBufferStride,out _);
                if(ready)back.AddDirtyRect(new Int32Rect(0,0,width,height));
            }
            finally{back.Unlock();}
        }
        // The flip chain already throttles the loop to vertical sync. A second timer can miss a refresh.
        var delay=output!=null && ready ? TimeSpan.Zero : TimeSpan.FromMilliseconds(16);
        if(pulse.Interval!=delay)pulse.Interval=delay;
        if(ready)
        {
            if(output==null){ (front,back)=(back,front);image.Source=front; }
            frames++;
            if(test && now>1.25 && lastSwap>0)intervals.Add((now-lastSwap)*1000);
            lastSwap=now;
        }
        if(output==null && renderer.TrySubmit(stage.scene,data))submittedWidth=width;
        if(now-refreshed>.55)
        {
            Title=$"黄油滑行    /    淬光引擎     ·     {width}×{height}    {frames/(now-refreshed):F1} FPS    ·    空格 暂停    Tab 镜头    鼠标拖动 / 缩放    1–3 画质    R 复位    F11 全屏";
            refreshed=now;frames=0;
        }
        if(test && now>=7.4)
        {
            pulse.Stop();
            var ordered=intervals.Order().ToArray();
            if(ordered.Length<10)throw new Exception("Too few completed frames");
            var result=$"{(output==null?"Readback":"DXGI Flip")} {renderer.DeviceName}, {width}x{height}, {renderer.Samples}x MSAA, {intervals.Count} viewport intervals, {1000/intervals.Average():F1} FPS, P95 {ordered[(int)(intervals.Count*.95)]:F2} ms, max {ordered[^1]:F2} ms, >25ms {intervals.Count(t=>t>25)}";
            File.WriteAllText("window-"+width+".txt",result);
            Application.Current.Shutdown(0);
        }
    }
}

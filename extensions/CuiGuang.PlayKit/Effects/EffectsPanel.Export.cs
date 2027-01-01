using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace CuiGuang.PlayKit.Effects;

internal sealed record FxSheet(float Start,float End,int Fps,int Edge,int Columns,bool Transparent,bool Sequence,
    float PivotX,float PivotY)
{
    public int Frames=>Math.Max(1,(int)Math.Ceiling((End-Start)*Fps-.00001f));
    public int Rows=>(Frames+Columns-1)/Columns;
    public static (int Columns,int Edge)? Embedded(int frames)
    {
        // An embedded atlas must divide exactly to avoid a blank tail when played by FxOutput.Frame.
        if(frames is <1 or >600)return null;
        for(int columns=(int)Math.Ceiling(Math.Sqrt(frames));columns<=32;columns++)
            if(frames%columns==0)return (columns,512/columns);
        return null;
    }
    public float Time(int index)=>Start+(float)index/Fps;
    internal static void ImportLayout(string path,FxOutput output)
    {
        if(output.Texture is not {} image || !Path.GetFileName(path).Equals("atlas.png",StringComparison.OrdinalIgnoreCase))return;
        string info=Path.Combine(Path.GetDirectoryName(path)??"","frames.json");
        if(!File.Exists(info))return;
        try
        {
            using var stream=File.OpenRead(info);
            if(stream.Length>256*1024)return;
            using var document=JsonDocument.Parse(stream);
            var root=document.RootElement;
            int Int(string key)=>root.TryGetProperty(key,out var value) && value.TryGetInt32(out int result)?result:0;
            int columns=Int("Columns"),rows=Int("Rows"),fps=Int("Fps"),edge=Int("Edge");
            if(columns is >=1 and <=64 && rows is >=1 and <=64 && fps is >=1 and <=120 && edge is >=16 and <=512 &&
                rows*columns==Int("Frames") && rows*edge==image.Height && columns*edge==image.Width &&
                root.TryGetProperty("Layout",out var layout) && layout.GetString()=="row-major")
                (output.Columns,output.Rows,output.Fps)=(columns,rows,fps);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            // Invalid optional metadata must never prevent the user from importing a PNG.
        }
    }
    public string? Validate()
    {
        if(Start<0 || End<=Start || End>30 || Fps is <1 or >120 || Columns is <1 or >64 ||
            Edge is <16 or >2048 || PivotX is <0 or >1 || PivotY is <0 or >1)return "请检查时间、帧率、列数和枢轴。";
        if(Frames>600)return "每次最多导出 600 帧，请缩短区间。";
        if(!Sequence && (Rows*Edge>8192 || Columns*Edge>8192 || (long)Columns*Rows*Edge*Edge>33554432))
            return "图集过大。请缩小单帧、调整列数或选择 PNG 序列。";
        return null;
    }
    public void CopyTile(byte[] source,byte[] sheet,int index)
    {
        int stride=Edge*4;
        int offset=((index/Columns)*Edge*Columns+index%Columns)*stride;
        for(int row=0;row<Edge;row++)Buffer.BlockCopy(source,row*stride,sheet,offset+row*Columns*stride,stride);
    }
    public string FileName(int index)=>Sequence?$"frame-{index:D4}.png":"atlas.png";
    static void SavePng(string path,int w,int h,byte[] pixels)
    {
        var png=new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4)));
        using var stream=File.Open(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);png.Save(stream);
    }
    public async Task<string> Bake(string folder,int seed,Func<float,byte[]> render,Action<int> progress,CancellationToken cancellation)
    {
        if(Validate() is string invalid)throw new InvalidDataException(invalid);
        var output=Path.Combine(folder,"FX-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")[..6]);
        var staging=output+".partial";
        Directory.CreateDirectory(staging);
        var created=new List<string>();
        string FileFor(string name)
        {
            string path=Path.Combine(staging,name);created.Add(path);return path;
        }
        try
        {
            byte[]? atlas=Sequence?null:new byte[Edge*Edge*4*Columns*Rows];
            for(int index=0;index<Frames;index++)
            {
                cancellation.ThrowIfCancellationRequested();
                var pixels=render(Time(index));
                if(atlas!=null)CopyTile(pixels,atlas,index);
                else SavePng(FileFor(FileName(index)),Edge,Edge,pixels);
                progress(index+1);
                await Dispatcher.Yield(DispatcherPriority.Background);
            }
            cancellation.ThrowIfCancellationRequested();
            if(atlas!=null)SavePng(FileFor(FileName(0)),Edge*Columns,Edge*Rows,atlas);
            File.WriteAllText(FileFor("frames.json"),JsonSerializer.Serialize(new {
                Start,End,Fps,Edge,Columns,Rows,Frames,Transparent,Sequence,PivotX,PivotY,Seed=seed,
                Layout="row-major",Alpha=Transparent?"straight":"opaque",
                Samples=Enumerable.Range(0,Frames).Select(i=>new{File=FileName(i),Time=Time(i),
                    X=Sequence?0:i%Columns*Edge,Y=Sequence?0:i/Columns*Edge})
            },new JsonSerializerOptions{WriteIndented=true}));
            Directory.Move(staging,output);
            return output;
        }
        catch
        {
            try{foreach(var path in created)File.Delete(path);Directory.Delete(staging,false);}
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            throw;
        }
    }
    public BitmapSource Read(string folder,int index,ref BitmapSource? atlas)
    {
        static BitmapSource Load(string path)
        {
            using var stream=File.OpenRead(path);
            return BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
        }
        if(Sequence)return Load(Path.Combine(folder,FileName(index)));
        atlas??=Load(Path.Combine(folder,FileName(0)));
        return new CroppedBitmap(atlas,new(index%Columns*Edge,index/Columns*Edge,Edge,Edge));
    }
}

public sealed partial class EffectsPanel
{
    void ExportDialog()
    {
        PauseAt(view.Seconds);
        if(gamePreview.Visibility!=Visibility.Visible)ShowGamePreview();
        bool range=loopTo<=graph.Duration && loopTo>loopFrom;
        var start=TrackNumber(range?loopFrom:0);var end=TrackNumber(range?loopTo:graph.Duration);
        var rate=TrackNumber(24);var columns=TrackNumber(8);
        var pivotX=TrackNumber(.5f);var pivotY=TrackNumber(.5f);
        var sizes=new[]{16,32,64,128,256,512,1024,2048};
        var edge=Choices(sizes.Select(i=>$"{i} × {i}").ToArray(),3,_=>{});
        var type=Choices(["PNG 图集","PNG 序列"],0,i=>columns.IsEnabled=i==0);
        var background=Choices(["透明 · 纯粒子","保留游戏背景"],0,_=>{});
        var note=Label("锁定镜头、种子和挂点。导出当前可见输出，含起点、不含终点。透明模式使用显示空间混合；折射、正片叠底和 HDR 发光建议保留背景。",Dim,11);
        note.TextWrapping=TextWrapping.Wrap;
        var estimate=Label("",Mint,11);estimate.TextWrapping=TextWrapping.Wrap;
        FxSheet? settings=null;
        string? Read()
        {
            settings=null;
            if(!ReadTrack(start,0,graph.Duration+.000001f,out var a) || !ReadTrack(end,0,graph.Duration+.000001f,out var b) || a>=b)
                return $"请输入 0 至 {graph.Duration:0.###} 秒内的区间。";
            if(!ReadTrack(rate,1,120,out var fps) || fps!=(int)fps ||
                !ReadTrack(pivotX,0,1,out var x) || !ReadTrack(pivotY,0,1,out var y))return "请输入整数帧率和有效的枢轴。";
            float cols=1;
            if(type.SelectedIndex==0 && (!ReadTrack(columns,1,64,out cols) || cols!=(int)cols))return "列数应为 1 – 64 的整数。";
            settings=new(a,Math.Min(b,graph.Duration),(int)fps,sizes[edge.SelectedIndex],(int)cols,
                background.SelectedIndex==0,type.SelectedIndex==1,x,y);
            return settings.Validate();
        }
        void Estimate()
        {
            if(Read() is string error){estimate.Text=error;return;}
            var s=settings!;
            int padding=s.Rows*s.Columns-s.Frames;
            estimate.Text=s.Sequence?$"{s.Frames} 张 PNG":$"{s.Frames} 帧   ·   {s.Columns*s.Edge} × {s.Rows*s.Edge} px"+
                (padding>0?$"   ·   尾部 {padding} 空格":"");
        }
        var fit=Act("适合回导 · 512 px 内",()=>{
            Read();
            if(settings==null || FxSheet.Embedded(settings.Frames) is not {} layout)
            {estimate.Text="当前帧数无法无空格排入 512 px 图集，请调整区间或帧率。";return;}
            columns.Text=layout.Columns.ToString();edge.SelectedIndex=Array.FindLastIndex(sizes,s=>s<=layout.Edge);
            type.SelectedIndex=0;Estimate();
        });
        foreach(var input in new[]{start,end,rate,columns,pivotX,pivotY})input.TextChanged+=(_,_)=>Estimate();
        edge.SelectionChanged+=(_,_)=>Estimate();type.SelectionChanged+=(_,_)=>Estimate();
        Estimate();
        bool approved=TrackDialog("导出与回放   /   游戏渲染",field=>{
            field("输出格式",type);field("单帧像素",edge);field("背景",background);
            field("开始 (s)",start);field("结束 (s)",end);field("帧率 1 – 120",rate);field("列数 1 – 64",columns);
            field("枢轴 X 0 – 1",pivotX);field("枢轴 Y 0 – 1",pivotY);
            field("预计输出",estimate);field("内嵌贴图",fit);field("说明",note);
        },Read);
        if(!approved || settings==null)return;
        var folder=new OpenFolderDialog{Title="选择输出位置 · 自动创建子文件夹"};
        if(folder.ShowDialog(Window.GetWindow(this))!=true)return;
        BakeFrames(settings,folder.FolderName);
    }

    void BakeFrames(FxSheet sheet,string folder)
    {
        var snapshot=Draft.Capture(view.Graph).Open();
        var body=new StackPanel{Margin=new Thickness(18)};
        var title=Label("正在准备游戏渲染器…",White);
        var bar=new ProgressBar{Minimum=0,Maximum=sheet.Frames,Height=5,Margin=new Thickness(0,10,0,10)};
        var window=new Window{Title="序列帧出片",Content=body,Owner=Window.GetWindow(this),Background=Back,
            Width=410,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false};
        using var stop=new CancellationTokenSource();
        Put(body,title);Put(body,bar);Put(body,Act("取消导出",()=>stop.Cancel()));
        string? output=null;bool completed=false;
        window.Closing+=(_,e)=>{if(!completed){stop.Cancel();e.Cancel=true;}};
        window.Loaded+=async (_,_)=>{
            try
            {
                while(!gamePreview.DeviceReady)
                {
                    if(gamePreview.DeviceFailed || !gamePreview.IsVisible)throw new InvalidOperationException("请确认游戏渲染器可用。");
                    await Task.Delay(80,stop.Token);
                }
                output=await sheet.Bake(folder,snapshot.Seed,t=>gamePreview.CaptureEffect(snapshot,t,sheet.Edge,sheet.Transparent),
                    n=>{bar.Value=n;title.Text=$"渲染第 {n} / {sheet.Frames} 帧   ·   {sheet.Edge} px";},stop.Token);
            }
            catch(OperationCanceledException){status.Text="导出已取消。";}
            catch(Exception ex){status.Text="导出未完成   ·   "+ex.GetBaseException().Message;}
            finally{completed=true;window.Close();}
        };
        window.ShowDialog();
        if(output!=null){status.Text="已导出   ·   "+output;PlaybackFrames(sheet,output);}
    }

    void PlaybackFrames(FxSheet sheet,string directory)
    {
        var panel=new DockPanel{Margin=new Thickness(12)};
        var window=new Window{Title=$"回放导出文件   /   {sheet.Frames} 帧   ·   {sheet.Fps} fps",Content=panel,
            Owner=Window.GetWindow(this),Background=Back,Width=610,Height=620,MinWidth=410,MinHeight=360,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        var filename=new TextBox{Text=directory,IsReadOnly=true,Padding=new Thickness(4)};
        DockItem(panel,filename,Dock.Bottom);
        var tools=new WrapPanel();DockItem(panel,tools,Dock.Bottom);
        var seek=new Slider{Minimum=0,Maximum=sheet.Frames-1,TickFrequency=1,IsSnapToTickEnabled=true,
            IsMoveToPointEnabled=true,Margin=new Thickness(0,8,0,8)};
        DockItem(panel,seek,Dock.Bottom);
        var image=new Image{Stretch=Stretch.Uniform};
        var stage=new Border{Background=Brushes.DimGray,Child=image};DockItem(panel,stage);
        var label=Label("",White);
        BitmapSource? atlas=null;
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1d/sheet.Fps)};
        bool seam=false;
        void Show(int index)
        {
            try
            {
                image.Source=sheet.Read(directory,index,ref atlas);
                label.Text=$"{index+1} / {sheet.Frames}   ·   {sheet.Time(index):0.###} s";
            }
            catch(Exception ex){timer.Stop();label.Text=ex.GetBaseException().Message;}
        }
        timer.Tick+=(_,_)=>seek.Value=seam?(seek.Value==0?sheet.Frames-1:0):((int)seek.Value+1)%sheet.Frames;
        seek.ValueChanged+=(_,_)=>Show((int)seek.Value);
        seek.PreviewMouseLeftButtonDown+=(_,_)=>timer.Stop();
        Put(tools,Act("播放 / 暂停",()=>{if(timer.IsEnabled)timer.Stop();else timer.Start();}));
        var toggle=Act("首尾接缝");
        toggle.Click+=(_,_)=>{
            seam=!seam;toggle.Content=seam?"全段回放":"首尾接缝";seek.Value=0;
            timer.Interval=TimeSpan.FromSeconds(seam?.35:1d/sheet.Fps);timer.Start();
        };
        Put(tools,toggle);
        foreach(var (name,brush) in new[]{("黑",Brushes.Black),("灰",Brushes.DimGray),("白",Brushes.White)})
            Put(tools,Act(name,()=>stage.Background=brush));
        Put(tools,label);
        window.Closed+=(_,_)=>timer.Stop();
        Show(0);timer.Start();window.ShowDialog();
    }
}

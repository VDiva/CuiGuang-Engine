using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Editor;
using Microsoft.Win32;
using static CuiGuang.Editor.Kit;
using Path = System.IO.Path;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    ModelActionPreview? actionPreview;
    UIElement? editingContent;

    void EnterActionPreview(string file,ModelActionPreview.Source source,string reason)
    {
        var preview=new ModelActionPreview(file,source,reason,Open,()=>_=OpenPath(file,true),
            ()=>_=SaveSourceGlb(file,source),configureRig:()=>ConfigureRig(file));
        editingContent??=(UIElement)Content;
        actionPreview?.Dispose();
        actionPreview=preview;
        savedVersion=version;
        Title=$"{Path.GetFileName(file)}    /    淬光 Studio · 模型工作台 · 动画预览";
        Content=preview;
    }

    void ExitActionPreview()
    {
        if(actionPreview==null) return;
        actionPreview.Dispose();
        actionPreview=null;
        Content=editingContent;
        editingContent=null;
    }

    async Task SaveSourceGlb(string file,ModelActionPreview.Source source)
    {
        var dialog=new SaveFileDialog
        {
            InitialDirectory=assets,Filter="GLB 模型|*.glb",AddExtension=true,OverwritePrompt=true,
            FileName=Path.GetFileNameWithoutExtension(file)+"-全部动作.glb"
        };
        if(dialog.ShowDialog(this)!=true) return;
        await BlockUi("正在保存模型…",async ()=>
        {
            string target=dialog.FileName;
            if(string.Equals(file,target,StringComparison.OrdinalIgnoreCase) ||
               !Path.GetExtension(target).Equals(".glb",StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请使用新的 GLB 文件名，保留原始模型。");
            await Task.Run(()=>source.Save(target));
            actionPreview?.Message("已另存全部动作和模型到 "+target);
            try { Console.WriteLine("saved"); Console.Out.Flush(); } catch(IOException) { }
        });
    }
}

// Preserve runtime-supported tracks (such as animated scene nodes or four-weight
// skins) intact. They cannot be represented by the rotation-only authoring rig.
internal sealed class ModelActionPreview : DockPanel, IDisposable
{
    internal sealed record Source(StateActor Actor,ModelInspection.Clip[] Clips,(string Name,string? Parent)[] Joints)
    {
        internal void Save(string target)
        {
            bool existed=File.Exists(target);
            var previous=File.GetLastWriteTimeUtc(target);
            string temp=Path.Combine(Path.GetDirectoryName(target)!,".model-"+Guid.NewGuid().ToString("N")+".glb");
            try
            {
                File.WriteAllBytes(temp,Actor.Animator.Data);
                if(ModelFiles.ReadSource(temp).LogicalAnimations.Count!=Clips.Length)
                    throw new InvalidDataException("模型回读时动作数量不匹配，已取消保存。");
                if(File.GetLastWriteTimeUtc(target)!=previous) throw new IOException("保存期间目标文件已改变。");
                File.Move(temp,target,overwrite:existed);
            }
            finally { File.Delete(temp); }
        }
    }

    internal static Source? Read(string source)
    {
        var model=ModelFiles.ReadSource(source);
        int first=model.LogicalAnimations.ToList().FindIndex(c=>c.Duration>0);
        if(first<0) return null;
        return FromModel(model,first);
    }

    internal static Source FromModel(SharpGLTF.Schema2.ModelRoot model,int first)
    {
        var joints=model.LogicalSkins.SelectMany(s=>s.Joints).Distinct().ToHashSet();
        var links=joints.Where(j=>!string.IsNullOrWhiteSpace(j.Name)).Select(j=>
        {
            var parent=j.VisualParent;
            while(parent!=null && !joints.Contains(parent)) parent=parent.VisualParent;
            return (j.Name,parent?.Name);
        }).ToArray();
        return new(ModelPosePreview.Load(model,first),ModelInspection.Describe(model).clips,links);
    }

    readonly Source source;
    readonly Grid viewport=new() { Background=B("#272B32"),ClipToBounds=true,Focusable=true };
    readonly Image image=new() { Stretch=Stretch.Fill };
    readonly System.Windows.Shapes.Path overlay=new() { Stroke=B("#67D3FF"),StrokeThickness=2,IsHitTestVisible=false };
    readonly TextBlock status=Text("",Soft),time=Text("", "#87C2FF"),title=Text("",Fg,14,true);
    readonly Slider slider=new() { Minimum=0,Maximum=1,IsMoveToPointEnabled=true };
    readonly DispatcherTimer timer=new() { Interval=TimeSpan.FromMilliseconds(16) };
    readonly Stopwatch clock=new();
    readonly StateRenderer renderer;
    readonly Button play,rig;
    readonly ListBox list;
    WriteableBitmap? bitmap;
    Geometry? pendingBones;
    bool showBones=true,updating,dirty,disposed;
    double offset;
    int index;
    ModelInspection.Clip Current=>source.Clips[index];
    internal bool Playing=>timer.IsEnabled;
    int pendingClip=-1,renderedClip=-1;
    internal bool HasFrame=>bitmap!=null && renderedClip==index;
    internal string RenderStatus=>$"{viewport.ActualWidth}×{viewport.ActualHeight} · {status.Text}";
    internal int ClipCount=>source.Clips.Length;
    internal int SelectedClip=>index;

    internal ModelActionPreview(string file,Source source,string reason,Action open,Action editStatic,Action save,
        int? embeddedClip=null,Action? configureRig=null)
    {
        this.source=source;
        index=embeddedClip??Array.FindIndex(source.Clips,c=>c.duration>0);
        void Add(UIElement child,Dock side) { SetDock(child,side);Children.Add(child); }
        Button Button(string label,Action click)
        {
            var button=Btn(label,"",click).Margin(3);
            button.Height=30;
            button.Background=B("#30363F");
            return button;
        }
        var tools=Row(Button("打开模型",open),Button("另存全部动作 GLB",save),Button("编辑静态副本",editStatic));
        if(configureRig!=null) tools.Children.Add(Button("复用动作",configureRig));
        if(embeddedClip==null)
            Add(Box(Docked(Caption("cube","模型工作台", "#87C2FF").Margin(12),tools,
                Text(Path.GetFileName(file)+"    /    动画预览",Fg,13,true).Margin(8)), "#191D22",46),Dock.Top);
        status.Text="右键环绕  ·  滚轮缩放  ·  空格播放或暂停";
        Add(Box(status.Margin(12,0),"#191D22",32),Dock.Bottom);
        var side=new DockPanel { Width=272,Background=B("#21252B") };
        var note=Text("动画只读  ·  "+reason+"\n「编辑静态副本」只保留网格和材质。",Soft,12).Margin(14,15);
        note.TextWrapping=TextWrapping.Wrap;
        note.LineHeight=20;
        note.MaxHeight=140;
        note.ToolTip=note.Text;
        SetDock(note,Dock.Bottom);side.Children.Add(note);
        var heading=Text($"动作片段    {source.Clips.Length}",Fg,13,true).Margin(14,16);
        SetDock(heading,Dock.Top);side.Children.Add(heading);
        list=ModelStudio.ActionList(source.Clips.Select(c=>(c.name,(double)c.duration)),index,Select);
        side.Children.Add(list.Margin(10,0));
        if(embeddedClip==null) Add(side,Dock.Right);
        play=Button("播放",Toggle);
        play.Width=76;
        play.Background=B(Active);
        time.Width=154;
        Add(Box(Docked(play,time.Margin(12,0),slider.Margin(12,0)).Margin(10,6),"#21252B",56),Dock.Bottom);
        rig=Button("隐藏骨骼",()=>
        {
            showBones=!showBones;
            UpdateRig();
            Draw();
        });
        rig.Visibility=source.Joints.Length>0?Visibility.Visible:Visibility.Collapsed;
        viewport.Children.Add(image);
        viewport.Children.Add(overlay);
        var bar=Docked(null,rig,title.Margin(10,4)).Margin(10,10);
        bar.VerticalAlignment=VerticalAlignment.Top;
        viewport.Children.Add(bar);
        Children.Add(viewport);
        var actor=source.Actor;
        actor.Zoom=1.35f;
        Point last=default;
        viewport.MouseRightButtonDown+=(_,e)=>{last=e.GetPosition(viewport);viewport.Focus();viewport.CaptureMouse();};
        viewport.MouseMove+=(_,e)=>
        {
            if(!viewport.IsMouseCaptured)return;
            var p=e.GetPosition(viewport);
            actor.Yaw-=(float)(p.X-last.X)*.009f;
            actor.Pitch=Math.Clamp(actor.Pitch+(float)(p.Y-last.Y)*.009f,-1.5f,1.5f);
            last=p;
            Draw();
        };
        viewport.MouseRightButtonUp+=(_,_)=>viewport.ReleaseMouseCapture();
        viewport.MouseWheel+=(_,e)=>{actor.Zoom=Math.Clamp(actor.Zoom*(e.Delta>0?.87f:1.15f),.22f,6);Draw();};
        slider.ValueChanged+=(_,_)=>{if(!updating){Pause();Draw();}};
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Space){e.Handled=true;Toggle();}};
        timer.Tick+=(_,_)=>Seek((offset+clock.Elapsed.TotalSeconds/Current.duration)%1);
        renderer=new StateRenderer(Dispatcher,Present);
        viewport.SizeChanged+=(_,_)=>Draw();
        IsVisibleChanged+=(_,_)=>{if(!IsVisible) Pause();else if(IsLoaded) Draw();};
        Loaded+=(_,_)=>{viewport.Focus();Seek(0);};
    }

    void UpdateRig()
    {
        rig.Content=showBones?"隐藏骨骼":"显示骨骼";
        overlay.Visibility=showBones?Visibility.Visible:Visibility.Collapsed;
    }

    internal void Select(int next)
    {
        if(index==next) return;
        bool playing=timer.IsEnabled;
        Pause();
        index=next;
        list.SelectedIndex=next;
        Seek(0);
        if(playing) Toggle();
    }

    void Seek(double value)
    {
        updating=true;
        slider.Value=value;
        updating=false;
        Draw();
    }

    internal void Toggle()
    {
        if(timer.IsEnabled) { Pause();return; }
        if(Current.duration<=0) return;
        offset=slider.Value>=1?0:slider.Value;
        clock.Restart();
        timer.Start();
        play.Content="暂停";
    }

    void Pause()
    {
        timer.Stop();
        clock.Stop();
        play.Content="播放";
    }

    public void Message(string message) {status.Text=message;status.ToolTip=message;}

    void Draw()
    {
        if(disposed || !IsVisible || viewport.ActualWidth<2 || viewport.ActualHeight<2) return;
        var actor=source.Actor;
        title.Text=Current.name;
        time.Text=$"{slider.Value*Current.duration:0.00} / {Current.duration:0.00} 秒    {Current.fps} fps";
        play.IsEnabled=Current.duration>0;
        if(dirty) return;
        try
        {
            actor.Seek(index,(float)slider.Value);
            var frame=actor.Frame((int)viewport.ActualWidth,(int)viewport.ActualHeight);
            if(!renderer.Submit(actor.Scene,frame)) { dirty=true;return; }
            pendingClip=index;
            pendingBones=showBones && source.Joints.Length>0 ? Bones(frame) : null;
        }
        catch(Exception e) { Pause();Message(e.GetBaseException().Message); }
    }

    Geometry Bones(RenderFrame frame)
    {
        var transform=frame.View*frame.Projection;
        Point? Project(string? name)
        {
            if(name==null || !source.Actor.Animator.TryGetBoneWorldMatrix(name,out var world)) return null;
            var p=Vector4.Transform(new Vector4(world.Translation,1),transform);
            if(p.W<=0) return null;
            return new((1+p.X/p.W)*frame.Width*.5,(1-p.Y/p.W)*frame.Height*.5);
        }
        var geometry=new StreamGeometry();
        using var context=geometry.Open();
        foreach(var (name,parent) in source.Joints)
        {
            if(Project(name) is not {} end) continue;
            var start=Project(parent)??new Point(end.X-2,end.Y);
            context.BeginFigure(start,false,false);
            context.LineTo(end,true,false);
            context.LineTo(new Point(end.X+2,end.Y),true,false);
        }
        return geometry;
    }

    void Present(RenderFrame frame,byte[]? pixels,Exception? error)
    {
        if(disposed) return;
        if(pixels==null) { Pause();dirty=false;Message(error?.Message??"动画预览失败。");return; }
        if(bitmap==null || bitmap.PixelWidth!=frame.Width || bitmap.PixelHeight!=frame.Height)
            image.Source=bitmap=new WriteableBitmap(frame.Width,frame.Height,96,96,PixelFormats.Bgra32,null);
        bitmap.WritePixels(new Int32Rect(0,0,frame.Width,frame.Height),pixels,frame.Width*4,0);
        renderedClip=pendingClip;
        overlay.Data=pendingBones;
        if(dirty) { dirty=false;Draw(); }
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        Pause();
        renderer.Dispose();
    }
}

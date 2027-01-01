using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using CuiGuang.Core;
using CuiGuang.Editor;
using Microsoft.Win32;
using SharpGLTF.Schema2;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelRigWindow : Window
{
    const string Panel="#21252B",Head="#191D22",Blue="#87C2FF",Warning="#FFBA88";
    readonly string? project;
    readonly bool hosted;
    bool shuttingDown,closed,dialogOpen;
    string file="";
    readonly TextBlock fileLabel=Text("",Fg,13,true);
    readonly DockPanel body=new();
    readonly DockPanel settings=new() { Width=300,Background=B(Panel) };
    readonly StackPanel motion=new();
    readonly Grid center=new();
    readonly TextBlock feedback=Text(""),summary=Text("",Soft),previewTitle=Text("",Blue,13,true);
    readonly HashSet<RigAsset> changed=[];
    readonly Button targetTab,sourceTab,saveRig;
    RigAsset target=null!;
    RigAsset? source;
    RigAsset Editing=>editSource?source!:target;
    ModelActionPreview? viewport;
    int selected;
    bool busy,editSource,rootMotion,checking;
    byte[]? previewData;
    readonly TextBox clipName=Field(),scale=Field();
    readonly CheckBox motionToggle=new() {Content="跟随根骨骼位移",Margin=new(2,6,2,4)};
    readonly CheckBox armToggle=new() {Content="校正 T / A 姿势",Margin=new(2,6,2,4),
        ToolTip="按人形角色两臂的静止方向校正上臂、前臂和手。适合一个平举、另一个斜放的骨架。"};
    readonly CheckBox feetToggle=new() {Content="运行时双脚贴地",Margin=new(2,6,2,4),
        ToolTip="仅用于直接引用。按腿长估算脚掌高度，在场景中探测地面碰撞体，抬脚时减弱修正。"};
    readonly TextBlock matchStatus=Text("",Soft);
    readonly TextBlock mapStatus=Text("",Soft,11.5);
    readonly Button previewButton,outputButton,allButton;

    internal static int Run(string[] args)
    {
        bool test=args[0]=="--check-model-rig";
        int exit=0;
        var thread=new Thread(()=>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(
                    new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                if(test) {Check(args[1]);return;}
                var file=ProjectDatabase.Inside(Path.Combine(args[1],"Assets"),args[2]);
                new ModelRigWindow(args[1],file).ShowDialog();
            }
            catch(Exception error)
            {
                exit=1;
                if(test) Console.Error.WriteLine(error);
                else MessageBox.Show(error.Message,"骨架与动作复用",MessageBoxButton.OK,MessageBoxImage.Warning);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return exit;
    }

    internal static ModelRigWindow Prewarm(string root)
    {
        var window=new ModelRigWindow(string.IsNullOrEmpty(root)?null:root,null);
        // Create the HWND and lay out the empty shell without showing a window
        // or starting an animation renderer before a model has been requested.
        new WindowInteropHelper(window).EnsureHandle();
        var size=new Size(window.Width,window.Height);
        window.body.Measure(size);
        window.body.Arrange(new Rect(size));
        return window;
    }

    public ModelRigWindow(string? project,string? file)
    {
        this.project=project;
        hosted=file==null;
        SetFile(file??"");
        Width=Math.Min(1310,SystemParameters.WorkArea.Width*.96);
        Height=Math.Min(840,SystemParameters.WorkArea.Height*.94);
        MinWidth=1000;MinHeight=600;
        Background=B("#181B20");Foreground=B(Fg);
        FontFamily=new("Microsoft YaHei UI");FontSize=12.5;
        UseLayoutRounding=true;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        foreach(var resource in new[]{"Styles.xaml","Settings/Controls.xaml"})
            Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source=new Uri($"/CuiGuang.StudioBridge;component/{resource}",UriKind.Relative) });
        Content=body;
        targetTab=Command("目标骨架",()=>ShowSettings(false));
        sourceTab=Command("来源骨架",()=>ShowSettings(true));
        saveRig=Command("保存 Rig 设置",()=>SaveSettings(Editing),true);
        previewButton=Command("在目标上预览",()=>_=Preview(),true);
        outputButton=Command("另存当前动作和模型",()=>ChooseOutput(false));
        allButton=Command("另存全部动作和模型",()=>ChooseOutput(true));
        var top=Docked(Caption("tree","骨架与动作复用",Blue).Margin(14),summary.Margin(14),fileLabel.Margin(12));
        Dock(body,Box(top,Head,47),System.Windows.Controls.Dock.Top);
        Dock(body,Box(feedback.Margin(14),Head,34),System.Windows.Controls.Dock.Bottom);
        Dock(body,settings,System.Windows.Controls.Dock.Left);
        Dock(body,new Border {Background=B(Panel),Width=282,Child=Scroll(motion.Margin(12,4,12,14))},System.Windows.Controls.Dock.Right);
        body.Children.Add(Below(Box(previewTitle.Margin(14),Panel,38),center));
        scale.Text="1";
        scale.TextChanged+=(_,_)=>InvalidatePreview();
        clipName.TextChanged+=(_,_)=>InvalidatePreview();
        motionToggle.Click+=(_,_)=>{rootMotion=motionToggle.IsChecked==true;InvalidatePreview();UpdateMatch();};
        armToggle.Click+=(_,_)=>InvalidatePreview();
        if(file!=null) Loaded+=async (_,_)=>{if(!checking)await Initialize(file);};
        Closing+=(_,e)=>
        {
            if(busy || dialogOpen || !checking && changed.Count>0 && !Discard("还有未保存的 Rig 设置。要放弃这些设置并关闭吗？"))
            {
                e.Cancel=true;
                return;
            }
            if(!hosted || shuttingDown) return;
            e.Cancel=true;
            if(viewport?.Playing==true) viewport.Toggle();
            Hide();
            if(changed.Count>0) ClearDocument();
        };
        Closed+=(_,_)=>{closed=true;viewport?.Dispose();};
    }

    void SetFile(string path)
    {
        file=path;
        fileLabel.Text=Path.GetFileName(file);
        Title=(file.Length==0?"":fileLabel.Text+"    /    ")+"淬光 Studio · 骨架与动作复用";
    }

    internal async Task OpenOrActivate(string file)
    {
        if(shuttingDown || closed || dialogOpen) return;
        file=Path.GetFullPath(file);
        if(!IsVisible) Show();
        if(WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        if(!checking) Activate();
        if(busy) return;
        bool same=target!=null && string.Equals(this.file,file,StringComparison.OrdinalIgnoreCase);
        if(same && target!.Rig.IsCurrent() && (source==null || source.Rig.IsCurrent())) return;
        if(changed.Count>0 && !Discard(same?"模型、动作来源或 Rig 配置已在外部修改。放弃未保存的设置并重新加载吗？":
            "还有未保存的 Rig 设置。要放弃这些设置并切换模型吗？")) return;
        await Initialize(file);
    }

    internal bool Shutdown()
    {
        shuttingDown=true;
        if(!closed && !busy && !dialogOpen) Close();
        return closed;
    }

    void ClearDocument()
    {
        sharedController=null;
        viewport?.Dispose();viewport=null;
        center.Children.Clear();
        config.Children.Clear();
        motion.Children.Clear();
        settings.Visibility=Visibility.Collapsed;
        summary.Text=previewTitle.Text="";
        SetFile("");
        target=null!;source=null;
        changed.Clear();
        previewData=null;
        editSource=rootMotion=false;
        armToggle.IsChecked=false;
        feetToggle.IsChecked=false;
        selected=0;
        motionToggle.IsChecked=false;
        scale.Text="1";
        clipName.Text="";
    }

    static TextBox Field()=>new() {Height=29,Margin=new(2),VerticalContentAlignment=VerticalAlignment.Center};
    static TextBlock Hint(string message)
    {
        var t=Text(message,Soft,12).Margin(2,6);
        t.TextWrapping=TextWrapping.Wrap;t.LineHeight=20;
        return t;
    }
    static TextBlock Heading(string message)=>Text(message,Fg,13,true).Margin(2,13,2,7);
    static void Dock(DockPanel host,UIElement el,Dock side)
    {
        DockPanel.SetDock(el,side);
        host.Children.Add(el);
    }
    static UniformGrid Pair(UIElement first,UIElement second)
    {
        var row=new UniformGrid {Columns=2};
        row.Children.Add(first);row.Children.Add(second);
        return row;
    }
    Button Command(string text,Action click,bool primary=false)
    {
        var b=Btn(text,"",()=>
        {
            if(busy) return;
            try {click();}
            catch(Exception e) {Tell(e.Message,true);}
        });
        b.Background=B(primary?Active:"#323943");
        b.Height=31;b.Margin=new(2);
        return b;
    }
    void Tell(string text,bool failed=false)
    {
        feedback.Text=text;
        feedback.Foreground=B(failed?Warning:"#B6D5EA");
        feedback.ToolTip=text;
    }
    static void Notify(string text)
    {
        try {Console.WriteLine(text);Console.Out.Flush();} catch(IOException) { }
    }
    bool Modal(Func<bool> show)
    {
        dialogOpen=true;
        try { return show(); }
        finally { dialogOpen=false; }
    }

    bool Discard(string text)=>Modal(()=>MessageBox.Show(this,text,"骨架设置",MessageBoxButton.YesNo,
        MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes);

    async Task Work(string label,Func<Task> job)
    {
        if(busy) return;
        try
        {
            busy=true;body.IsEnabled=false;Cursor=Cursors.Wait;
            Tell(label);
            await job();
        }
        catch(Exception e) when(!checking)
        {
            Tell(e.Message,true);
            if(target==null)
            {
                center.Children.Clear();
                center.Children.Add(Hint(e.Message).Margin(20,20));
            }
        }
        finally {busy=false;body.IsEnabled=true;Cursor=null;}
    }

    Task Initialize(string path)=>Work("正在读取模型与骨架…",async ()=>
    {
        // Keep the current document usable if the requested file cannot load.
        var asset=await Task.Run(()=>new RigAsset(project,path));
        ClearDocument();
        SetFile(asset.FileName);
        target=asset;
        settings.Visibility=Visibility.Visible;
        summary.Text=$"{target.Rig.Bones.Count} 个骨骼节点    ·    {target.Clips.Length} 段原有动作";
        ShowSettings(false);
        ShowMotion();
        var pose=await Task.Run(target.InspectionPose);
        SetPreview(pose,pose!=null && pose.Clips.Length>target.Clips.Length?pose.Clips.Length-1:target.InitialClip,false);
        Tell(target.Rig.Configured?"已加载模型的 Rig 配置。":"已自动识别骨架。请检查映射，确认后保存设置。");
    });

    void SetPreview(ModelActionPreview.Source? data,int clip,bool transferred)
    {
        viewport?.Dispose();viewport=null;
        center.Children.Clear();
        previewTitle.Text=transferred?"复用预览    /    "+target.Name:"原模型    /    "+target.Name;
        if(data==null)
        {
            center.Children.Add(Hint(target.HasMesh?"没有可映射的骨架节点。":"纯动作文件可保存 Rig，然后在目标模型中选作动作来源。").Margin(22,18));
            return;
        }
        viewport=new ModelActionPreview(file,data,"",()=>{},()=>{},()=>{},embeddedClip:clip);
        center.Children.Add(viewport);
        if(transferred) viewport.Toggle();
    }

    void InvalidatePreview()
    {
        if(previewData!=null)
        {
            previewData=null;
            if(viewport?.Playing==true) viewport.Toggle();
            previewTitle.Text="设置已更改    /    请重新预览";
        }
    }

    void SaveSettings(RigAsset asset)
    {
        asset.CheckUnchanged();
        asset.Rig.Validate();
        asset.Rig.Save();
        changed.Remove(asset);
        saveRig.Content="已保存 Rig";
        Tell($"已保存「{asset.Name}」的骨架设置，后续复用动作时会自动载入。");
        Notify(hosted?"rigSettings":"saved");
    }

    void ChooseSource()
    {
        var select=new OpenFileDialog
        {
            Title="选择提供动作的模型或动画",InitialDirectory=project==null?Path.GetDirectoryName(file):Path.Combine(project,"Assets"),
            Filter="动画来源|*.cgmodel;*.glb;*.gltf;*.fbx;*.cganim",CheckFileExists=true
        };
        if(!Modal(()=>select.ShowDialog(this)==true)) return;
        if(source!=null && changed.Contains(source) && !Discard("来源骨架配置尚未保存，确定要更换来源吗？"))return;
        _=LoadSource(select.FileName);
    }

    Task LoadSource(string path,MotionLink? recall=null)=>Work("正在读取动作来源…",async ()=>
    {
        if(string.Equals(Path.GetFullPath(file),Path.GetFullPath(path),StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择另一个模型作为动作来源。同模型裁剪请使用「关键帧动画」。");
        var next=await Task.Run(()=>new RigAsset(project,path));
        if(next.Clips.Length==0) throw new InvalidDataException("所选模型没有动作。请选择带动画的 .cgmodel、FBX、GLB、glTF 或角色动画。");
        int initial=recall?.SourceIndex(next)??next.InitialClip;
        var controller=recall?.Controller?.Resolve(project!);
        if(source!=null) changed.Remove(source);
        source=next;
        sharedController=controller;
        selected=initial;
        rootMotion=recall?.RootMotion==true;
        armToggle.IsChecked=recall?.AlignArms==true;
        feetToggle.IsChecked=recall?.Direct?.Feet!=null;
        motionToggle.IsChecked=rootMotion;
        scale.Text=recall?.Scale.ToString("0.####",CultureInfo.InvariantCulture)??SuggestedScale();
        clipName.Text=recall?.Name??source.Clips[selected].name;
        InvalidatePreview();
        ShowSettings(false);
        ShowMotion();
        Tell($"已读入 {source.Clips.Length} 段动作。请检查对应关系，再点「在目标上预览」。");
    });

    string SuggestedScale()
    {
        float ratio=target.Rig.Height/(source?.Rig.Height??0);
        return (float.IsFinite(ratio) && ratio is >0 and <=100?ratio:1).ToString("0.####",CultureInfo.InvariantCulture);
    }

    void ShowMotion()
    {
        motion.Children.Clear();
        foreach(var field in new[]{clipName,scale})
            if(field.Parent is DockPanel parent) parent.Children.Remove(field);
        ShowCurrentLink();
        motion.Children.Add(Heading("动作来源"));
        if(!target.HasMesh || target.Rig.Bones.Count==0)
        {
            motion.Children.Add(Hint("请从有骨架或节点层级的目标模型打开 Rig 设置。"));
            return;
        }
        if(source!=null)
        {
            var label=Text(Path.GetFileName(source.FileName),Blue).Margin(2,3);
            label.ToolTip=source.FileName;
            motion.Children.Add(label);
        }
        motion.Children.Add(Command(source==null?"选择来源模型或动作…":"更换来源…",ChooseSource,source==null));
        if(source==null)
        {
            motion.Children.Add(Hint("选择带动作的 .cgmodel、FBX、GLB、glTF 或 .cganim 文件。\n\n人形角色按身体部位复用动作，通用骨架按名称匹配。可以在来源和目标之间切换，检查各自的骨架设置。"));
            if(target.Clips.Length>0 && viewport==null)
                motion.Children.Add(Hint($"当前目标已有 {target.Clips.Length} 段动作，另存时会全部保留。"));
            return;
        }
        motion.Children.Add(Heading($"来源动作    {source.Clips.Length}"));
        var list=ModelStudio.ActionList(source.Clips.Select(c=>(c.name,(double)c.duration)),selected,i=>
        {
            bool resume=previewData!=null && viewport?.Playing==true;
            selected=i;
            clipName.Text=source.Clips[i].name;
            InvalidatePreview();
            if(resume && previewButton.IsEnabled) _=Preview();
        });
        list.MaxHeight=148;
        list.MouseDoubleClick+=(_,_)=>{if(previewButton.IsEnabled && !busy) _=Preview();};
        motion.Children.Add(list);
        motion.Children.Add(Docked(Text("新动作名",Soft).Margin(3,0,6,0),null,clipName));
        motion.Children.Add(Heading("重定向"));
        matchStatus.TextWrapping=TextWrapping.Wrap;matchStatus.LineHeight=19;
        motion.Children.Add(matchStatus.Margin(2,3));
        motion.Children.Add(armToggle);
        motion.Children.Add(motionToggle);
        motion.Children.Add(Docked(Text("位移倍率",Soft).Margin(3,0,6,0),null,scale));
        var estimate=Command("按身高",()=>scale.Text=SuggestedScale());
        motion.Children.Add(Pair(estimate,Command("按腿长",()=>
        {
            if(!target.Rig.Humanoid || !source.Rig.Humanoid || source.Rig.LegLength<=0 || target.Rig.LegLength<=0)
                throw new InvalidDataException("请先映射双方的人形大腿、小腿和脚。");
            scale.Text=(target.Rig.LegLength/source.Rig.LegLength).ToString("0.####",CultureInfo.InvariantCulture);
            Tell("已按双方双腿的平均骨长换算位移。勾选「跟随根骨骼位移」后预览。");
        })));
        motion.Children.Add(Hint("关闭根位移可制作原地动作。刚体部件的位移也会乘以此倍率。"));
        motion.Children.Add(previewButton);
        ShowLinkOptions(source);
        motion.Children.Add(Heading("另存 GLB"));
        motion.Children.Add(outputButton);
        if(source.Clips.Length>1) motion.Children.Add(allButton);
        motion.Children.Add(Hint("保留目标模型及原有动作，追加复用的动作。重名动作自动加序号。"));
        UpdateMatch();
    }

    float TranslationScale()
    {
        if(!float.TryParse(scale.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out var factor) ||
           !float.IsFinite(factor) || factor is <0 or >100)
            throw new InvalidDataException("位移倍率须为 0 至 100。");
        return factor;
    }

    Func<byte[]> Prepare(bool all)
    {
        float factor=TranslationScale();
        var input=source??throw new InvalidOperationException("请先选择来源模型。");
        var map=Mapping();
        var name=clipName.Text.Trim();
        if(!all && name.Length==0) throw new InvalidDataException("请输入新动作名称。");
        int clip=selected;
        bool moveRoot=rootMotion;
        bool align=armToggle.IsChecked==true;
        return ()=>target.Transfer(input,all?Enumerable.Range(0,input.Clips.Length):[clip],map,moveRoot,factor,
            all?null:name,alignArms:align);
    }

    Task Preview()=>Work("正在把动作应用到目标骨架…",async ()=>
    {
        var bake=Prepare(false);
        var data=await Task.Run(bake);
        int index=target.Clips.Length;
        var sample=await Task.Run(()=>ModelActionPreview.FromModel(ModelRoot.ParseGLB(data),index));
        SetPreview(sample,index,true);
        previewData=data;
        Tell($"正在预览「{sample.Clips[index].name}」 · {sample.Clips[index].duration:0.##} 秒。原文件保持不变。");
    });

    void ChooseOutput(bool all)
    {
        var dialog=new SaveFileDialog
        {
            Filter="GLB 模型|*.glb",AddExtension=true,InitialDirectory=Path.GetDirectoryName(target.FileName),
            FileName=target.Name+"-"+(all?"全部动作":"复用动作")+".glb",OverwritePrompt=false,Title="另存带动作的目标模型"
        };
        if(Modal(()=>dialog.ShowDialog(this)==true)) _=Export(dialog.FileName,all);
    }

    Task Export(string path,bool all)=>Work("正在生成并校验带动作的模型…",async ()=>
    {
        var bake=Prepare(all);
        var data=!all && previewData!=null?previewData:await Task.Run(bake);
        source!.CheckUnchanged();
        string? warning=null;
        string output=await Task.Run(()=>target.SaveModel(path,data,all?source.Clips.Length:1,out warning));
        Tell(warning??"已保存 "+output,warning!=null);
        Notify(hosted?$"rigResult:{target.Clips.Length}:{output}":"rigSaved:"+output);
    });
}

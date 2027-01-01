using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Editor;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    // Indices are authoritative. Different source takes can share the same display name.
    internal static ListBox ActionList(IEnumerable<(string Name, double Seconds)> clips, int index, Action<int> select)
    {
        var list=new ListBox { Background=B(Head), Margin=new(2), HorizontalContentAlignment=HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(list,ScrollBarVisibility.Disabled);
        foreach(var (name,seconds) in clips)
        {
            var length=Text(seconds>0?$"{seconds:0.##} 秒":"空",Soft,11.5).Margin(6,0,3,0);
            var label=Text(name);
            var item=new ListBoxItem
            {
                Content=Docked(Text($"{list.Items.Count+1:00}",Blue,11).Margin(3,0,7,0),length,label),
                HorizontalContentAlignment=HorizontalAlignment.Stretch, Height=29, ToolTip=name
            };
            TextSearch.SetText(item,name);
            list.Items.Add(item);
        }
        list.SelectedIndex=index;
        list.Loaded+=(_,_)=>list.ScrollIntoView(list.SelectedItem);
        list.SelectionChanged+=(_,_)=>{ if(list.SelectedIndex>=0) select(list.SelectedIndex); };
        return list;
    }

    FrameworkElement BuildActionSelector()
    {
        var panel=new StackPanel();
        var list=ActionList(model.Clips.Select(c=>(c.Name,c.Keys.Count==0?0:(double)c.EndFrame/c.Fps)),
            model.ActiveClip,i=>Guard(()=>SwitchAction(i)));
        list.MaxHeight=151;
        panel.Children.Add(list);
        if(model.Bones.Count==0) return panel;
        if((path??originalFile) is {} file)
            panel.Children.Add(Command("配置 Rig / 复用动作","tree",()=>ConfigureRig(file)));

        var name=Field(CurrentAction.Name);
        name.ToolTip="输入动作名称后按 Enter";
        void Rename()
        {
            var value=name.Text.Trim();
            if(value==CurrentAction.Name) return;
            CheckActionName(value);
            Edit(()=>CurrentAction.Name=value,"已更新动作名称。");
        }
        name.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Guard(Rename);}};
        panel.Children.Add(Docked(null,Wrap("改名",Rename),name));
        var trim=Wrap("裁剪副本",()=>CreateActionDialog(trim:true));
        trim.IsEnabled=model.Keys.Count>0;
        Duo(panel,Wrap("新建动作",()=>CreateActionDialog(trim:false)),trim);
        return panel;
    }

    internal Func<string,Task>? OpenRig { get; set; }

    async void ConfigureRig(string file)
    {
        Stop();
        if(Modified)
        {
            Tell("请先保存当前编辑，再为已保存的模型设置 Rig。",true);
            return;
        }
        if(OpenRig is { } open)
        {
            try { await open(file); }
            catch(Exception e) { Tell(e.GetBaseException().Message,true); }
        }
        else new ModelRigWindow(projectRoot,file) {Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner}.ShowDialog();
    }

    void SwitchAction(int index)
    {
        if((uint)index>=model.Clips.Count) throw new InvalidOperationException("找不到所选动作。");
        if(index==model.ActiveClip && stage==Stage.Pose) return;
        bool resume=Playing;
        Stop();
        model.ActiveClip=index;
        frame=0;
        if(stage!=Stage.Pose) SetStage(Stage.Pose);
        else Refresh();
        if(resume && model.Keys.Count>0) TogglePlay();
        Tell($"动作 {index+1} / {model.Clips.Count}  ·  {CurrentAction.Name}  ·  {model.Fps} fps  ·  {model.Keys.Count} 个关键帧");
    }

    void CheckActionName(string name)
    {
        if(string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("请输入动作名称。");
        if(model.Clips.Any(c=>string.Equals(c.Name,name,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("模型中已有同名动作，请换一个名称。");
    }

    void CreateAction(string name,int start,int last,bool trim)
    {
        CheckActionName(name);
        if(start<0 || last<=start || last>endFrame)
            throw new InvalidDataException($"请在 0 到 {endFrame} 帧之间选择范围，结束帧须大于起始帧。");
        if(model.Bones.Count==0 || trim && model.Keys.Count==0) throw new InvalidOperationException("请先创建骨架和动作。");
        var clip=trim?CurrentAction.Extract(name,start,last,model.Bones.Count)
            :new ModelAction { Name=name,Fps=model.Fps,EndFrame=last-start };
        if(!trim)
        {
            var pose=model.SamplePose(frame);
            clip.Store(0,pose);
            clip.Store(clip.EndFrame,pose);
        }
        Edit(()=>
        {
            if(model.Clips.Count==1 && model.Keys.Count==0) model.Clips.Clear();
            model.Clips.Add(clip);
            model.ActiveClip=model.Clips.Count-1;
            frame=0;
        },$"已添加「{name}」。保存 GLB 时会一起写入模型。");
    }

    void CreateActionDialog(bool trim)
    {
        Stop();
        var dialog=new Window
        {
            Owner=this,Title=trim?"裁剪为新动作":"新建动作",WindowStartupLocation=WindowStartupLocation.CenterOwner,
            ShowInTaskbar=false,Width=384,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,
            Background=B(PanelBg),Foreground=B(Fg),FontFamily=FontFamily,FontSize=FontSize
        };
        foreach(var resource in Resources.MergedDictionaries) dialog.Resources.MergedDictionaries.Add(resource);
        var panel=new StackPanel();
        var prefix=trim?CurrentAction.Name+"_片段":"动作";
        int number=1;
        while(model.Clips.Any(c=>c.Name==prefix+number)) number++;
        var name=Field(prefix+number);
        panel.Children.Add(Docked(Text("名称",Soft).Margin(4,0,14,0),null,name));
        var start=Field("0");
        var last=Field(endFrame.ToString());
        if(trim)
        {
            start.Width=80;last.Width=80;
            panel.Children.Add(Row(Text("起始帧",Soft).Margin(4),start,Text("结束帧",Soft).Margin(12,0,4,0),last));
        }
        var note=Note(trim?$"从「{CurrentAction.Name}」的 0 – {endFrame} 帧截取，保留原动作。":"以当前姿态创建一段动作，可在时间轴上继续插帧。");
        panel.Children.Add(note);
        var accept=Btn("添加到模型","",()=>
        {
            try
            {
                if(!int.TryParse(start.Text,out int from) || !int.TryParse(last.Text,out int to))
                    throw new InvalidDataException("起止帧需要填写整数。");
                CreateAction(name.Text.Trim(),from,to,trim);
                dialog.DialogResult=true;
            }
            catch(Exception e) { note.Text=e.Message;note.Foreground=B("#FFB382"); }
        },106);
        accept.IsDefault=true;
        accept.Background=B(Active);
        var cancel=Btn("取消","",dialog.Close,72);
        cancel.IsCancel=true;
        var row=Row(cancel,accept).Margin(0,6);
        row.HorizontalAlignment=HorizontalAlignment.Right;
        panel.Children.Add(row);
        dialog.Content=panel.Margin(16,14);
        dialog.Loaded+=(_,_)=>{name.Focus();name.SelectAll();};
        dialog.ShowDialog();
    }
}

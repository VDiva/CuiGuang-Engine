using System.Windows;
using System.Windows.Controls;
using CuiGuang.Editor;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelRigWindow
{
    readonly StackPanel config=new();
    readonly ScrollViewer mappingScroll=new() {VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};

    void ShowSettings(bool forSource)
    {
        if(forSource && source==null) return;
        editSource=forSource;
        targetTab.Background=B(editSource?"#323943":Active);
        sourceTab.Background=B(editSource?Active:"#323943");
        sourceTab.IsEnabled=source!=null;
        if(settings.Children.Count==0)
        {
            Dock(settings,Pair(targetTab,sourceTab).Margin(10,10,10,2),System.Windows.Controls.Dock.Top);
            Dock(settings,saveRig.Margin(12,10),System.Windows.Controls.Dock.Bottom);
            mappingScroll.Content=config.Margin(12,6,12,12);
            settings.Children.Add(mappingScroll);
        }
        mappingScroll.ScrollToTop();
        RebuildSettings();
    }

    void RebuildSettings()
    {
        var asset=Editing;
        var rig=asset.Rig;
        config.Children.Clear();
        config.Children.Add(Heading(Path.GetFileName(asset.FileName)));
        saveRig.IsEnabled=rig.Bones.Count>0;
        saveRig.Content=changed.Contains(asset)?"保存 Rig 设置 *":rig.Configured?"已保存 Rig":"保存 Rig 设置";
        if(rig.Bones.Count==0)
        {
            config.Children.Add(Hint("该模型没有可用的骨骼或动画节点。"));
            return;
        }
        var type=new ComboBox {ItemsSource=new[]{"通用  ·  Generic","人形  ·  Humanoid"},SelectedIndex=rig.Humanoid?1:0};
        type.SelectionChanged+=(_,_)=>{rig.Humanoid=type.SelectedIndex==1;Changed();RebuildSettings();};
        config.Children.Add(FieldRow("动画类型",type));
        var names=NodeLabels(rig);
        var root=NodePicker(rig,names,rig.Root,id=>{rig.Root=id;Changed();});
        config.Children.Add(FieldRow("运动根骨",root));
        config.Children.Add(Pair(Command("自动识别",()=>
        {
            rig.Detect();Changed();RebuildSettings();
            Tell("已重新识别骨骼和运动根节点，确认后请保存。");
        }),Command("还原设置",()=>
        {
            asset.CheckUnchanged();
            rig.CopyFrom(ModelRig.Load(asset.Project,asset.FileName,asset.Model));
            changed.Remove(asset);
            InvalidatePreview();RebuildSettings();UpdateMatch();
            Tell("已还原该模型的骨架设置。");
        })));
        config.Children.Add(mapStatus.Margin(2,8,2,4));
        if(rig.Humanoid) HumanRows(rig,names);
        else GenericRows(rig,names);
        UpdateMatch();
    }

    static DockPanel FieldRow(string label,FrameworkElement field)
    {
        var key=Text(label,Soft);
        key.Width=68;
        return Docked(key,null,field).Margin(2,3);
    }

    static string[] NodeLabels(ModelRig rig)
    {
        var duplicates=rig.Bones.GroupBy(b=>b.Name,StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return rig.Bones.Select(b=>duplicates.Contains(b.Name)?$"{b.Name}   #{b.Id}":b.Name).ToArray();
    }

    static ComboBox NodePicker(ModelRig rig,string[] names,int current,Action<int> change,bool empty=false)
    {
        int offset=empty?1:0;
        var choices=new ComboBox { ItemsSource=empty?new[]{"— 未指定 —"}.Concat(names):names,
            SelectedIndex=Enumerable.Range(0,rig.Bones.Count).FirstOrDefault(i=>rig.Bones[i].Id==current,-1)+offset };
        choices.SelectionChanged+=(_,_)=>
        {
            int index=choices.SelectedIndex-offset;
            change(index<0?-1:rig.Bones[index].Id);
        };
        return choices;
    }

    void Changed()
    {
        changed.Add(Editing);
        saveRig.Content="保存 Rig 设置 *";
        InvalidatePreview();
        UpdateMatch();
    }

    void HumanRows(ModelRig rig,string[] names)
    {
        var fields=new Dictionary<string,ComboBox>();
        var update=BodyMap(rig,fields);
        for(int i=0;i<ModelRig.Roles.Length;i++)
        {
            string role=ModelRig.Roles[i];
            string label=ModelRig.Labels[i]+(ModelRig.Required(role)?" *":"");
            var picker=NodePicker(rig,names,rig.Slots.GetValueOrDefault(role,-1),id=>
            {
                if(id<0) rig.Slots.Remove(role);
                else rig.Slots[role]=id;
                Changed();update();
            },true);
            fields.Add(role,picker);
            picker.ToolTip=role;
            config.Children.Add(FieldRow(label,picker));
        }
        update();
    }

    void GenericRows(ModelRig rig,string[] names)
    {
        if(editSource || source==null)
        {
            config.Children.Add(Hint(editSource?"通用骨架按名字匹配。要更改对应关系，请切回目标骨架。":
                "按骨名匹配，自动识别命名空间。载入动作来源后，可以逐根指定对应骨骼。"));
            config.Children.Add(new ListBox {ItemsSource=names,MaxHeight=310,Margin=new(2)});
            return;
        }

        config.Children.Add(Hint("在列表里选中目标骨骼，再指定对应的来源骨骼。"));
        var choices=new ComboBox {Margin=new(2)};
        var list=new ListBox {Margin=new(2),MaxHeight=246};
        var options=source.Rig.Bones.Select(b=>source.Model.LogicalNodes[b.Id].Name)
            .Where(s=>!string.IsNullOrWhiteSpace(s)).GroupBy(s=>s,StringComparer.OrdinalIgnoreCase)
            .Where(g=>g.Count()==1).Select(g=>g.Key).ToList();
        foreach(var alias in rig.Aliases.Values)
            if(alias.Length>0 && !options.Contains(alias,StringComparer.OrdinalIgnoreCase)) options.Add(alias);
        choices.ItemsSource=new[]{"自动匹配","忽略这根骨骼"}.Concat(options).ToArray();
        var match=Text("",Blue).Margin(2,7);
        bool updating=false;
        void UpdateChoice()
        {
            if(list.SelectedIndex<0) return;
            var bone=rig.Bones[list.SelectedIndex];
            updating=true;
            choices.SelectedIndex=!rig.Aliases.TryGetValue(bone.Id,out string? name)?0:
                name.Length==0?1:options.FindIndex(n=>string.Equals(n,name,StringComparison.OrdinalIgnoreCase))+2;
            updating=false;
            var map=rig.Match(source.Rig);
            match.Text=map.TryGetValue(bone.Id,out var id)?"已匹配  ·  "+source.Model.LogicalNodes[id].Name:"未匹配";
            match.ToolTip=match.Text;
        }
        list.SelectionChanged+=(_,_)=>UpdateChoice();
        choices.SelectionChanged+=(_,_) =>
        {
            if(updating || list.SelectedIndex<0 || choices.SelectedIndex<0) return;
            int id=rig.Bones[list.SelectedIndex].Id;
            if(choices.SelectedIndex==0) rig.Aliases.Remove(id);
            else rig.Aliases[id]=choices.SelectedIndex==1?"":options[choices.SelectedIndex-2];
            Changed();UpdateChoice();
        };
        list.ItemsSource=names;
        list.SelectedIndex=0;
        config.Children.Add(Heading("目标骨骼"));
        config.Children.Add(list);
        config.Children.Add(FieldRow("来源骨骼",choices));
        config.Children.Add(match);
    }

    Dictionary<int,int> Mapping()=>target.Rig.Match(source!.Rig,rootMotion);

    void UpdateMatch()
    {
        var rig=Editing.Rig;
        mapStatus.Text=rig.Humanoid
            ?$"必填部位    {ModelRig.Roles.Count(k=>ModelRig.Required(k)&&rig.Slots.ContainsKey(k))} / {ModelRig.Roles.Count(ModelRig.Required)}"
            :$"{rig.Bones.Count} 个节点    ·    {rig.Aliases.Count} 项手动设置";
        if(source==null) return;
        bool canAlign=target.Rig.Humanoid && source.Rig.Humanoid;
        feetToggle.IsEnabled=target.Rig.Humanoid;
        if(!target.Rig.Humanoid) feetToggle.IsChecked=false;
        armToggle.IsEnabled=canAlign;
        if(!canAlign) armToggle.IsChecked=false;
        string? issue=null;
        try
        {
            target.Rig.Validate();
            if(target.Rig.Humanoid)
            {
                if(!source.Rig.Humanoid) throw new InvalidDataException("请在「来源骨架」选择人形并检查必填部位。");
                source.Rig.Validate();
            }
            var map=Mapping();
            if(map.Count==0) throw new InvalidDataException("没有同名骨骼，请手动指定对应关系。");
            if(rootMotion && !map.ContainsKey(target.Rig.Root))
                throw new InvalidDataException("目标运动根骨尚未匹配。请选择已映射的骨骼。");
            matchStatus.Text=$"已匹配 {map.Count} 个{(target.Rig.Humanoid?"人形部位":"节点")}";
        }
        catch(InvalidDataException error) {issue=error.Message;}
        if(issue!=null) matchStatus.Text=issue;
        matchStatus.Foreground=B(issue==null?"#83D7BB":Warning);
        previewButton.IsEnabled=outputButton.IsEnabled=allButton.IsEnabled=issue==null;
    }
}

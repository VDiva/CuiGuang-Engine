using System.Windows;
using System.Windows.Controls;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    const string UpdateSection="updates";
    int updateIndex;
    static string UpdateName(FxUpdateKind kind)=>kind==FxUpdateKind.Vortex?"涡旋":"点吸引";

    void AddUpdate(FxUpdateKind kind)
    {
        var motion=graph.Layers[row].Move;
        if(motion.Updates.Count>=FxMotion.MaxUpdates)return;
        var source=graph.Layers[motion.From].Emit;
        BeforeEdit();
        updateIndex=motion.Updates.Count;
        motion.Updates.Add(new FxUpdate{
            Kind=kind,Strength=kind==FxUpdateKind.Vortex?.6f:1.5f,
            X=source.X,Y=kind==FxUpdateKind.Attraction?Math.Min(10,source.Y+1.5f):0,Z=source.Z
        });
        Refresh();
    }

    DockPanel UpdateRow(int layer,int index,bool details)
    {
        var list=graph.Layers[layer].Move.Updates;
        var update=list[index];
        string title=UpdateName(update.Kind);
        bool selected=row==layer && column==1 && updateIndex==index;
        var line=new DockPanel{Height=details?29:23,Background=selected?Active:Back,
            Margin=details?new Thickness(2,2,2,0):new Thickness(9,2,5,0)};
        Button Tool(string text,string tip,Action command)
        {
            var button=Act(text,command);
            button.Padding=new Thickness(details?5:3,0,details?5:3,0);
            button.Margin=new Thickness(0);
            button.ToolTip=tip;
            DockItem(line,button,Dock.Right);
            return button;
        }
        void Change(Action command,int next)
        {
            BeforeEdit();
            command();
            row=layer; column=1; updateIndex=Math.Max(0,next);
            folded.Remove(UpdateSection);
            Refresh();
        }
        void Move(int next)=>Change(()=>{
            list.RemoveAt(index);
            list.Insert(next,update);
        },next);
        if(details)
        {
            var isolate=Tool("独显","仅在预览中独显此更新模块",()=>{
                soloUpdate=soloUpdate==update ? null : update;
                Refresh(false);
            });
            isolate.Foreground=soloUpdate==update ? Mint : Dim;
            isolate.IsEnabled=update.Enabled;
            Tool("×","移除模块",()=>Change(()=>list.RemoveAt(index),Math.Min(index,list.Count-2)));
            Tool("↓","下移，稍后执行",()=>Move(index+1)).IsEnabled=index+1<list.Count;
            Tool("↑","上移，提前执行",()=>Move(index-1)).IsEnabled=index>0;
        }
        var toggle=Tool(update.Enabled?"停用":"启用",update.Enabled?"停用并保留参数":"启用模块",
            ()=>Change(()=>update.Enabled=!update.Enabled,index));
        toggle.Foreground=update.Enabled?Dim:Mint;
        toggle.FontSize=11;
        var select=Act(title,()=>{
            folded.Remove(UpdateSection);
            Choose(layer,1,index); Reveal();
        });
        select.Padding=new Thickness(6,0,0,0);
        select.Margin=new Thickness(0);
        select.HorizontalContentAlignment=HorizontalAlignment.Left;
        select.Foreground=update.Enabled?White:Dim;
        select.ToolTip=$"第 {index+1} 项   {title}"+(update.Enabled?"":"（已停用）");
        DockItem(line,select);
        return line;
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace CuiGuang.PlayKit.Effects;

public sealed partial class EffectsPanel
{
    const string UpdateSection="updates";
    int updateIndex;
    readonly record struct UpdateSpec(string Name,string Tip,string Strength,string? X,string? Y,string? Z);
    static UpdateSpec Describe(FxUpdateKind kind)=>kind switch
    {
        FxUpdateKind.Vortex=>new("涡旋","绕局部 Y 轴旋转，负转速反向。","转速 (圈/s)","轴心 X",null,"轴心 Z"),
        FxUpdateKind.Attraction=>new("点吸引","随粒子年龄增大向目标位置收拢。","吸引强度","目标 X","目标 Y","目标 Z"),
        FxUpdateKind.Repulsion=>new("点排斥","从中心沿径向向外推开粒子。","排斥速度","中心 X","中心 Y","中心 Z"),
        FxUpdateKind.Drift=>new("定向漂移","在现有轨迹上叠加恒定速度。","速度倍率","速度 X","速度 Y","速度 Z"),
        FxUpdateKind.Acceleration=>new("定向加速","沿指定方向持续加速，位移随时间平方增长。","加速度倍率","加速度 X","加速度 Y","加速度 Z"),
        FxUpdateKind.Sway=>new("正弦摆动","沿指定方向周期往返，同龄粒子同步运动。","频率 (Hz)","振幅 X","振幅 Y","振幅 Z"),
        FxUpdateKind.Turbulence=>new("湍流","每个粒子以不同相位在三轴上连续扰动。","频率 (Hz)","振幅 X","振幅 Y","振幅 Z"),
        FxUpdateKind.Helix=>new("螺旋偏移","沿原轨迹叠加螺旋位移，负转速反向，负螺距下降。","转速 (圈/s)","半径 X","每圈升高","半径 Z"),
        FxUpdateKind.PlaneReflect=>new("平面反射","将低于水平面的轨迹向上翻折。反射比例为 0 时贴住平面。","反射比例",null,"平面 Y",null),
        FxUpdateKind.SphereLimit=>new("球形约束","将超出球体的粒子限制在球面上。","半径","球心 X","球心 Y","球心 Z"),
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
    static string UpdateName(FxUpdateKind kind)=>Describe(kind).Name;

    void AddUpdate(int layer,FxUpdateKind kind)
    {
        var motion=graph.Layers[layer].Move;
        if(motion.Updates.Count>=FxMotion.MaxUpdates)return;
        var source=graph.Layers[motion.From].Emit;
        FxUpdate update=kind switch
        {
            FxUpdateKind.Vortex=>new(){Strength=.6f,X=source.X,Z=source.Z},
            FxUpdateKind.Attraction=>new(){Strength=1.5f,X=source.X,Y=Math.Min(10,source.Y+1.5f),Z=source.Z},
            FxUpdateKind.Repulsion=>new(){Strength=2,X=source.X,Y=source.Y,Z=source.Z},
            FxUpdateKind.Drift=>new(){X=1},
            FxUpdateKind.Acceleration=>new(){Y=-4},
            FxUpdateKind.Sway=>new(){Strength=1.5f,X=.45f},
            FxUpdateKind.Turbulence=>new(){Strength=2,X=.6f,Y=.3f,Z=.6f},
            FxUpdateKind.Helix=>new(){X=.35f,Y=.5f,Z=.35f},
            FxUpdateKind.PlaneReflect=>new(){Strength=.6f,Y=source.Y},
            FxUpdateKind.SphereLimit=>new(){Strength=.9f,X=source.X,Y=source.Y,Z=source.Z},
            _=>throw new ArgumentOutOfRangeException(nameof(kind))
        };
        update.Kind=kind;
        BeforeEdit();
        row=layer; column=1;
        folded.Remove(UpdateSection);
        updateIndex=motion.Updates.Count;
        motion.Updates.Add(update);
        Refresh(); Reveal();
    }

    UniformGrid UpdateButtons(int layer,Action? close=null)
    {
        var buttons=new UniformGrid{Columns=2};
        bool available=graph.Layers[layer].Move.Updates.Count<FxMotion.MaxUpdates;
        foreach(var kind in Enum.GetValues<FxUpdateKind>().OrderByDescending(k=>prefs.Favorites.Contains(k)))
        {
            var info=Describe(kind);
            var button=Act("＋ "+info.Name,()=>{close?.Invoke();AddUpdate(layer,kind);},true);
            button.Tag=kind;
            button.ToolTip=info.Tip+"\nCtrl+K 搜索，右键收藏或取消收藏";
            void StyleFavorite()=>button.Foreground=prefs.Favorites.Contains(kind)?Selected:White;
            StyleFavorite();
            button.PreviewMouseRightButtonUp+=(_,e)=>{
                if(!prefs.Favorites.Add(kind))prefs.Favorites.Remove(kind);
                StyleFavorite();StorePreferences();e.Handled=true;
            };
            button.IsEnabled=available;
            Put(buttons,button);
        }
        return buttons;
    }

    void OpenUpdatePicker(int layer,FrameworkElement anchor)
    {
        var popup=new Popup{PlacementTarget=anchor,Placement=anchor==previewHost?PlacementMode.Center:PlacementMode.Bottom,StaysOpen=false};
        var body=new StackPanel{Width=240,Background=Pane};
        Put(body,Label($"   {graph.Layers[layer].Name}   /   添加更新节点",Mint));
        var search=new TextBox{Margin=new Thickness(5),ToolTip="输入名称或说明，按回车添加第一项"};
        Put(body,search);
        var choices=UpdateButtons(layer,()=>popup.IsOpen=false);
        Put(body,choices);
        Put(body,Label("   右键收藏，金色为已收藏模块",Dim,11));
        search.TextChanged+=(_,_)=>{
            string text=search.Text.Trim();
            foreach(var button in choices.Children.OfType<Button>())
            {
                var kind=(FxUpdateKind)button.Tag;
                var info=Describe(kind);
                button.Visibility=(info.Name+info.Tip+kind).Contains(text,StringComparison.OrdinalIgnoreCase)?
                    Visibility.Visible:Visibility.Collapsed;
            }
        };
        body.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Escape){popup.IsOpen=false;e.Handled=true;}
            else if(e.Key==Key.Enter && search.IsKeyboardFocused)
            {
                choices.Children.OfType<Button>().FirstOrDefault(b=>b.IsEnabled && b.Visibility==Visibility.Visible)?
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                e.Handled=true;
            }
        };
        popup.Child=new Border{Child=body,BorderBrush=Edge,BorderThickness=new Thickness(1)};
        popup.Opened+=(_,_)=>search.Focus();
        popup.IsOpen=true;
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

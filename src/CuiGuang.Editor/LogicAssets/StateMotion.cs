using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using CuiGuang.Core;
using static CuiGuang.Editor.Kit;

namespace CuiGuang.Editor;

sealed partial class LogicForm
{
    sealed partial class StateView
    {
        enum MotionPage { Rig, Gait, Montage }
        MotionPage? motionPage;
        AnimationTracks Tracks => State.Tracks ??= new();
        int actionIndex, sectionIndex;
        int? unboundClip;
        int MotionClip => displayed >= 0 ? displayed : unboundClip ?? State.Clip;
        readonly TextBlock montageLabel=Text("",Soft,11.5);
        readonly Border montageHead=new() { Background=B("#FFCA67"), Width=2, Height=20, IsHitTestVisible=false };
        Canvas? montageStrip;

        void OpenMotion(MotionPage page)
        {
            if(selected is >=0) unboundClip=selected;
            selected=transition=linking=null;
            showLayers=false;
            motionPage=page;
            if (!narrow) showModel=true;
            if (page==MotionPage.Rig) skeleton=true;
            Layout(true);
            inspector.ScrollToTop();
            ShowDetails();
            UpdateFrame();
            Draw();
        }

        void MotionDetails()
        {
            Button Tab(MotionPage page,string text)
            {
                var button=Btn(text,text,()=>OpenMotion(page));
                Highlight(button,motionPage==page);
                return button;
            }
            details.Children.Add(Row(Tab(MotionPage.Rig,"骨架 · IK"),Tab(MotionPage.Gait,"步态 · 通知"),
                Tab(MotionPage.Montage,"蒙太奇")).Margin(7,5));
            switch(motionPage)
            {
                case MotionPage.Rig: RigDetails(); break;
                case MotionPage.Gait: GaitDetails(); break;
                case MotionPage.Montage: MontageDetails(); break;
            }
        }

        void GaitDetails()
        {
            int id=MotionClip;
            Group("步态同步");
            var choices=form.clips.Length>0 ? Enumerable.Range(0,form.clips.Length) : State.ReferencedClips();
            var clip=Btn(Docked(null,Icon("down",Soft),Text(ClipText(id))),"切换片段",()=>{});
            clip.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            clip.Click+=(_,_)=>Menu(clip,choices.Select(i=>(ClipText(i),"",(Action)(()=>
            {
                if (model==null) unboundClip=i;
                else ShowClip(i,restart:true);
                ShowDetails();
            }))).ToArray());
            Field("参考片段",clip);
            if (State.Tracks?.Feet.TryGetValue(id,out var feet)==true)
            {
                void Set(bool left,float at)
                {
                    var f=Tracks.Feet[id];
                    Tracks.Feet[id]=left?f with {Left=at}:f with {Right=at};
                }
                Field("同步组",Docked(null,Tool("trash","移除落脚标记",()=>form.Change(()=>Tracks.Feet.Remove(id))),
                    form.Input(feet.Group,v=>Tracks.Feet[id]=Tracks.Feet[id] with { Group=v })));
                void Contact(bool left,string name,float value)
                {
                    var get=Btn("取当前","使用当前时间轴位置",()=>form.Change(()=>Set(left,
                        Math.Clamp(model!.Animator.NormalizedTime,0,.9999f))));
                    get.IsEnabled=model!=null;
                    Field(name,Docked(null,get,form.Number(value,v=>Set(left,v),double.NaN)));
                }
                Contact(true,"左脚落地",feet.Left);
                Contact(false,"右脚落地",feet.Right);
                var others=State.Tracks.Feet.Where(p=>p.Key!=id && p.Value.Group==feet.Group)
                    .Select(p=>ClipText(p.Key)).ToList();
                Note(others.Count==0 ? "再选一个片段并填写相同组名即可同步。":"同组片段    "+string.Join("、",others));
            }
            else Field("左右脚",Btn("添加同步标记","默认左脚进度 0，右脚 0.5",()=>
                form.Change(()=>Tracks.Feet[id]=new("步态",0,.5f))));
            Note("拖动时间轴上的 L、R 标记。进度取 0 到 1，不含 1。同组切换与启用周期同步的混合空间按接触区间对齐。");
            EditWindows(State.Tracks?.Windows.GetValueOrDefault(id),()=>
            {
                if(!Tracks.Windows.TryGetValue(id,out var spans)) Tracks.Windows[id]=spans=[];
                return spans;
            });
        }

        void EditWindows(List<NotifyWindow>? windows,Func<List<NotifyWindow>> obtain)
        {
            Group("区间通知",Tool("plus","新增一段动画通知",()=>form.Change(()=>
                obtain().Add(new(.25f,.7f,"HitBegin","HitEnd")))));
            for (int i=0; i<(windows?.Count ?? 0); i++)
            {
                int index=i;
                var list=windows!;
                var w=list[i];
                Field("开始 ∕ 结束",Docked(null,Tool("trash","删除通知区间",()=>
                    form.Change(()=>list.RemoveAt(index))),Row(
                    form.Number(w.Start,v=>list[index]=list[index] with {Start=v},70),
                    form.Number(w.End,v=>list[index]=list[index] with {End=v},70))));
                Field("进入",form.Input(w.Enter,v=>list[index]=list[index] with {Enter=v}));
                Field("持续",form.Input(w.Tick,v=>list[index]=list[index] with {Tick=v}));
                Field("退出",form.Input(w.Exit,v=>list[index]=list[index] with {Exit=v}));
            }
            Note("填写本段内的归一化进度和脚本无参方法，持续方法可留空。切段或中断会退出活动区间。预览不调用脚本。");
        }

        static string UniqueTitle(string seed,IEnumerable<string> existing)
        {
            var names=existing.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!names.Contains(seed)) return seed;
            int i=2;
            while (names.Contains(seed+i)) i++;
            return seed+i;
        }

        void MontageDetails()
        {
            var list=State.Tracks?.Montages;
            Group("动作插槽",Tool("plus","从当前片段创建蒙太奇",()=>form.Change(()=>
            {
                var all=Tracks.Montages;
                actionIndex=all.Count;
                sectionIndex=0;
                all.Add(new() {Name=UniqueTitle("蒙太奇",all.Select(m=>m.Name)),
                    Sections=[new() {Name="起手",Clip=MotionClip}]});
            })));
            if (list is not {Count:>0})
            {
                Note("在角色预览中挑选片段，点 + 创建蒙太奇。可按段预览、跳转或中断，应用后由角色脚本触发。");
                return;
            }
            actionIndex=Math.Clamp(actionIndex,0,list.Count-1);
            var action=list[actionIndex];
            var pick=Btn(Docked(null,Icon("down",Soft),Text(action.Name)),"选择蒙太奇",()=>{});
            pick.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            pick.Click+=(_,_)=>Menu(pick,list.Select((a,i)=>(a.Name,a.Slot,(Action)(()=>
            {
                actionIndex=i;
                sectionIndex=0;
                ShowDetails();
            }))).ToArray());
            Field("蒙太奇",Docked(null,Tool("trash","删除当前蒙太奇",()=>form.Change(()=>list.RemoveAt(actionIndex))),pick));
            Field("动作名称",form.Input(action.Name,v=>action.Name=v));
            Field("插槽",form.Input(action.Slot,v=>action.Slot=v));
            Field("骨骼分支",bones.Length==0 ? form.Input(action.RootBone,v=>action.RootBone=v) :
                Choose(action.RootBone,bones.Select(b=>b.Name).Prepend(""),v=>v==""?"全身":v,v=>action.RootBone=v));
            Field("淡入 ∕ 淡出",Row(form.Number(action.FadeIn,v=>action.FadeIn=v,85),form.Number(action.FadeOut,v=>action.FadeOut=v,85)));
            Note("同一插槽仅保留一个动作，分支留空影响全身。时间单位为秒。");
            var steps=action.Sections;
            sectionIndex=Math.Clamp(sectionIndex,0,steps.Count-1);
            var step=steps[sectionIndex];
            Group("分段  ·  "+steps.Count,Row(form.Controls(steps,step,true),Tool("plus","追加当前预览片段",()=>form.Change(()=>
            {
                sectionIndex=steps.Count;
                steps.Add(new() {Name=UniqueTitle("动作",steps.Select(s=>s.Name)),Clip=MotionClip});
            }))));
            var strip=new Grid();
            var runs=new Grid {Height=34};
            var markers=montageStrip=new Canvas { Height=22, Background=B("#14171B"), ClipToBounds=true };
            for(int i=0;i<steps.Count;i++)
            {
                int pos=i;
                var s=steps[pos];
                runs.ColumnDefinitions.Add(new());
                var button=Btn(s.Name,"选择分段  ·  "+ClipText(s.Clip),()=> {sectionIndex=pos;ShowDetails();});
                Highlight(button,pos==sectionIndex);
                Grid.SetColumn(button,pos);
                runs.Children.Add(button);
            }
            strip.Children.Add(runs);
            var lane=Scroll(strip);
            lane.HorizontalScrollBarVisibility=ScrollBarVisibility.Auto;
            lane.VerticalScrollBarVisibility=ScrollBarVisibility.Disabled;
            details.Children.Add(lane.Margin(10,2));
            runs.MinWidth=steps.Count*68;
            markers.SizeChanged+=(_,_)=>DrawSection(markers,step);
            details.Children.Add(markers.Margin(10,1));
            Field("段名",form.Input(step.Name,v=>step.Name=v));
            Field("片段",form.clips.Length==0?form.Integer(step.Clip,v=>step.Clip=v,double.NaN):
                Choose(step.Clip,Enumerable.Range(0,form.clips.Length),ClipText,v=>step.Clip=v));
            Field("起止进度",Row(form.Number(step.Start,v=>step.Start=v,86),form.Number(step.End,v=>step.End=v,86)));
            Field("播放倍速",Docked(null,Choose(step.Loop,new[]{false,true},b=>b?"循环本段":"自动下段",b=>step.Loop=b),
                form.Number(step.Speed,v=>step.Speed=v,68)));
            void Run(bool jump)
            {
                if (model==null) { form.hint.Text="请先选择预览模型。"; return; }
                try { State.Tracks!.Validate(model.Animator); }
                catch (Exception e) { form.hint.Text=e.Message; return; }
                if (!showModel) ToggleModel();
                var a=model.Animator;
                if(jump && (a.GetMontage(action.Slot)?.Name!=action.Name || !a.JumpToSection(action.Slot,step.Name)))
                    a.PlayMontage(action.Name,step.Name);
                else if(!jump) a.PlayMontage(action.Name);
                running=true;
                Playback();
                UpdateFrame();
            }
            details.Children.Add(Row(Btn(Caption("play","预览",Green),"从第一段开始",()=>Run(false)),
                Btn("跳到本段","从当前段开始",()=>Run(true)),Btn("中断","停止当前插槽并淡出",()=>
                { model?.Animator.StopMontage(action.Slot); UpdateFrame(); })).Margin(10,4));
            details.Children.Add(montageLabel.Margin(11,3));
            FollowMontage();
            EditWindows(step.Windows,()=>step.Windows);
        }

        void DrawSection(Canvas strip, MontageSection step)
        {
            strip.Children.Clear();
            foreach (var window in step.Windows)
                if (window.Start>=0 && window.End<=1 && window.End>window.Start)
                {
                    var band=new Border {Height=12,Background=B("#247962"),Width=strip.ActualWidth*(window.End-window.Start),
                        ToolTip=$"{window.Enter}  →  {window.Exit}"};
                    Canvas.SetTop(band,5);
                    Canvas.SetLeft(band,strip.ActualWidth*window.Start);
                    strip.Children.Add(band);
                }
            if (montageHead.Parent is Canvas old) old.Children.Remove(montageHead);
            strip.Children.Add(montageHead);
            FollowMontage();
        }

        void FollowMontage()
        {
            if (motionPage!=MotionPage.Montage || montageStrip==null ||
                State.Tracks?.Montages is not {} actions || (uint)actionIndex>=actions.Count) return;
            var action=actions[actionIndex];
            var status=model?.Animator.GetMontage(action.Slot);
            if (status is {} p && p.Name==action.Name)
            {
                montageLabel.Text=$"{p.Section}   {p.Progress:P0}    ·    权重 {p.Weight:P0}"+(p.FadingOut?"    淡出":"");
                montageHead.Visibility=action.Sections.ElementAtOrDefault(sectionIndex)?.Name==p.Section ? Visibility.Visible:Visibility.Collapsed;
                Canvas.SetLeft(montageHead,p.Progress*Math.Max(0,montageStrip.ActualWidth-2));
            }
            else
            {
                montageHead.Visibility=Visibility.Collapsed;
                montageLabel.Text="绿色表示本段通知范围";
            }
        }

        void DrawMotionTicks(double width)
        {
            if (State.Tracks==null) return;
            if(State.Tracks.Windows.TryGetValue(displayed,out var spans))
                foreach(var w in spans)
                    if(w.Start>=0 && w.End<=1 && w.Start<w.End)
                    {
                        var band=new Border {Background=B("#61D9B0"),Width=width*(w.End-w.Start),Height=3,
                            ToolTip=w.Enter+"  →  "+w.Exit};
                        Canvas.SetLeft(band,10+width*w.Start);
                        Canvas.SetTop(band,33);
                        ruler.Children.Add(band);
                    }
            if (!State.Tracks.Feet.TryGetValue(displayed,out var f)) return;
            void Mark(bool left,float at)
            {
                if (!(at>=0 && at<1)) return;
                int clip=displayed;
                var grip=Box(Text(left?"L":"R","#101010",10,true).Margin(3),left?"#6BD6EA":"#FCBE66",16,2);
                grip.ToolTip=left?"拖动左脚接触标记":"拖动右脚接触标记";
                Canvas.SetTop(grip,18);
                Canvas.SetLeft(grip,3+width*at);
                ruler.Children.Add(grip);
                float phase=at;
                grip.MouseLeftButtonDown+=(_,e)=> {e.Handled=true; running=false;Playback();grip.CaptureMouse();};
                grip.MouseMove+=(_,e)=>
                {
                    if (!grip.IsMouseCaptured) return;
                    phase=(float)Math.Clamp((e.GetPosition(ruler).X-10)/Math.Max(1,width),0,.9999);
                    Canvas.SetLeft(grip,3+phase*width);
                    SeekTo(phase);
                    e.Handled=true;
                };
                grip.MouseLeftButtonUp+=(_,e)=>
                {
                    e.Handled=true;
                    if(!grip.IsMouseCaptured)return;
                    grip.ReleaseMouseCapture();
                    if(phase!=at) form.Change(()=>Tracks.Feet[clip]=left?f with {Left=phase}:f with {Right=phase});
                };
                grip.LostMouseCapture+=(_,_)=>Canvas.SetLeft(grip,3+at*width);
            }
            Mark(true,f.Left);
            Mark(false,f.Right);
        }
    }
}

using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;

namespace CuiGuang.PlayKit.Effects;

public static class EffectsChecks
{
    public static void Run()
    {
        static void Require(bool ok,string subject)
        {
            if(!ok) throw new InvalidOperationException("特效检查失败 · "+subject);
        }
        static void Reject(Action action,string subject)
        {
            try { action(); } catch(InvalidDataException) {return;}
            throw new InvalidOperationException("特效检查未拒绝无效数据 · "+subject);
        }
        var vp=Matrix4x4.CreateLookAt(new(0,0,5),Vector3.Zero,Vector3.UnitY)
            *Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI/2,2,.1f,100);
        Require(SceneFx.Project(vp,Vector3.Zero,800,400) is {X:400,Y:200},"相机中心");
        Require(SceneFx.Project(vp,new Vector3(1,1,0),800,400) is {X:>400,Y:<200},"投影方向");
        Require(SceneFx.Project(vp,new Vector3(0,0,10),800,400)==null,"背面裁剪");
        for (int i=0;i<FxPresets.Names.Count;i++)
        {
            var graph=FxPresets.Create(i);
            var first=FxSampler.At(graph,.61f).ToArray();
            Require(first.Length>0 && first.All(p=>float.IsFinite(p.Position().Length()) && p.T>=0 && p.T<=1),"预设采样");
            Require(first.SequenceEqual(FxSampler.At(graph,.61f)),"可重复采样");
            Require(!FxSampler.At(graph,graph.Duration+1).Any(),"超时停止");
            var emitter=new Core.GameObject("粒子");
            emitter.Add(new Core.ParticlesComponent{Graph=graph});
            var world=Core.World.Create(true);
            world.AddObject(emitter);
            using var stream=new MemoryStream();
            Core.SceneFile.Write(world,stream);
            stream.Position=0;
            var loaded=Core.SceneFile.Read(stream);
            var scene=new Core.SceneParticles();
            scene.Step(loaded,.61f);
            var previewSolver=new Core.SceneParticles();
            previewSolver.CorrectLocalPreview(first);
            if(graph.Layers.Any(l=>l.Draw.Style==FxStyle.Fluid))
                Require(first.Any(p=>p.LocalCorrection.LengthSquared()>1e-10f),"水幕预设没有触发邻域压力");
            Require(scene.Items.Count==first.Length && !first.Where((p,index)=>
                p.Position()!=scene.Items[index].Position || p.Opacity!=scene.Items[index].Opacity ||
                p.Output.Style==FxStyle.Streak && p.Position(p.Output.Tail)!=scene.Items[index].Tail).Any(),
                "预设重载后的场景与预览一致 · "+FxPresets.Names[i]);
        }
        var legacy=FxGraph.Restore("""{"Version":1,"Layers":[{"Emit":{"Shape":"Point","Rate":0,"Burst":1,"X":2,"Speed":0},"Move":{"Gravity":0,"Curl":0}}]}"""u8.ToArray());
        legacy.Validate();
        var updates=legacy.Layers[0].Move.Updates;
        Vector3 Sample()=>FxSampler.At(legacy,.25f).First().Position();
        Require(updates.Count==0 && Sample()==new Vector3(2,0,0),"旧版资产不隐式添加更新模块");
        void CheckUpdate(FxUpdate update,Vector3 expected)
        {
            updates.Add(update);
            legacy.Validate();
            Require(Vector3.Distance(Sample(),expected)<1e-5f,update.Kind+" 轨迹");
            Require(FxSampler.At(legacy,.5f).Single().Position(.25f)==Sample(),update.Kind+" 拖尾");
            update.Enabled=false;
            Require(Sample()==new Vector3(2,0,0),update.Kind+" 停用");
            updates.Clear();
        }
        CheckUpdate(new(){Kind=FxUpdateKind.Repulsion,Strength=2},new(2.5f,0,0));
        CheckUpdate(new(){Kind=FxUpdateKind.Drift,Y=2,Z=-1},new(2,.5f,-.25f));
        CheckUpdate(new(){Kind=FxUpdateKind.Acceleration,Y=-8},new(2,-.25f,0));
        CheckUpdate(new(){Kind=FxUpdateKind.Sway,Z=2},new(2,0,2));
        CheckUpdate(new(){Kind=FxUpdateKind.Turbulence,X=1},new(2.5f,0,0));
        CheckUpdate(new(){Kind=FxUpdateKind.Helix,X=1,Y=2,Z=1,Strength=-1},new(1,.5f,-1));
        CheckUpdate(new(){Kind=FxUpdateKind.PlaneReflect,Y=1,Strength=.5f},new(2,1.5f,0));
        CheckUpdate(new(){Kind=FxUpdateKind.PlaneReflect,Y=1,Strength=0},new(2,1,0));
        CheckUpdate(new(){Kind=FxUpdateKind.SphereLimit,Strength=.5f},new(.5f,0,0));
        updates.Add(new(){Kind=FxUpdateKind.SphereLimit,Strength=0});
        Reject(legacy.Validate,"零半径约束");
        updates[0]=new(){Kind=FxUpdateKind.PlaneReflect,Strength=1.01f};
        Reject(legacy.Validate,"反射比例越界");
        updates.Clear();
        var fountain=FxPresets.Create(7);
        foreach(var particle in FxSampler.At(fountain,.61f))
        {
            var source=fountain.Layers[particle.Layer].Emit;
            var p=particle.Origin;
            Require(p.Y==0 && (source.Shape==FxShape.Ring?Math.Abs(p.Length()-source.Radius)<1e-5f:
                p.Z==0 && Math.Abs(p.X)<=source.Radius),"圆环和线段的出生位置");
        }
        var vortex=new FxUpdate{Kind=FxUpdateKind.Vortex};
        var attract=new FxUpdate{Kind=FxUpdateKind.Attraction,Strength=4*MathF.Log(2),X=2};
        updates.Add(vortex);
        Require(Vector3.Distance(Sample(),new(0,0,-2))<1e-5,"绕局部 Y 轴旋转四分之一圈");
        updates.Add(attract);
        Require(Vector3.Distance(Sample(),new(1,0,-1))<1e-5,"涡旋后向目标收拢");
        Require(FxSampler.At(legacy,.5f).First().Position(.25f)==Sample(),"拖尾和直接定位使用同一更新时刻");
        updates.Reverse();
        Require(Vector3.Distance(Sample(),new(0,0,-2))<1e-5,"改变更新顺序会改变轨迹");
        var other=legacy.Add("共用发射源",FxStyle.Glow);
        other.Move.From=0; other.Move.Gravity=other.Move.Curl=0;
        Require(FxSampler.At(legacy,.25f).Last().Position()==new Vector3(2,0,0),"共用发射源时更新模块仍各自独立");
        vortex.Enabled=false;
        Require(Sample()==new Vector3(2,0,0),"停用模块保留其参数");
        attract.Strength=-1; Reject(legacy.Validate,"负吸引强度"); attract.Strength=1;
        vortex.X=float.NaN; Reject(legacy.Validate,"停用模块的无效轴心"); vortex.X=0;
        updates.Add(null!); Reject(legacy.Validate,"空更新模块"); updates.RemoveAt(2);
        legacy.Validate();
        var g=new FxGraph();
        var layer=g.Add("主",FxStyle.Streak);
        layer.Emit.Shape=FxShape.Point; layer.Emit.Rate=0; layer.Emit.Burst=5; layer.Emit.Delay=.5f;
        layer.Emit.Speed=0; layer.Move.Curl=0; layer.Move.Drag=0; layer.Move.Gravity=-10;
        Require(!FxSampler.At(g,.4f).Any() && !FxSampler.At(g,1.5f).Any(),"延迟、寿命");
        var middle=FxSampler.At(g,1).ToArray();
        Require(middle.Length==5 && Math.Abs(middle[0].Position().Y+1.25f)<.0001f,"定量爆发与重力");
        Require(Math.Abs(middle[0].Opacity-layer.Life.Opacity[2])<.0001f,"寿命曲线");
        Require(FxLife.Value(layer.Life.Size,1)==layer.Life.Size[4],"曲线末端");
        var speed=new FxLife{Speed=[0,.5f,1,1.5f,2]};
        Require(Math.Abs(speed.Travel(.5f)-.25f)<.00001f,"速度曲线积分");
        foreach (var ease in Enum.GetValues<FxEasing>())
        {
            var profile = new FxLife { Speed=[.2f,1.7f,.4f],SpeedTimes=[0,.32f,1],Easing=ease };
            const float t=.21f, h=.0005f;
            float actual=(profile.Travel(t+h)-profile.Travel(t-h))/(2*h);
            Require(Math.Abs(actual-FxLife.Value(profile.Speed,t,profile.SpeedTimes,ease))<.001f,"曲线位移与瞬时速度一致");
        }
        layer.Draw.Enabled=false;
        var child=g.Add("分支",FxStyle.Spark);
        g.Connect(1,3,0);
        Require(FxSampler.At(g,1).Count()==5 && FxSampler.At(g,1).First().Output==child.Draw,"输出连线");
        g.Remove(0);g.Validate();
        Require(child.Draw.From==0,"删除时修正索引");
        child.Move.From=128; Reject(g.Validate,"连线"); child.Move.From=0;
        child.Emit.Rate=300;child.Emit.Lifetime=10;
        Require(FxSampler.At(g,3).Count()==FxSampler.PerOutputLimit,"预览容量");
        var stats=new FxStats();
        Require(FxSampler.At(g,3,stats).Count()==700 && stats.Requested[0]==900 && stats.Dropped==200,"显示真实截断数量");
        Require(!FxSampler.At(g,-1,stats).Any() && stats.Dropped==0,"定位时清空统计");
        var shared=FxPresets.Create(5);
        Require(shared.SourceOf(1)==0 && shared.Layers[shared.SourceOf(1)].Emit.Rate==162,"跨行输入获得真实来源");
        shared.Layers[1].Keys.Add(new(){Property=FxTrackProperty.Scale,Time=.5f,Value=1.2f});
        var shift=new EffectsPanel.LaneMove(shared,[0,1]);
        shift.Move(.15f);shift.Move(.25f);
        Require(shared.Layers[0].Emit.Delay==.25f && shared.Layers[1].Emit.Delay==0 && shared.Layers[1].Keys[0].Time==.75f,
            "多选移动只修改共享源一次，同时移动输出关键帧");
        shift.Move(-1);
        Require(shared.Layers[0].Emit.Delay==0 && shared.Layers[1].Keys[0].Time==.5f,"整组平移保持轨道相对时差");
        var timeline=new FxGraph {Markers=[new(){Time=.7f,Label="结束"},new(){Time=.2f,Label="起始"}]};
        var timed=timeline.Add("时间动画",FxStyle.Smoke);
        timed.Group="前景";
        timed.Emit=new(){Shape=FxShape.Point,Burst=24,Rate=0,Lifetime=1,Speed=0};
        timed.Keys=[new(){Time=1,Property=FxTrackProperty.X,Value=2},new(){Time=0,Property=FxTrackProperty.X,Value=0},
            new(){Time=.1f,Property=FxTrackProperty.Opacity,Value=.5f}];
        timed.Life.Opacity=[1,1,1,1,1];
        timed.Life.Speed=[.1f,1.6f,1];timed.Life.SpeedTimes=[0,.32f,1];
        timed.Life.Shapes[FxChannel.Speed]=new(){Incoming=[.1f,.5f,1.7f],Outgoing=[1.8f,1.7f,1],Lower=[.05f,.1f,.5f]};
        timed.Life.Shapes[FxChannel.Size]=new(){Incoming=[.4f,1,.7f,.4f,.1f],Outgoing=[.4f,1,.7f,.4f,.1f],Lower=[.1f,.3f,.1f,.1f,.1f]};
        timeline.Validate();
        foreach(float pick in new[]{0,.42f,1})foreach(float instant in new[]{.11f,.27f,.51f,.92f})
        {
            const float step=.0005f;
            float slope=(timed.Life.Travel(instant+step,pick)-timed.Life.Travel(instant-step,pick))/(2*step);
            Require(Math.Abs(slope-timed.Life.Sample(FxChannel.Speed,instant,pick))<.0008f,"独立贝塞尔手柄积分与随机速度一致");
        }
        var animated=FxSampler.At(timeline,.5f).ToArray();
        Require(animated.All(p=>p.Origin.X==1 && p.Opacity==.5f) && animated.Select(p=>p.Radius).Distinct().Count()>1 &&
            animated.SequenceEqual(FxSampler.At(timeline,.5f)),"动画轨道插值与每粒子随机范围可重复");
        Require(timeline.CrossedMarkers(.6f,.3f,.1f,.8f).Select(m=>m.Label).SequenceEqual(["结束","起始"]),
            "区间循环按播放顺序返回事件标记");
        var snapshot=FxGraph.Restore(timeline.Snapshot());snapshot.Validate();
        Require(snapshot.Layers[0].Group=="前景" && snapshot.Markers.Count==2 &&
            FxSampler.At(snapshot,.5f).Select(p=>p.Radius).SequenceEqual(animated.Select(p=>p.Radius)),"曲线、分组和标记往返");
        var weighted=snapshot.Layers[0].Life;
        var handles=weighted.Shapes[FxChannel.Speed];
        handles.InWeight=[.5f,.96f,.06f];handles.OutWeight=[.92f,.18f,.2f];
        snapshot.Validate();
        foreach(float instant in new[]{.11f,.17f,.51f,.92f})
        {
            const float h=.0002f;
            var derivative=(weighted.Travel(instant+h,.48f)-weighted.Travel(instant-h,.48f))/(2*h);
            Require(Math.Abs(derivative-weighted.Sample(FxChannel.Speed,instant,.48f))<.001f,"加权手柄积分");
        }
        handles.InWeight[0]=float.NaN;Reject(snapshot.Validate,"无效切线权重");handles.InWeight[0]=.5f;
        var phase=new FxPhase{Label="释放",Start=.1f,Length=.5f,Tracks=[0]};
        snapshot.Phases.Add(phase);
        var cue=snapshot.Markers[1];cue.Cue=FxCue.Impact;
        var movePhase=new EffectsPanel.PhaseMove(snapshot,phase);
        movePhase.To(.3f);movePhase.To(.6f);
        Require(Math.Abs(cue.Time-.7f)<.00001f && snapshot.Layers[0].Emit.Delay==.5f &&
            snapshot.Layers[0].Keys[0].Time==1.5f && snapshot.Markers[0].Time==.7f,"技能阶段拖动、关键帧和镜头联动");
        var shot=FxLens.At(snapshot,.73f);
        Require(shot.Flash>0 && shot.Zoom>0 && shot.Split>0 && shot.Shake.Length()>0 && FxLens.At(snapshot,1.3f)==default,
            "组合镜头可定位且自动复位");
        var copyPhase=FxGraph.Restore(snapshot.Snapshot());copyPhase.Validate();
        Require(copyPhase.Phases.Single().Tracks.Single()==0 && copyPhase.Markers[1].Cue==FxCue.Impact,
            "阶段与镜头往返");
        phase.Tracks=[2];Reject(snapshot.Validate,"无效阶段轨道");
        timed.Life.Shapes[FxChannel.Size].Lower![1]=1.5f;
        Reject(timeline.Validate,"下限不允许高于上限");
        var events=new FxGraph();
        var parent=events.Add("父",FxStyle.Glow);
        parent.Emit=new(){Rate=2,Burst=1,Lifetime=2,Shape=FxShape.Point,Speed=0,Y=1,
            Bursts=[new(){Time=.8f,Count=2},new(){Time=.25f,Count=3}]};
        parent.Move.Curl=parent.Move.Drag=0;parent.Move.Gravity=-2;
        parent.Life.Gradient=[new(){Time=.5f,Color="#00FF00"}];
        parent.Life.Size=[0,1,0];parent.Life.SizeTimes=[0,.1f,1];
        parent.Life.Speed=[0,2,0];parent.Life.SpeedTimes=[0,.25f,1];
        Require(Math.Abs(parent.Life.Travel(.25f)-.25f)<1e-5 && Math.Abs(parent.Life.Travel(1)-1)<1e-5,"不等距速度曲线积分");
        Require(FxSampler.At(events,.2f).Single().Radius==parent.Draw.Scale && FxSampler.At(events,1).First().Color==0x00FF00,"关键帧时刻和中间渐变色标");
        var births=FxSampler.At(events,.8f).Select(p=>MathF.Round(.8f-p.Age,2)).ToArray();
        Require(births.SequenceEqual([0,.25f,.25f,.25f,.5f,.8f,.8f]),"无序爆发与持续发射按时间合并");
        var triggered=events.Add("子",FxStyle.Mesh);
        triggered.Emit=new(){Shape=FxShape.Point,ParentOutput=0,Children=2,Speed=0,Trigger=FxTrigger.Birth};
        triggered.Draw.Texture=new(){Width=2,Height=1,Bgra=[0,0,255,255,0,255,0,255]};
        triggered.Draw.Columns=2;triggered.Draw.Blend=FxBlend.Additive;
        Require(triggered.Draw.Frame(1,.8f)==1,"按寿命采样序列帧");
        triggered.Draw.Fps=2;
        Require(triggered.Draw.Frame(1,.8f)==0 && triggered.Draw.Frame(.5f,0)==1,"循环采样序列帧");
        events.Validate();
        Require(!events.CanConnect(0,1,1),"拒绝事件循环");
        FxParticle[] Children(float t)=>FxSampler.At(events,t).Where(p=>p.Layer==1).ToArray();
        Require(Children(.25f).Length==8 && Children(0)[0].Origin.Y==1,"出生触发子发射器");
        triggered.Emit.Trigger=FxTrigger.Death;
        Require(Children(1.99f).Length==0 && Children(2)[0].Origin.Y==-3,"死亡触发位置");
        var rig=new FxRig(FxRigMode.Dash,1,2,0,true,false);
        var moving=new Core.SceneParticles{PreviewPath=rig.Sample};
        moving.Preview(events,.5f);
        var historical=moving.Items.Select(p=>p.Position).ToArray();
        Require(historical[0].X==-1 && historical[^1].X==0,"出生时挂点历史");
        moving.Preview(events,2);
        Require(moving.Items.First(p=>p.Layer==1).Position.X==-1,"死亡子粒子继承父粒子出生挂点");
        moving.Preview(events,.5f);
        Require(moving.Items.Select(p=>p.Position).SequenceEqual(historical),"移动挂点回退与正向采样一致");
        triggered.Emit.Trigger=FxTrigger.Plane;
        parent.Move.Updates.Add(new(){Kind=FxUpdateKind.PlaneReflect,Strength=1});
        Require(Children(1.01f).Length==2 && Children(1.01f)[0].Origin.Y==0 && Children(.99f).Length==0,"首次碰撞在反射前检测，支持回退");
        parent.Move.Gravity=-8;
        Require(Children(.51f).Length==2,"编辑运动参数后刷新碰撞缓存");
        parent.Life.SizeTimes[1]=1;Reject(events.Validate,"重复关键帧");parent.Life.SizeTimes[1]=.1f;
        triggered.Draw.Texture.Width=3;Reject(events.Validate,"图像数据长度");triggered.Draw.Texture.Width=2;
        triggered.Emit.ParentOutput=1;Reject(events.Validate,"子发射器循环");triggered.Emit.ParentOutput=0;
        string file=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".cgfx");
        try
        {
            events.Save(file);
            var fromFile=FxGraph.Load(file);
            Require(fromFile.Snapshot().SequenceEqual(events.Snapshot()) &&
                FxSampler.At(fromFile,.51f).Count(p=>p.Layer==1)==2,"序列帧、曲线和多次爆发的文件往返");
            fromFile.Remove(0);fromFile.Validate();
            Require(fromFile.Layers[0].Emit.ParentOutput==-1,"移除父输出后解除事件绑定");
            legacy.Save(file);
            var copy=FxGraph.Load(file);
            Require(copy.Layers[0].Move.Updates is [{Kind:FxUpdateKind.Attraction,X:2},{Kind:FxUpdateKind.Vortex,Enabled:false}]
                && FxSampler.At(copy,.25f).First().Position()==Sample(),"保存更新顺序、参数和停用状态");
            fountain.Save(file);
            Require(FxGraph.Load(file).Snapshot().SequenceEqual(fountain.Snapshot()),"新发射形状和运动节点文件往返");
            File.Delete(file);
            EffectsPanel.CreateAsset(file);
            Require(FxGraph.Load(file).Layers.Count>0,"创建独立资产");
            try
            {
                EffectsPanel.CreateAsset(file);
                throw new InvalidOperationException("重复创建覆盖了已有资产");
            }
            catch(IOException) { }
            if(Thread.CurrentThread.GetApartmentState()==ApartmentState.STA)
            {
                CheckExport();
                var editedLife=new FxLife();int edits=0;
                var plot=new FxCurve(editedLife,FxChannel.Size,()=>edits++,()=>{}){Advanced=true};
                plot.SetLower(true);plot.Minimum(.2f);plot.HandleValue(.17f,false);plot.HandleValue(1.93f,true);
                plot.HandleValue(.17f,false,.82f);plot.HandleValue(1.93f,true,.23f);
                Require(editedLife.Shapes[FxChannel.Size].InWeight?[1]==.82f &&
                    editedLife.Shapes[FxChannel.Size].OutWeight?[1]==.23f,"双向切线权重独立编辑");
                Require(editedLife.Shapes[FxChannel.Size].Incoming[1]==.17f && editedLife.Shapes[FxChannel.Size].Outgoing[1]==1.93f,
                    "左右切线单独编辑");
                plot.Select(2,true);var block=plot.Copy();Require(block.Keys.Length==2,"多选复制曲线点");
                plot.Mirror(true);plot.Mirror(false);plot.Scale(.8f,.5f);
                Require(plot.Paste(block,.55f) && plot.Randomized && plot.Values.Length==7 && edits>5,"多选镜像、缩放、粘贴与随机范围");
                plot.Measure(new Size(620,280));plot.Arrange(new Rect(0,0,620,280));
                var target=new System.Windows.Media.Imaging.RenderTargetBitmap(620,280,96,96,System.Windows.Media.PixelFormats.Pbgra32);
                target.Render(plot);
                plot.Delete();Require(plot.Values.Length==5,"批量删除曲线点");
                var curveGraph=new FxGraph();curveGraph.Add("曲线验证",FxStyle.Glow).Life=editedLife;curveGraph.Validate();
                var panel=new EffectsPanel(file);
                Require(!panel.IsDirty,"打开原始资产");
                string curveFile=file+".cgcurve";
                try
                {
                    var preset=new FxCurveFile(1,FxChannel.Opacity,plot.CopyAll());preset.Save(curveFile);
                    var imported=FxCurveFile.Load(curveFile);
                    Require(imported.Curve.Keys.SequenceEqual(preset.Curve.Keys),"单曲线素材保留切线和随机范围");
                    panel.ImportCurve(curveFile);
                    Require(panel.IsDirty && panel.CanUndo,"导入曲线进入历史记录");
                    panel.Undo();Require(!panel.IsDirty,"撤销导入曲线");
                    var invalid=imported.Curve.Keys;
                    invalid[0]=invalid[0] with{Right=1.3f};
                    Reject(()=>imported.Save(curveFile),"无效曲线手柄");
                    Require(FxCurveFile.Load(curveFile).Curve.Keys.SequenceEqual(preset.Curve.Keys),"无效曲线未覆盖预设");
                }
                finally{File.Delete(curveFile);}
                var host=new Border {Child=panel};
                var inherited=new Style(typeof(Button));
                inherited.Setters.Add(new Setter(FrameworkElement.HeightProperty,117.0));
                host.Resources[typeof(Button)]=inherited;
                var size=new Size(960,580);
                host.Measure(size);host.Arrange(new Rect(size));host.UpdateLayout();
                static IEnumerable<DependencyObject> Walk(DependencyObject element)
                {
                    yield return element;
                    foreach(var node in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
                        foreach(var item in Walk(node))yield return item;
                }
                Require(!Walk(panel).OfType<Button>().Any(b=>b.Content is "打开" or "另存为"),"宿主负责文件操作");
                Require(Walk(panel).OfType<Button>().All(b=>b.Height!=117),"隔离宿主控件样式");
                var pause=Walk(panel).OfType<Button>().Single(b=>b.Content is "暂停");
                pause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!panel.IsDirty,"仅预览不修改文件");
                void Click(string text)=>Walk(panel).OfType<Button>().First(b=>b.Content as string==text)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var preview=Walk(panel).OfType<FxView>().Single();
                var original=preview.Graph;
                Require(Walk(panel).OfType<Button>().Count(b=>b.Content is "生命周期")==original.Layers.Count,
                    "系统概览中每个发射器拥有独立的模块栈");
                Click("网格");
                Require(!preview.GridVisible && !panel.IsDirty,"网格只影响预览");
                Click("网格");
                Click("放大");host.UpdateLayout();Click("还原");host.UpdateLayout();
                Require(!panel.IsDirty,"放大还原预览不修改资产");
                Click("＋ 定时爆发");host.UpdateLayout();
                Require(preview.Graph.Layers[0].Emit.Bursts.Count==1 && panel.IsDirty,"添加定时爆发");
                panel.Undo();original=preview.Graph;
                var rate=Walk(panel).OfType<Slider>().Single(s=>s.Maximum==300);
                var before=rate.Value;
                rate.Value=before+1;
                Require(panel.IsDirty && original.Layers[0].Emit.Rate==before+1,"细节面板更新当前发射器");
                rate.Value=before;
                Require(!panel.IsDirty,"恢复数值不留下修改");
                var start=preview.Seconds;
                Click("时间轴"); Click("下一帧"); host.UpdateLayout();
                Require(Math.Abs(preview.Seconds-start-1/30f)<.0001f,"时间轴单帧定位");
                Click("放大时间");host.UpdateLayout();Click("缩小");host.UpdateLayout();
                Require(!panel.IsDirty,"时间缩放不修改资源");
                Click("上一帧"); Click("节点图"); host.UpdateLayout();
                Click("＋"); Click("−"); Click("显示全部");
                Require(!panel.IsDirty,"节点图导航不修改文件");
                Click("生命周期");
                Require(Walk(panel).OfType<FxCurve>().Count()==4 && !panel.IsDirty,"从模块栈查看生命周期曲线");
                Walk(panel).OfType<FxCurve>().First().Adjust(.123f,.87f);
                Require(preview.Graph.Layers[0].Life.SizeTimes?[1]==.123f && panel.IsDirty,"修改关键帧时间");
                panel.Undo();original=preview.Graph;
                Click("＋ 渐变色标");
                Require(preview.Graph.Layers[0].Life.Gradient.Count==1,"增添中间色标");
                panel.Undo();original=preview.Graph;
                Click("独");
                Require(preview.Graph.Layers.Count(l=>l.Draw.Enabled)==1 && original.Layers.All(l=>l.Draw.Enabled)
                    && !panel.IsDirty,"独显仅屏蔽预览，不改写资产");
                Click("独"); Click("开");
                Require(!original.Layers[0].Draw.Enabled && panel.IsDirty,"关闭单个渲染输出");
                Click("关");
                Require(preview.Graph==original && !panel.IsDirty,"恢复全部渲染输出");
                Click("＋ 更新模块");
                Require(!panel.IsDirty,"进入更新模块不修改资产");
                Require(Walk(panel).OfType<Button>().Count(b=>b.Content is "＋ 节点")==original.Layers.Count,
                    "节点图的每个运动节点都有添加入口");
                foreach(var label in new[]{"点排斥","定向漂移","定向加速","正弦摆动","湍流","螺旋偏移","平面反射","球形约束"})
                    Click("＋ "+label);
                Require(original.Layers[0].Move.Updates.Select(u=>u.Kind).SequenceEqual(Enum.GetValues<FxUpdateKind>().Skip(2))
                    && !Walk(panel).OfType<Button>().Single(b=>b.Content is "＋ 涡旋").IsEnabled,"添加新节点并遵守数量上限");
                original.Validate();
                for(int i=0;i<FxMotion.MaxUpdates;i++)Click("×");
                Require(!panel.IsDirty,"移除新节点后恢复原图");
                Click("＋ 涡旋"); Click("＋ 点吸引");
                var modules=original.Layers[0].Move.Updates;
                Require(modules.Count==2 && original.Layers[1].Move.Updates.Count==0 && panel.IsDirty,"只向选中发射器添加更新模块");
                Click("独显");
                Require(preview.Graph.Layers[0].Move.Updates.Count==1 && modules.All(m=>m.Enabled),"更新模块独显不修改资产");
                Click("独显");
                Click("停用");
                Require(!modules[0].Enabled && modules[1].Enabled,"独立停用涡旋");
                Click("启用"); Click("↓");
                Require(modules[0].Kind==FxUpdateKind.Attraction,"下移更新模块");
                panel.Undo();
                Require(preview.Graph.Layers[0].Move.Updates[0].Kind==FxUpdateKind.Vortex && panel.CanRedo,"撤销更新模块排序");
                panel.Redo();
                Require(preview.Graph.Layers[0].Move.Updates[0].Kind==FxUpdateKind.Attraction,"重做更新模块排序");
                var spin=Walk(panel).OfType<Slider>().Single(s=>s.Minimum==-5 && s.Maximum==5);
                spin.Value=-2;
                Require(preview.Graph.Layers[0].Move.Updates[1].Strength==-2,"编辑涡旋反向转速");
                panel.Undo();
                Require(preview.Graph.Layers[0].Move.Updates[1].Strength==.6f && panel.CanRedo,"撤销参数编辑");
                Click("×"); Click("×");
                Require(!panel.CanRedo && !panel.IsDirty,"删除新增模块回到已保存状态，并清除旧的重做分支");
                var small=new Size(630,460);
                host.Measure(small);host.Arrange(new Rect(small));host.UpdateLayout();
                Click("系统概览"); host.UpdateLayout();
                Require(Walk(panel).OfType<Button>().Any(b=>b.Content is "参数" && b.ActualWidth>0) && !panel.IsDirty,
                    "小尺寸可从概览返回参数");
                Click("发射器"); host.UpdateLayout();
                Require(preview.ActualWidth>=300 && Walk(panel).OfType<GridSplitter>().Count()==3,"小尺寸切换系统概览与参数");
                var editor=Walk(panel).OfType<TextBox>().Single(t=>t.MaxLength==40);
                var name=editor.Text;
                editor.Text="庭灯烟羽";
                Require(panel.IsDirty,"编辑节点标记更改");
                editor.Text=name;
                Require(!panel.IsDirty,"撤销编辑清除标记");
                panel.ShowPreset(3);
                Require(panel.IsDirty && FxGraph.Load(file).Layers[0].Name==name,"替换预设保持原文件");
                try{panel.SaveAsset(Path.Combine(file,"blocked.cgfx"));throw new InvalidOperationException("无效保存错误");}
                catch(IOException){ }
                Require(panel.IsDirty,"保存失败保留编辑状态");
                panel.SaveAsset(file);
                Require(!panel.IsDirty && FxGraph.Load(file).Layers[0].Draw.Style==FxStyle.Decal,"保存预设");
                panel.ShowPreset(1);panel.ShowPreset(3);
                Require(!panel.IsDirty,"还原原始状态");
                Walk(panel).OfType<TextBox>().Single(t=>t.MaxLength==40).Text="庭灯法阵";
                string moved=file+".moved.cgfx";
                try
                {
                    panel.SaveAsset(moved);
                    Require(!panel.IsDirty && !new EffectsPanel(moved).IsDirty &&
                        FxGraph.Load(moved).Layers[0].Name=="庭灯法阵" && FxGraph.Load(file).Layers[0].Name!="庭灯法阵","变更目标路径");
                }
                finally {File.Delete(moved);}
            }
            File.WriteAllText(file,"v 0 0 0\nv 1 0 0\nv 0 0 1\nf -3 -2 -1\n");
            child.Emit.Shape=FxShape.Mesh;
            child.Emit.Triangles=FxMesh.Import(file);
            var cached=child.Emit.Surface();
            Require(ReferenceEquals(cached,child.Emit.Surface()),"复用网格面积表");
            child.Emit.Triangles[0]=.01f;
            Require(!ReferenceEquals(cached,child.Emit.Surface()),"原地修改顶点不复用旧网格");
            child.Emit.Triangles[0]=0;
            var p=new FxMesh(child.Emit.Triangles).Sample(.8f,.3f,.5f);
            Require(Vector3.Distance(p,new(.3f,0,.5f))<.0001f,"OBJ 表面采样");
            g.Save(file);
            var restored=FxGraph.Load(file);
            Require(FxSampler.At(g,.5f).Select(x=>x.Position()).SequenceEqual(
                FxSampler.At(restored,.5f).Select(x=>x.Position())),"文件往返");
            child.Emit.Triangles=[0,1,2];
            Reject(()=>g.Save(file),"坏网格不可覆盖文件");
            Require(FxGraph.Load(file).Layers.Count==1,"保留源文件");
            File.WriteAllText(file,"{\"Layers\":[null]}");
            Reject(()=>FxGraph.Load(file),"缺失节点");
        }
        finally {File.Delete(file);}
    }

    static void CheckExport()
    {
        byte[] pixels=[0,0,0,255,20,40,80,255,70,30,10,255];
        EnginePreview.RecoverAlpha(pixels,[255,255,255,255,147,167,207,255,70,30,10,255]);
        if(!pixels.SequenceEqual(new byte[]{0,0,0,0,40,80,159,128,70,30,10,255}))
            throw new InvalidOperationException("黑白背景透明度还原失败。");
        foreach(bool sequence in new[]{true,false})
        {
            if(FxSheet.Embedded(96) is not {Columns:12} || FxSheet.Embedded(37)!=null)
                throw new InvalidDataException("贴图自动布局错误。");
            var clip=new FxSheet(.1f,.3f,20,16,2,true,sequence,.5f,.5f);
            if(clip.Frames!=4 || clip.Validate()!=null)throw new InvalidDataException("导出采样区间错误。");
            byte[] Sample(float t)
            {
                var data=new byte[16*16*4];
                for(int i=0;i<data.Length;i+=4){data[i]=(byte)MathF.Round(t*100);data[i+3]=255;}
                return data;
            }
            var task=clip.Bake(Path.GetTempPath(),7,Sample,_=>{},CancellationToken.None);
            var dispatcher=System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var wait=new System.Windows.Threading.DispatcherFrame();
            task.ContinueWith(_=>dispatcher.InvokeAsync(()=>wait.Continue=false),TaskScheduler.Default);
            System.Windows.Threading.Dispatcher.PushFrame(wait);
            string dir=task.GetAwaiter().GetResult();
            try
            {
                System.Windows.Media.Imaging.BitmapSource? atlas=null;
                for(int i=0;i<4;i++)
                {
                    var image=clip.Read(dir,i,ref atlas);
                    var raw=new byte[16*16*4];image.CopyPixels(raw,64,0);
                    if(!raw.SequenceEqual(Sample(clip.Time(i))))throw new InvalidDataException("导出图集或序列重放像素错误。");
                }
                if(!File.Exists(Path.Combine(dir,"frames.json")))throw new InvalidDataException("缺失序列说明。");
                if(!sequence)
                {
                    var target=new FxOutput{Texture=new(){Width=32,Height=32}};
                    FxSheet.ImportLayout(Path.Combine(dir,"atlas.png"),target);
                    if(target.Rows!=2 || target.Columns!=2 || target.Fps!=20)throw new InvalidDataException("回导图集元数据错误。");
                }
            }
            finally
            {
                foreach(string file in Directory.EnumerateFiles(dir))File.Delete(file);
                Directory.Delete(dir,false);
            }
        }
    }
}

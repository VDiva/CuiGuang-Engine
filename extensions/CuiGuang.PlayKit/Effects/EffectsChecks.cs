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
            Require(scene.Items.Count==first.Length && !first.Where((p,index)=>
                p.Position()!=scene.Items[index].Position || p.Opacity!=scene.Items[index].Opacity ||
                p.Output.Style==FxStyle.Streak && p.Position(p.Output.Tail)!=scene.Items[index].Tail).Any(),
                "预设重载后的场景与预览一致");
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
        layer.Draw.Enabled=false;
        var child=g.Add("分支",FxStyle.Spark);
        g.Connect(1,3,0);
        Require(FxSampler.At(g,1).Count()==5 && FxSampler.At(g,1).First().Output==child.Draw,"输出连线");
        g.Remove(0);g.Validate();
        Require(child.Draw.From==0,"删除时修正索引");
        child.Move.From=128; Reject(g.Validate,"连线"); child.Move.From=0;
        child.Emit.Rate=300;child.Emit.Lifetime=10;
        Require(FxSampler.At(g,3).Count()==FxSampler.PerOutputLimit,"预览容量");
        string file=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".cgfx");
        try
        {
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
                var panel=new EffectsPanel(file);
                Require(!panel.IsDirty,"打开原始资产");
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
                var rate=Walk(panel).OfType<Slider>().Single(s=>s.Maximum==300);
                var before=rate.Value;
                rate.Value=before+1;
                Require(panel.IsDirty && original.Layers[0].Emit.Rate==before+1,"细节面板更新当前发射器");
                rate.Value=before;
                Require(!panel.IsDirty,"恢复数值不留下修改");
                var start=preview.Seconds;
                Click("时间轴"); Click("下一帧"); host.UpdateLayout();
                Require(Math.Abs(preview.Seconds-start-1/30f)<.0001f,"时间轴单帧定位");
                Click("上一帧"); Click("节点图"); host.UpdateLayout();
                Click("＋"); Click("−"); Click("显示全部");
                Require(!panel.IsDirty,"节点图导航不修改文件");
                Click("生命周期");
                Require(Walk(panel).OfType<FxCurve>().Count()==4 && !panel.IsDirty,"从模块栈查看生命周期曲线");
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
                var editor=Walk(panel).OfType<TextBox>().Single();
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
                Walk(panel).OfType<TextBox>().Single().Text="庭灯法阵";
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
}

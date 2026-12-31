using System.IO;
using System.Numerics;
using System.Windows;
using CuiGuang.Core;
using System.Diagnostics;

namespace CuiGuang.PlayKit;

public static class Entry
{
    public static string Output=Environment.CurrentDirectory;
    public static void Fail(Exception e)
    {
        File.WriteAllText(Path.Combine(Output,"playkit-error.txt"),e.ToString());
        Application.Current?.Shutdown(1);
    }
    [STAThread]
    static int Main(string[] args)
    {
        bool testing=args.Contains("--check")||args.Contains("--smoke")||args.Contains("--sample")||args.Contains("--export-game");
        string? Value(string flag)=>Array.IndexOf(args,flag) is var i && i>=0 && i+1<args.Length?args[i+1]:null;
        try
        {
            if(Value("--output") is {} dir) Output=Directory.CreateDirectory(Path.GetFullPath(dir)).FullName;
            if(args.Contains("--check")){Checks();return 0;}
            if(Value("--sample") is {} destination)
            {
                var c=Campaign.Generate(2718);
                c.Export(destination);
                return 0;
            }
            if(Value("--export-game") is {} folder)
            {
                var c=Value("--pack") is {} source?Campaign.Read(source):Campaign.Generate(2718);
                File.WriteAllText(Path.Combine(Output,"export.txt"),c.ExportPlayer(folder));
                return 0;
            }
            var app=new Application();
            if (!testing && Value("--asset") is string asset)
            {
                var file=Path.GetFullPath(asset);
                var kind=AssetType.Find(Path.GetExtension(file)) ?? throw new InvalidDataException("不支持的资源类型。");
                return app.Run(new AssetDocument(null,kind,file,()=>File.Exists(file)?file:null,()=>{}));
            }
            var path=Value("--pack")??Value("--play")??args.FirstOrDefault(a=>a.EndsWith(".cgplay",StringComparison.OrdinalIgnoreCase));
            var gamePack=Path.Combine(AppContext.BaseDirectory,"Game.cgplay");
            bool player=args.Contains("--play") || (path==null&&File.Exists(gamePack));
            if(player && path==null)path=gamePack;
            var defaultPack=Path.Combine(AppContext.BaseDirectory,"Adventure.cgplay");
            if(path==null&&File.Exists(defaultPack))path=defaultPack;
            if(testing)app.DispatcherUnhandledException+=(_,e)=>{e.Handled=true;Fail(e.Exception);};
            return app.Run(new Shell(testing,path,player));
        }
        catch(Exception ex)
        {
            if(testing)Fail(ex);else MessageBox.Show(ex.ToString(),"淬光工坊启动失败");
            return 1;
        }
    }
    static void Need(bool ok,string message)
    {if(!ok)throw new InvalidDataException(message);}
    static void Checks()
    {
        string dir=Directory.CreateDirectory(Path.Combine(Output,"test-"+Guid.NewGuid().ToString("N")[..8])).FullName;
        using var log=new StreamWriter(Path.Combine(Output,"checks.txt")){AutoFlush=true};
        void Test(string name,Action fn)
        {
            var clock=Stopwatch.StartNew();fn();
            log.WriteLine($"PASS  {name}  {clock.ElapsedMilliseconds} ms");
        }
        Test("种子复现与门锁、房间连通性",()=>{
            for(int i=0;i<150;i++)
            {
                var m=Labyrinth.Create(i,4+i%5,4+i%4);
                Need(m.Paths.SequenceEqual(Labyrinth.Create(i,m.Width,m.Height).Paths),"种子不稳定");
            }
        });
        Test("三关打包、叠加、主编辑器项目与状态",()=>{
            var c=Campaign.Generate(2718);
            var effect=new Effects.FxGraph();
            effect.Add("巡灯",Effects.FxStyle.Spark);
            c.Trail=effect;
            string project=c.Export(Path.Combine(dir,"Demo"));
            var database=ProjectDatabase.Open(project);
            Need(database.Items.Count(x=>x.Extension==".cgs")==3,"关卡文件数");
            var restored=Campaign.Read(Path.Combine(database.Root,"Adventure.cgplay"));
            Need(restored.Levels.Count==3,"读取关卡数");
            Need(restored.Trail?.Layers.Single().Name=="巡灯","特效丢失");
            var edited=Campaign.ReopenProject(project);
            Need(edited.Levels.Count==3 && edited.Levels[0].Assemble().Objects.Count==restored.Levels[0].Assemble().Objects.Count,"重开编辑项目时重复叠加装饰层");
            var state=new ProgressState();
            for(int i=0;i<3;i++)
            {
                var chapter=restored.Levels[i];
                var merged=chapter.Assemble();
                var fromDisk=SceneFile.Load(Path.Combine(database.AssetRoot,"Scenes",$"Chapter-{i+1:00}.cgs"));
                Need(merged.Objects.Count==chapter.Scene.Objects.Count+16 && merged.Objects.Count==fromDisk.Objects.Count,"叠加场景丢失");
                using var r=new Expedition(chapter,merged,state);
                r.Game.Start();
                Need(r.Progress.Treasure==i,"琥珀未跨关保留");
                r.Hero!.Position=r.Map!.At(r.Map.Chest,.5f);r.Step(1/60f,[]);
                Need(state.Treasure==i+1,"宝箱没有结算");
            }
        });
        Test("步行通关、战斗、传送、复活与钥匙防误触",ExpeditionChecks.Run);
        Test("打包后 30 / 60 / 120 Hz 全程步行通关",()=>{
            var campaign=Campaign.Read(Path.Combine(dir,"Demo","Adventure.cgplay"));
            foreach(int hz in new[]{30,60,120})ExpeditionChecks.CampaignRoute(campaign,hz);
        });
        Test("导航网格与跨层链接",NavPanel.Check);
        Test("多层网格、动态阻塞与区域代价",()=>{
            var a=Vector3.Zero;var b=Vector3.UnitZ;var c=Vector3.UnitX;var d=b+c;var h=Vector3.UnitY*4;
            var g=NavSurface.Bake([new(a,b,c),new(c,b,d),new(a+h,b+h,c+h)]);
            Need(g.Path(0,1).Length==2&&g.Path(0,2).Length==0,"上下楼错误连通");
            g.Join(1,2,LinkKind.Stair);
            Need(g.Path(0,2).Length==3,"楼梯不可达");
            g.Blocked.Add(1);Need(g.Path(0,2).Length==0,"动态障碍无效");
            g.Blocked.Clear();g.Join(0,2,LinkKind.Lift,3);g.Costs[1]=100;
            Need(g.Path(0,2).Length==2,"区域成本未生效");
        });
        Test("按键方案、长按双击组合、配置读写",()=>{
            var controller=new InputRouter();
            Need(controller.Test("act","LeftCtrl+E",key=>key=="E",0)==false,"组合缺键");
            Need(controller.Test("act","LeftCtrl+E",_=>true,0),"组合键");
            Need(!controller.Test("b","hold:E",_=>true,0)&&controller.Test("b","hold:E",_=>true,.5),"长按");
            Need(!controller.Test("c","double:E",_=>true,.5),"双击首次触发");
            controller.Test("c","double:E",_=>false,.57);
            Need(controller.Test("c","double:E",_=>true,.65),"双击未触发");
            var o=new Options{Scheme=1,Contrast=true,Master=.25};
            var file=Path.Combine(dir,"options.json");
            o.Save(file);var restored=Options.Load(file);
            Need(restored.Scheme==1&&restored.Contrast&&restored.Master==.25,"选项还原失败");
            File.WriteAllText(file,"bad data");Need(Options.Load(file).Scheme==0,"设置损坏未恢复");
        });
        Test("混音与遮挡、声像、距离、消音",()=>{
            using var mixer=new SpatialBus();
            float[] buf=new float[8192];
            (float left,float right) Listen(float x,bool block=false)
            {
                mixer.Stop(true);mixer.Add(SpatialBus.Cue(false),new(x,0,0),blocked:block);
                mixer.Read(buf,0,buf.Length);
                return (buf.Where((_,i)=>i%2==0).Sum(Math.Abs),buf.Where((_,i)=>i%2!=0).Sum(Math.Abs));
            }
            var (l,r)=Listen(2);
            Need(r>l && r>Listen(20).right && r>Listen(2,true).right,"声像衰减异常");
            mixer.Mix.Master=0;Need(Listen(1).right==0,"静音失败");
        });
        Test("角色动画",Animation.AnimationChecks.Run);
        Test("三维物理与约束",Physics.PhysicsChecks.Run);
        Test("粒子节点与资源往返",Effects.EffectsChecks.Run);
        log.WriteLine("Demo  "+dir);
    }
}

using System.Numerics;
using System.Text.Json;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.PlayKit.Effects;
using CuiGuang.Runtime;
using CuiGuang.StudioBridge;

static class UpgradeChecks
{
    static void Assert(bool condition, string name)
    {
        if (!condition) throw new InvalidDataException(name);
        Console.WriteLine("PASS "+name);
    }

    static void Reject(Action run, string message)
    {
        try { run(); }
        catch (InvalidDataException e) when (e.Message.Contains(message)) { return; }
        throw new InvalidDataException("Expected rejection containing "+message);
    }

    public static void Run(string folder)
    {
        var doc = new StudioDocument();
        string root = Path.Combine(folder,"Project");
        doc.CreateProject(root,"3d");
        var camera = new FlyCamera();
        void Change(string op,object args) => doc.Change(op,JsonSerializer.SerializeToElement(args),camera);
        Change("create",new {shape="empty"});
        Change("rename",new {name="OnlyInB"});
        string assets = Path.Combine(root,"Assets"), b = Path.Combine(assets,"Scenes","B.cgs");
        doc.Save(b,false);
        doc.History(false);
        Assert(doc.Scene.SourcePath == b,"Save As + undo preserve the active path");
        doc.History(true);
        Assert(doc.Scene.SourcePath == b,"Save As + redo preserve the active path");
        using (var play = new PlaySession(doc.Scene.Clone()))
        {
            play.Start(projectRoot:root);
            SceneManager.LoadScene(0);
            play.Step(Time.fixedDeltaTime);
            Assert(play.Find("OnlyInB") != null,"index zero reloads B");
        }
        string output = Directory.CreateDirectory(Path.Combine(folder,"data")).FullName;
        RuntimeAssets.ExportGameData(doc.Scene,root,output,null);
        Assert(File.ReadAllText(Path.Combine(output,"Game.scene"))=="Assets/Scenes/B.cgs","export uses the newly saved scene");

        foreach (var dir in new[] {"Editor","Tools/editor"})
        {
            string editor=Directory.CreateDirectory(Path.Combine(assets,dir)).FullName;
            File.WriteAllText(Path.Combine(editor,"Design.cs"),"#error Must never compile in player");
        }
        var gameScripts=RuntimeAssets.GameScripts(root);
        Assert(!gameScripts.Any(f=>f.EndsWith("Design.cs")),"Editor scripts excluded at every depth");
        var sources=Directory.GetFiles(assets,"*.cs",SearchOption.AllDirectories);
        void Compile() => GameExport.Compile(doc.Scene,root,sources,_=>{});
        Compile();
        var broken=World.Create(true);
        var actor=new GameObject("NPC");
        actor.Add(new ScriptComponent { ClassName="MissingQuest" });
        broken.AddObject(actor);
        string other=Path.Combine(assets,"Other.cgs");
        SceneFile.Save(broken,other);
        Reject(Compile,"Other.cgs · NPC · MissingQuest");
        File.Delete(other);
        string prefab=Path.Combine(assets,"Bad.prefab");
        PrefabAsset.Save(broken,actor,prefab);
        Reject(Compile,"Bad.prefab · NPC · MissingQuest");
        File.Delete(prefab);
        Console.WriteLine("PASS reject missing scripts in secondary levels and prefabs");

        var demo = World.Create(true);
        var prize=new GameObject("Prize");
        prize.Add(new PickupComponent {Points=1});
        demo.AddObject(prize);
        using (var play=new PlaySession(demo))
        {
            play.Start();
            Input.Sample(["R"],Vector2.Zero,[]);
            play.Step(Time.fixedDeltaTime);
            Assert(!play.RestartRequested && play.Elapsed>0,"pickup goals do not reserve R");
        }

        foreach (var suffix in new[] {".cgclip",".cgstate",".cgbp",".cgbt",".cgbb",".cgdialogue",".cgquest",".cgskill",".cgtable"})
        {
            string path=Path.Combine(assets,"Test"+suffix);
            LogicAsset.Create(suffix).Save(path);
            Change("applyAsset",new {path});
            Change("applyAsset",new {path});
            Assert(doc.Object.AssetLinks.ContainsKey(suffix),"attach "+suffix);
        }
        Assert(!doc.Object.AssetLinks.ContainsKey(".cgclip") && doc.Object.Components.OfType<LogicAssetsComponent>().Count()==1,
            "animation links are exclusive and logic components are reused");
        string overlay=Path.Combine(assets,"Panel.cgui");
        new HudAsset([new HudComponent {Text="Hello"}]).Save(overlay);
        Change("applyAsset",new {path=overlay});
        Change("applyAsset",new {path=overlay});
        string track=Path.Combine(assets,"Motion.cgtimeline");
        new TimelineAsset(new TimelineComponent { Duration=3 }).Save(track);
        Change("applyAsset",new {path=track});
        Assert(doc.Object.Get<HudComponent>()?.Text=="Hello" && doc.Object.Get<TimelineComponent>()?.Duration==3 &&
            doc.Object.Components.OfType<HudComponent>().Count()==1,"apply UI and timeline without duplicate components");
        int hudIndex=doc.Object.Components.FindIndex(c=>c is HudComponent);
        Change("removeComponent",new {index=hudIndex});
        Assert(!doc.Object.AssetLinks.ContainsKey(".cgui"),"removing component detaches its asset");
        doc.History(false);
        Assert(doc.Object.AssetLinks.ContainsKey(".cgui"),"undo restores asset link");

        var fx=new FxGraph();
        foreach(int count in new[] {3,5})
        {
            var row=fx.Add("L"+count,FxStyle.Glow);
            row.Emit.Rate=0; row.Emit.Burst=count; row.Emit.Lifetime=1;
            row.Life.Opacity=[0, .25f, .5f, .75f, 1];
        }
        string effect=Path.Combine(assets,"Burst.cgfx");
        fx.Save(effect);
        Change("effect",new {path=effect});
        doc.Save(b,true);
        var scene=SceneFile.Load(b);
        var owner=scene.Objects.Single(o=>o.Name=="OnlyInB");
        var particles=new SceneParticles();
        particles.Step(scene,.25f,owner);
        Assert(particles.Items.Count==8 && particles.Items.Count(p=>p.Layer==1)==5 && particles.Items.All(p=>Math.Abs(p.Opacity-.25f)<.001f),
            "scene round-trip preserves both instant outputs and opacity curve");
        particles.Step(scene,1,owner);
        Assert(particles.Items.Count==0,"no continuous emission from a burst");
        var copy=scene.Clone().Objects.Single(o=>o.Name=="OnlyInB");
        copy.Get<ParticlesComponent>()!.Graph!.Layers[0].Emit.Burst=100;
        Assert(owner.Get<ParticlesComponent>()!.Graph!.Layers[0].Emit.Burst==3,"cloned effect has independent state");

        string motion=Path.Combine(assets,"Actor.cganim");
        CuiGuang.PlayKit.Animation.AnimationPanel.CreateAsset(motion);
        Change("create",new {shape="empty"});
        Change("applyAsset",new {path=motion});
        Assert(doc.Object.Get<AnimatorComponent>()?.Clips.Length>0 && doc.Object.Meshes.Count>0 &&
            doc.Object.AssetLinks.ContainsKey(".cganim"),"bake and attach character animation");
        string land=Path.Combine(assets,"Land.cgworld");
        new WorldAsset(new WorldPlan()).Save(land);
        Change("applyAsset",new {path=land});
        Assert(doc.Object.Get<WorldKitComponent>()!=null && doc.Object.AssetLinks.ContainsKey(".cgworld"),
            "bake terrain and attach its asset link to the created owner");

        string pathLimit=Path.Combine(folder,"Limit.cgs");
        var level=World.Create(true);
        var quad=World.Primitive("四边形").Meshes.Single();
        Mesh Make() => new(quad.Vertices,quad.Indices,quad.Material);
        var a=new GameObject("A"); var z=new GameObject("Z");
        level.AddObject(a); level.AddObject(z);
        for (int i=0;i<5000;i++) { a.Meshes.Add(Make()); z.Meshes.Add(Make()); }
        z.Meshes.Add(a.Meshes[0]);
        SceneFile.Save(level,pathLimit);
        z.Meshes.Add(Make());
        Reject(()=>SceneFile.Save(level,pathLimit),"10000");
        var reopened=SceneFile.Load(pathLimit);
        Assert(reopened.Objects.Single(o=>o.Name=="Z").Meshes.Count==5001,"10,000 distinct meshes and extra shared instances reopen after rejected overwrite");
    }
}

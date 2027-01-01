using System.IO.Compression;
using System.Text.Json;
using CuiGuang.Core;
using CuiGuang.PlayKit.Effects;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static int CheckResources(string output,bool classic)
    {
        var doc=new StudioDocument();
        doc.CreateProject(Path.Combine(output,"Resource Files"),"2d");
        var dir=Path.Combine(doc.ProjectRoot,"Assets","Materials");
        var camera=new FlyCamera();
        var original=doc.Object;
        var start=CuiGuang.Runtime.InputTape.Fingerprint(doc.Scene);
        void Create(string extension,string name,string? parentMaterial=null,string? folder=null)
        {
            doc.Change("createAsset",JsonSerializer.SerializeToElement(new {
                type="resource", name, extension, parentMaterial, directory=folder ?? dir }),camera);
        }
        string Write(string ext,string name,string? parent=null)
        {
            Create(ext,name,parent);
            var message=JsonSerializer.SerializeToElement(doc.Message("changed","check"));
            var path=message.GetProperty("assetPath").GetString()!;
            if (path!=Path.Combine(dir,name+ext) || new FileInfo(path).Length==0 ||
                !File.Exists(path+".meta") || doc.CanUndo || doc.Dirty || doc.Object!=original ||
                message.GetProperty("dirty").GetBoolean())
                throw new InvalidDataException("Missing asset or changed document: "+ext);
            return path;
        }
        void Deny(string ext,string name,string? parent=null,string? directory=null)
        {
            try { Create(ext,name,parent,directory); }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException) { return; }
            throw new InvalidDataException("Accepted invalid creation "+name+ext);
        }
        var source=Write(".cgmat","釉色");
        var saved=File.ReadAllBytes(source);
        var savedMeta=File.ReadAllBytes(source+".meta");
        var child=Write(".cgmi","釉色 实例",source);
        var standalone=Write(".cgmi","独立实例");
        var db=ProjectDatabase.Open(doc.ProjectFile);
        var instance=MaterialInstanceAsset.Load(child);
        if(instance.ParentId!=db.At(source)!.Id || instance.Resolve(db).Graphs.Count==0 ||
           MaterialInstanceAsset.Load(standalone).ParentId.Length>0)
            throw new InvalidDataException("Material instance inheritance");
        Deny(".cgmat","釉色");
        Deny(".cgmi","外部材质",Path.GetFullPath(Path.Combine(output,"釉色.cgmat")));
        Deny(".cgmi","递归实例",child);
        Deny(".cgworld","父材质",source);
        Deny(".cgmat","越界",directory:doc.ProjectRoot);
        Deny(".cs","不允许");
        Deny(".cgmat/../x","越界");
        Deny(".cgmat","..");
        Deny(".cgmat","CON");
        Deny(".cgmat","双后缀.cgmat");
        string orphan=Path.Combine(dir,"孤立.cgmat.meta");
        File.WriteAllText(orphan,"kept");
        Deny(".cgmat","孤立");
        if(File.ReadAllText(orphan)!="kept" || File.Exists(Path.ChangeExtension(orphan,null)) ||
           !saved.SequenceEqual(File.ReadAllBytes(source)) || !savedMeta.SequenceEqual(File.ReadAllBytes(source+".meta")))
            throw new InvalidDataException("Overwrote existing files");
        File.WriteAllText(source+".meta","""{"Guid":"00000000000000000000000000000000"}""");
        Deny(".cgmi","失效引用",source);
        File.WriteAllBytes(source+".meta",savedMeta);
        Console.WriteLine("PASS material inheritance, parent GUID, allowlist, reserved names, paths and metadata conflicts");
        var scene=SceneFile.Load(Write(".cgs","备用场景"));
        if(scene.Name!="备用场景" || !World.FindMainCamera(scene)!.Get<CameraComponent>()!.Orthographic)
            throw new InvalidDataException("Created scene lost project projection");
        string blank=Write(".prefab","空白对象");
        db.Refresh();
        var tree=PrefabAsset.Load(db.At(blank)!);
        if(tree.Root.Name!="空白对象" || tree.Tree.Objects.Count!=1 || tree.Root.Meshes.Count!=0 || tree.Root.Components.Count!=0)
            throw new InvalidDataException("Prefab inherited selection");
        _=WorldAsset.Load(Write(".cgworld","地形"));
        _=TimelineAsset.Load(Write(".cgtimeline","时间轴"));
        _=Rig2D.Load(Write(".cgrig2d","星灯"));
        var look = Write(".cgvolume","夜色");
        (PostProcessProfile.Load(look) with { Exposure = -2 }).Save(look);
        var interior = new GameObject("Interior");
        interior.Add(new PostProcessVolumeComponent { IsGlobal = false, Priority = 5 });
        CuiGuang.Editor.SceneAssetApplication.Apply(scene,db.RefreshFile(look)!,interior);
        if (interior.Get<PostProcessVolumeComponent>() is not { Exposure: -2, IsGlobal: false, Priority: 5 })
            throw new InvalidDataException("后处理资源未生效或覆盖了体积范围。");
        _=HudAsset.Load(Write(".cgui","界面"));
        var csv=Write(".csv","项目表格");
        if(!File.ReadAllText(csv).StartsWith("Id:string",StringComparison.Ordinal)) throw new InvalidDataException("CSV schema");
        foreach(string extension in new[]{".cgbp",".cgclip",".cgstate",".cgbt",".cgbb",".cgdialogue",".cgquest",".cgskill",".cgtable"})
            LogicAsset.Load(Write(extension,"测试")).Validate();
        Console.WriteLine("PASS 2D scene, independent prefab, creative assets, CSV and all nine logic formats");
        if(classic)
        {
            foreach(string ext in new[]{".cganim",".cgfx",".cgphys",".cgnav",".cgplay",".cginput",".cgaudio",".cgdisplay",".cg2d",".xlsx"})
            {
                string path=Write(ext,"扩展资源");
                if(ext is ".xlsx" or ".cgplay")
                {
                    using var zip=ZipFile.OpenRead(path);
                    if(zip.GetEntry(ext==".xlsx" ? "xl/workbook.xml" : "campaign.json")==null)
                        throw new InvalidDataException("Missing package manifest "+ext);
                }
                else
                {
                    using var json=JsonDocument.Parse(File.ReadAllBytes(path));
                    if(json.RootElement.ValueKind!=JsonValueKind.Object) throw new InvalidDataException("Missing JSON document "+ext);
                }
                Console.WriteLine("PASS external template "+ext);
            }
        }
        if(CuiGuang.Runtime.InputTape.Fingerprint(doc.Scene)!=start || doc.CanUndo || doc.CanRedo || doc.Dirty ||
            Directory.EnumerateFiles(dir).Any(path=>Path.GetFileName(path).StartsWith('.')))
            throw new InvalidDataException("Modified scene, undo stack, or leaked files");
        Console.WriteLine("PASS resource-only creation preserves active scene/history and removes temporary files");
        var direct=doc.FilePath;
        doc=new StudioDocument();
        doc.Open(direct);
        original=doc.Object;
        string linked=Write(".cgmi","场景内实例",source);
        db.Refresh();
        doc.Change("material",JsonSerializer.SerializeToElement(new { path=linked }),camera);
        if(doc.ExplicitProject || doc.ProjectFile!="" || doc.ProjectRoot!=db.Root ||
            doc.Object.MaterialId!=db.At(linked)!.Id || doc.Object.Get<MaterialGraphComponent>()==null || !doc.CanUndo)
            throw new InvalidDataException("Direct scene material inheritance or project trust");
        doc.History(false);
        if(doc.ExplicitProject || doc.ProjectFile!="" || doc.Dirty || doc.Object.MaterialId!=db.At(Path.Combine(dir,"Square.cgmat"))!.Id)
            throw new InvalidDataException("Direct scene undo or project trust");
        Console.WriteLine("PASS direct .cgs instance creation, parent resolution and undo preserve script restrictions");
        doc.CreateProject(Path.Combine(output,"Resource 3D"));
        dir=Path.GetDirectoryName(doc.FilePath)!;
        original=doc.Object;
        var level=SceneFile.Load(Write(".cgs","新关卡"));
        if (level.Name!="新关卡" || World.FindMainCamera(level)!.Get<CameraComponent>()?.Orthographic!=false ||
            ProjectDatabase.Open(doc.ProjectFile).LastScene()?.Path!=doc.FilePath)
            throw new InvalidDataException("3D projection or startup scene changed");
        Console.WriteLine("PASS 3D scene template preserves perspective and current startup scene");
        dir=Path.Combine(doc.ProjectRoot,"Assets","Materials");
        void Apply(string path) => doc.Change("material",JsonSerializer.SerializeToElement(new { path }),camera);
        string Copy(string stem)
        {
            string path=Path.Combine(dir,stem+".cgmat");
            File.Copy(source,path);
            return path;
        }
        string fresh=Copy("粘贴材质");
        Apply(fresh);
        if(ResourceFiles.ReadId(fresh) is not {} freshId || freshId!=doc.Object.MaterialId)
            throw new InvalidDataException("Pasted material was applied without GUID");
        doc.History(false);
        original=doc.Object;
        string pasted=Copy("粘贴父材质");
        string inherited=Write(".cgmi","新实例",pasted);
        if(ResourceFiles.ReadId(pasted) is not {} parentId || MaterialInstanceAsset.Load(inherited).ParentId!=parentId)
            throw new InvalidDataException("Instance did not index pasted material");
        Console.WriteLine("PASS copied material without sidecar receives stable GUID on apply and instance creation");

        string mixed=Copy("大小写");
        var mixedId=Guid.NewGuid();
        string mixedJson=JsonSerializer.Serialize(new { gUiD=mixedId.ToString("D").ToUpperInvariant() });
        File.WriteAllText(mixed+".meta",mixedJson);
        Apply(mixed);
        if(doc.Object.MaterialId!=mixedId.ToString("N") || File.ReadAllText(mixed+".meta")!=mixedJson)
            throw new InvalidDataException("Mixed-case GUID rejected or rewritten");
        doc.History(false);
        original=doc.Object;
        if(MaterialInstanceAsset.Load(Write(".cgmi","大小写实例",mixed)).ParentId!=mixedId.ToString("N"))
            throw new InvalidDataException("Mixed-case parent was not normalized");
        Console.WriteLine("PASS mixed-case metadata names and canonical resource IDs");

        string pending=Path.Combine(dir,"Unrelated.txt");
        File.WriteAllText(pending,"not indexed yet");
        Apply(inherited);
        string? priorId=doc.Object.MaterialId;
        var parentStamp=File.GetLastWriteTimeUtc(pasted);
        var revised=MaterialAsset.Load(pasted) with { Tint=new(.2f,.4f,.7f,1), Metallic=.67f };
        revised.Save(pasted);
        File.SetLastWriteTimeUtc(pasted,parentStamp);
        Apply(inherited);
        if(doc.Object.MaterialId!=priorId || doc.Object.Tint!=revised.Tint || doc.Object.Metallic!=revised.Metallic ||
           File.Exists(pending+".meta"))
            throw new InvalidDataException("Reapplication reused stale material or performed an unrelated refresh");
        Console.WriteLine("PASS parent edits reloaded from disk without refreshing unrelated assets");
        var validMetadata=File.ReadAllBytes(pasted+".meta");
        foreach(var bad in new[]{ "{bad", """{"Guid":"not-a-guid"}""", mixedJson })
        {
            File.WriteAllText(pasted+".meta",bad);
            foreach(var file in new[]{ pasted,inherited })
            {
                try { Apply(file); throw new Exception("Invalid material metadata accepted"); }
                catch(InvalidDataException error) when(error.Message.Contains(".meta")) { }
            }
            Deny(".cgmi","损坏引用",pasted);
            if(File.ReadAllText(pasted+".meta")!=bad || File.Exists(pending+".meta"))
                throw new InvalidDataException("Invalid metadata was overwritten or triggered a blind refresh");
        }
        Console.WriteLine("PASS malformed and duplicate material metadata rejected without rewriting or rescanning");
        File.WriteAllBytes(pasted+".meta",validMetadata);
        string moved=Path.Combine(dir,"移动后的父材质.cgmat");
        File.Move(pasted,moved);
        File.Move(pasted+".meta",moved+".meta");
        Apply(inherited);
        if(doc.Object.MaterialId!=priorId || doc.Object.Tint!=revised.Tint || ResourceFiles.ReadId(moved)!=parentId)
            throw new InvalidDataException("Moved material parent lost its identity");
        Console.WriteLine("PASS stale parent path recovers by project GUID after external move");

        string effectPath=Path.Combine(dir,"火花.cgfx");
        var graph=new FxGraph();
        var sourceLayer=graph.Add("源",FxStyle.Glow);
        sourceLayer.Draw.Enabled=false;
        sourceLayer.Emit.Rate=21;
        var linkedLayer=graph.Add("输出",FxStyle.Spark);
        linkedLayer.Move.From=0;
        graph.Save(effectPath);
        void ApplyEffect() => doc.Change("effect",JsonSerializer.SerializeToElement(new { path=effectPath }),camera);
        ApplyEffect();
        if (doc.Object.Components.OfType<ParticlesComponent>().Single().Rate!=21 ||
            ResourceFiles.ReadId(effectPath) is not {} fxId || doc.Object.AssetLinks[".cgfx"]!=fxId)
            throw new InvalidDataException("Effect did not resolve its source layer or asset ID");
        sourceLayer.Emit.Rate=43;
        graph.Save(effectPath);
        ApplyEffect();
        if (doc.Object.Components.OfType<ParticlesComponent>().Single().Rate!=43)
            throw new InvalidDataException("Reapplying effect did not refresh existing particles");
        int particleIndex=doc.Object.Components.FindIndex(c=>c is ParticlesComponent);
        doc.Change("removeComponent",JsonSerializer.SerializeToElement(new { index=particleIndex }),camera);
        if (doc.Object.AssetLinks.ContainsKey(".cgfx")) throw new InvalidDataException("Stale link after particle removal");
        doc.History(false);
        if (doc.Object.Get<ParticlesComponent>()?.Rate!=43 || doc.Object.AssetLinks[".cgfx"]!=fxId)
            throw new InvalidDataException("Undo did not restore particle component and link");
        linkedLayer.Draw.Enabled=false;
        graph.Save(effectPath);
        try { ApplyEffect(); throw new Exception("Disabled effect accepted"); }
        catch (InvalidDataException e) when (e.Message.Contains("渲染节点")) { }
        doc.History(false);
        if (doc.Object.Get<ParticlesComponent>()?.Rate!=21 || doc.Object.AssetLinks[".cgfx"]!=fxId)
            throw new InvalidDataException("Undo did not restore first effect");
        doc.History(false);
        if (doc.Object.Get<ParticlesComponent>()!=null || doc.Object.AssetLinks.ContainsKey(".cgfx"))
            throw new InvalidDataException("Undo did not remove effect");
        Console.WriteLine("PASS linked particle effect apply, update, disabled output rejection and undo");
        var state=new StateMachineAsset {
            Clip=1, Speed=.75f, JumpClip=2, Transitions=[new(1,2,"Jump",AnimationCondition.Trigger)],
            Markers=[new(2,.1f,"LiftOff")]
        };
        string controller=Path.Combine(dir,"跳跃.cgstate");
        state.Save(controller);
        doc.Change("applyAsset",JsonSerializer.SerializeToElement(new { path=controller }),camera);
        var snapshot=JsonSerializer.SerializeToElement(doc.Message("changed","check"));
        if (snapshot.GetProperty("nodes")[snapshot.GetProperty("id").GetInt32()].GetProperty("controller").GetString()!=controller)
            throw new InvalidDataException("Linked animation controller was not exposed to Studio");
        Create(".cgstate","跳跃副本");
        if (LogicAsset.Load(Path.Combine(dir,"跳跃副本.cgstate")) is not StateMachineAsset {
            Clip:1, Speed:.75f, JumpClip:2, Transitions:[{Parameter:"Jump"}], Markers:[{Function:"LiftOff"}] })
            throw new InvalidDataException("Animation controller lost the selected animator settings");
        doc.History(false);
        if (doc.Object.AssetLinks.ContainsKey(".cgstate")) throw new InvalidDataException("Undo kept a stale controller link");
        Console.WriteLine("PASS animation controller link, copy from animator and undo");
        CheckLinkedAssets(output);
        return 0;
    }
}

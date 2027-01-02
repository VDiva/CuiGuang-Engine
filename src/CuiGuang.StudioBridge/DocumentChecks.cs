using System.Text.Json;
using CuiGuang.Core;
using Microsoft.CodeAnalysis.CSharp;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    static int CheckDocument(string output)
    {
        static void Verify(bool result, string label)
        {
            if (!result) throw new InvalidDataException(label);
            Console.WriteLine("PASS " + label);
        }
        // Keep CLI paths consistent with DirectoryInfo.FullName in the checks,
        // including relative paths and mixed Windows separators.
        output = Directory.CreateDirectory(output).FullName;
        if (OperatingSystem.IsWindows())
        {
            string file = Path.Combine(output,"sharing.prefab"), temp = file + ".tmp";
            File.WriteAllText(file,"before");
            File.WriteAllText(temp,"after");
            int checks = 0;
            using (var reader = File.OpenRead(file))
                StudioDocument.CommitPrefab(temp,file,() =>
                {
                    if (++checks == 2) reader.Dispose();
                    return true;
                });
            Verify(checks >= 2 && File.ReadAllText(file) == "after", "prefab replace recovers from a transient reader");
            File.WriteAllText(temp,"pending");
            checks = 0;
            using (var reader = File.OpenRead(file))
            {
                try
                {
                    StudioDocument.CommitPrefab(temp,file,() =>
                    {
                        if (++checks == 1) return true;
                        reader.Dispose();
                        File.WriteAllText(file,"external");
                        return false;
                    });
                    throw new InvalidOperationException("Overwrote a concurrent change.");
                }
                catch (IOException) { }
            }
            Verify(File.ReadAllText(file) == "external" && File.ReadAllText(temp) == "pending",
                "prefab replace revalidates before retry");
        }
        CheckPerformanceInspection();
        CheckIndexedScene(output);
        CheckAtlasRefresh();
        CheckSelectionEdits(output);
        SkyboxFacesChecks.Run();
        CheckSkySettings(output);
        CheckPlacement(output);
        CheckLevelEditing();
        CheckWorldTools();
        CheckFlight();
        CheckPlayInput();
        CheckPlayInspector(output);
        CheckScriptReload(output);
        CheckIdeProject(output);
        CheckObjectCreation(output);
        CheckUiPrefabs(Path.Combine(output, "UiPrefabProject"));
        var doc = new StudioDocument();
        var cam = new FlyCamera();
        void Change(string op, object fields) => doc.Change(op, JsonSerializer.SerializeToElement(fields), cam);
        doc.Open("", true);
        Verify(doc.Scene.Objects.Count == 2, "empty scene");
        foreach (var shape in new[] {"cube","quad","sphere","cylinder","capsule","plane","light","empty"})
            Change("create", new {shape});
        Verify(doc.Scene.Objects.Skip(2).Take(6).All(n => n.Meshes.Single().Indices.Length > 0), "primitives");
        int group = doc.Selected;
        Change("reparent", new {id=2,parent=group});
        try { Change("reparent",new {id=group,parent=2}); throw new Exception("cycle accepted"); }
        catch (InvalidOperationException) { }
        Verify(doc.Scene.Objects[2].Parent == doc.Scene.Objects[group], "failed edit is atomic");
        Change("duplicate",new {id=group});
        Verify(doc.Scene.DescendantsOf(doc.Object).Count() == 1,"duplicate subtree");
        Change("delete",new {id=doc.Selected});
        doc.History(false);
        Verify(doc.Scene.Objects.Count == 12,"undo delete");
        doc.History(true);
        Verify(doc.Scene.Objects.Count == 10,"redo delete");
        Change("layer",new {id=2,value=5});
        var layers = JsonSerializer.SerializeToElement(new {id=2,ids=new[]{2,3},value=31});
        doc.Change("layer",layers,cam);
        var delta = doc.TryTakeIncrementalIds("layer",layers);
        Verify(delta is { } change && change.Updated.SequenceEqual(new[]{2,3}) &&
            change.Selection?.SequenceEqual(new[]{2,3}) == true &&
            JsonSerializer.SerializeToElement(doc.NodeUpdatedMessage(change.Updated))
                .GetProperty("updates").EnumerateArray().All(item=>item.GetProperty("node").GetProperty("layer").GetInt32()==31),
            "inspector layer and multiple selection");
        doc.History(false);
        Verify(doc.Scene.Objects[2].Layer==5 && doc.Scene.Objects[3].Layer==0,"undo layer change");
        doc.History(true);
        try { Change("layer",new {ids=new[]{2,3},value=32}); throw new Exception("invalid layer accepted"); }
        catch (ArgumentOutOfRangeException) { }
        Verify(doc.Scene.Objects[2].Layer==31 && doc.Scene.Objects[3].Layer==31,"redo layer and reject invalid layer");
        Change("addComponent",new {id=2,type="Rotate"});
        Change("property",new {id=2,index=1,name="DegreesPerSecond",value="270"});
        var path=Path.Combine(output,"saved.cgs");
        doc.Save(path,false);
        doc.Edit(JsonSerializer.SerializeToElement(new {id=2,values=new[]{1,2,3,0,0,0,1,1,1},enabled=true}),true);
        doc.History(false);
        Verify(!doc.Dirty && doc.Object.Get<RotateComponent>()?.DegreesPerSecond == 270,"save marker and properties");
        doc.History(true);
        doc.Save(path,true);
        doc.Open(path);
        Verify(doc.Scene.Objects[2].Position.X == 1,"save and reopen");
        Verify(doc.Scene.Objects[2].Layer==31 && doc.Scene.Objects[3].Layer==31,"save and reopen layers");
        File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddHours(-1));
        try { doc.Save(path,true); throw new Exception("overwrote external edit"); }
        catch (IOException) { Console.WriteLine("PASS external change detected"); }
        doc.Open(path);
        var previousTime = File.GetLastWriteTimeUtc(path);
        var bytes = File.ReadAllBytes(path);
        bytes[^2]^=1;
        File.WriteAllBytes(path,bytes);
        File.SetLastWriteTimeUtc(path,previousTime);
        try { doc.Save(path,true); throw new Exception("overwrote same-size external edit"); }
        catch (IOException) { Console.WriteLine("PASS same timestamp and length conflict"); }
        bytes[^2]^=1;
        File.WriteAllBytes(path,bytes);
        doc.CreateProject(Path.Combine(output,"Recovery"));
        string manifest=doc.ProjectFile;
        string alternate=Path.Combine(doc.ProjectRoot,"Assets","Scenes","Woodland.cgs");
        Change("create",new {shape="cube"});
        doc.Save(alternate,false);
        doc.Open(manifest);
        Verify(doc.FilePath==alternate && !doc.NeedsBackup,"resume last scene");
        Change("rename",new {id=2,name="Bridge"});
        Verify(doc.NeedsBackup, "edited project needs checkpoint");
        var checkpoint=doc.Backup().GetAwaiter().GetResult();
        Verify(!doc.NeedsBackup && doc.Dirty,"background snapshot retains dirty state");
        Change("rename",new {id=2,name="Next"});
        try { doc.RestoreBackup("../Woodland.cgs"); throw new Exception("invalid restore path"); }
        catch (FileNotFoundException) {}
        doc.RestoreBackup(Path.GetFileName(checkpoint));
        Verify(doc.Scene.Objects[2].Name=="Bridge" && doc.Dirty && doc.FilePath=="" && doc.ExplicitProject
            && SceneFile.Load(alternate).Objects[2].Name!="Bridge","restore as unsaved scene with original intact");
        var projectSettings = ProjectSettings.Load(doc.ProjectRoot);
        projectSettings.PhysicsLayers.Names[31] = "角色";
        projectSettings.Save(doc.ProjectRoot);
        doc.ReloadSettings();
        var labels = JsonSerializer.SerializeToElement(doc.Message("loaded","test")).GetProperty("layerLabels");
        Verify(labels.GetArrayLength()==32 && labels[31].GetString()=="31 · 角色" && labels[1].GetString()=="1",
            "inspector refreshes project layer names without changing layer IDs");
        doc.Save(Path.Combine(output,"standalone.cgs"),false);
        Verify(!doc.ExplicitProject && doc.ProjectRoot.Length==0 && doc.ProjectFile.Length==0 &&
            doc.LayerLabels().Length==0,"standalone save detaches project and layer names");
        doc.CreateProject(Path.Combine(output,"Inspector"));
        Change("create",new {shape="cube"});
        int editedObject=doc.Selected;
        Change("property",new {index=0,name="Size.X",value="4.5"});
        Change("property",new {index=0,name="Shape",value="Sphere"});
        var collider=doc.Object.Get<ColliderComponent>()!;
        Verify(collider.Size == new System.Numerics.Vector3(4.5f,1,1) && collider.Shape==CollisionShape.Sphere,
            "editable Vector3 component axes and enum");
        try { Change("property",new {index=0,name="Size.Z",value="NaN"}); throw new Exception("nonfinite vector accepted"); }
        catch (InvalidDataException) { }
        Change("addComponent",new { type="VideoPlayer" });
        Change("property",new { index=1,name="Volume",value="0.35" });
        Verify(doc.Object.Get<VideoPlayerComponent>()!.Volume==.35f,"video player settings");
        var nativeProperties = new ScriptProperties();
        var layout = new RectTransformComponent();
        var canvas = new CanvasComponent();
        nativeProperties.Set(layout,"AnchoredPosition.Y","-12.5","",_=>throw new Exception(),doc.Scene);
        nativeProperties.Set(canvas,"ReferenceResolution.X","1920","",_=>throw new Exception(),doc.Scene);
        try { nativeProperties.Set(layout,"AnchoredPosition.Z","1","",_=>throw new Exception(),doc.Scene); throw new Exception("Vector2 Z accepted"); }
        catch (InvalidDataException) { }
        try { nativeProperties.Set(layout,"AnchoredPosition.X","Infinity","",_=>throw new Exception(),doc.Scene); throw new Exception("infinity accepted"); }
        catch (InvalidDataException) { }
        var nativeRows = nativeProperties.Describe(canvas,"",_=>throw new Exception(),new ReferenceChoices(doc.Scene)).ToArray();
        Verify(layout.AnchoredPosition==new System.Numerics.Vector2(0,-12.5f) &&
            canvas.ReferenceResolution==new System.Numerics.Vector2(1920,600) &&
            nativeRows.Any(p=>p.name=="ReferenceResolution.X" && p.value=="1920") &&
            !nativeRows.Any(p=>p.name is "ScriptId" or "CameraId" or "ReferenceResolution.Z"),
            "native Vector2 edits with private identifiers hidden");

        string source=Path.Combine(doc.ProjectRoot,"Assets","Scripts","Probe.cs");
        File.WriteAllText(source,"""
            using CuiGuang;
            public sealed class Probe : Behaviour
            {
                enum Tone { Cold = 2, Warm = 7 }
                public Probe() => throw new System.Exception("Inspector cannot instantiate a script.");
                [Header("运动参数"), Tooltip("每秒移动的距离"), Range(-2.5f, 3.5f)]
                public float Speed = -1.25f;
                [Serialize, CuiGuang.RangeAttribute(max: 10, min: -2)]
                [Tooltip("重复次数")]
                private int count = 9;
                [Serialize] private string text = "初始";
                [Serialize] private Tone tone = Tone.Warm;
                [Header("位置与显示"), Tooltip("局部偏移")]
                public Vector3 Offset = new(1.2f, -3, 4);
                public bool Visible = true;
                [Header("场景引用"), Tooltip("要观察的对象")] public GameObject Subject;
                [Serialize] Transform Pivot;
                public ColliderComponent Hit;
                public GameObject View;
                public static int Shared;
                public readonly int ReadOnly = 9;
                public const int Constant = 400;
                [HideInInspector] public int Hidden;
                [System.NonSerialized] public float Transient;
                private float Secret;
            #if FEATURE_TUNING
                public int Tuning = 42;
            #endif
            }
            """);
        Change("attachScript",new {path=source});
        Dictionary<string,JsonElement> FieldInfo()
        {
            var json=JsonSerializer.SerializeToElement(doc.Message("changed","test"));
            var node=json.GetProperty("nodes").EnumerateArray().Single(n=>n.GetProperty("components").GetArrayLength()==3);
            return node.GetProperty("properties")[2].GetProperty("fields").EnumerateArray()
                .ToDictionary(p=>p.GetProperty("name").GetString()!);
        }
        Dictionary<string,string> ReadFields()=>FieldInfo().ToDictionary(p=>p.Key,p=>p.Value.GetProperty("value").GetString()!);
        var info=FieldInfo();
        Verify(info["Speed"].GetProperty("header").GetString()=="运动参数" &&
            info["Speed"].GetProperty("tooltip").GetString()=="每秒移动的距离" &&
            info["Speed"].GetProperty("range").GetProperty("min").GetDouble()==-2.5 &&
            info["count"].GetProperty("range").GetProperty("max").GetInt32()==10 &&
            info["count"].GetProperty("tooltip").GetString()=="重复次数", "combined Chinese inspector attributes and named range bounds");
        Verify(info["Offset.X"].GetProperty("header").GetString()=="位置与显示" &&
            !info["Offset.Y"].TryGetProperty("header",out _) &&
            info["Offset.Z"].GetProperty("tooltip").GetString()=="局部偏移" &&
            info["Subject"].GetProperty("tooltip").GetString()=="要观察的对象",
            "single header and tooltips for vectors and references");
        var fields=ReadFields();
        Verify(fields["Speed"]=="-1.25" && fields["count"]=="9" && fields["text"]=="初始" &&
            fields["Visible"]=="True" && fields["tone"]=="Warm" && fields["Offset.Y"]=="-3",
            "Roslyn source literals without evaluating a throwing constructor");
        Verify(!new[]{"ReadOnly","Hidden","Transient","Shared","Constant","Secret"}.Any(fields.ContainsKey),
            "script field visibility");
        var defaults = ProjectSettings.Load(doc.ProjectRoot);
        (defaults with { ScriptingDefineSymbols="FEATURE_TUNING" }).Save(doc.ProjectRoot);
        doc.ReloadSettings();
        Verify(!fields.ContainsKey("Tuning") && ReadFields()["Tuning"]=="42","inspector observes project symbols without source edits");
        defaults.Save(doc.ProjectRoot);
        doc.ReloadSettings();
        Verify(!ReadFields().ContainsKey("Tuning"),"inspector removes disabled conditional fields");
        void Set(string name,string value) => Change("property",new {index=2,name,value});
        Set("Speed","300");
        Verify(ReadFields()["Speed"]=="3.5","float slider upper bound");
        doc.History(false);
        Verify(ReadFields()["Speed"]=="-1.25","undo range edit restores literal default");
        doc.History(true);
        Set("count","-123");
        foreach (var invalid in new[] { "NaN", "Infinity", "-Infinity", "1e100" })
        {
            try { Set("Speed",invalid); throw new Exception("invalid slider value accepted"); }
            catch (InvalidDataException) { }
        }
        Verify(ReadFields()["Speed"]=="3.5" && ReadFields()["count"]=="-2",
            "integer range clamp and rejection of non-finite values without partial writes");
        doc.History(false);
        Verify(ReadFields()["count"]=="9","invalid edits do not push undo history");
        Set("Offset.Y","5"); Set("Speed","0.25"); Set("text","你好"); Set("tone","Cold");
        Set("count","5"); Set("Visible","False");
        Verify(ReadFields()["Visible"]=="False","script boolean");
        doc.History(false);
        Verify(ReadFields()["Visible"]=="True","undo restores script literal");
        doc.History(true);
        doc.Save(doc.FilePath,true);
        doc.Open(doc.FilePath);
        var saved=doc.Scene.Objects.SelectMany(o=>o.Components).OfType<ScriptComponent>().Single().Fields;
        Verify(saved["Speed"]==ScriptLibrary.Serialize(.25f) && saved["text"]==ScriptLibrary.Serialize("你好")
            && saved["count"]=="5" && saved["tone"]=="2" && saved["Visible"]=="false" &&
            saved["Offset"]==ScriptLibrary.Serialize(new System.Numerics.Vector3(1.2f,5,4)), "persist script overrides");
        fields=ReadFields();
        Verify(fields["Offset.Y"]=="5" && fields["text"]=="你好" && fields["tone"]=="Cold","reopen field overrides");
        string Option(string type,int pick)
        {
            var json=JsonSerializer.SerializeToElement(doc.Message("changed","test"));
            return json.GetProperty("references").GetProperty("ref:"+type)[pick].GetString()!;
        }
        doc.Selected=editedObject;
        var subject=Option("GameObject",editedObject+1);
        var pivot=Option("Transform",1);
        var hit=Option("ColliderComponent",1);
        var view=Option("GameObject",1);
        Set("Subject",subject);
        Set("Pivot",pivot);
        Set("Hit",hit);
        Set("View",view);
        doc.Save(doc.FilePath,true);
        doc.Open(doc.FilePath);
        fields=ReadFields();
        Verify(fields["Pivot"]==pivot && fields["Hit"]==hit && fields["Subject"]==subject && fields["View"]==view,
            "object, transform, typed collider and camera choices across reload");
        doc.Selected=editedObject;
        Set("Hit","无");
        Verify(ReadFields()["Hit"].StartsWith("无"),"clear object field");
        doc.History(false);
        Verify(ReadFields()["Hit"]==hit,"undo clear object field");
        CheckAssetCreation(output);
        CheckResources(output,false);
        CheckDependencyEditing(output);
        return 0;
    }

    static void CheckAssetCreation(string output)
    {
        var d = new StudioDocument();
        var camera = new FlyCamera();
        d.CreateProject(Path.Combine(output,"ResourceCreation"));
        string assets = Path.Combine(d.ProjectRoot,"Assets");
        void Change(string op,object command) => d.Change(op,JsonSerializer.SerializeToElement(command),camera);
        string Create(string type,string directory,string name)
        {
            Change("createAsset",new {type,directory,name});
            var result = JsonSerializer.SerializeToElement(d.Message("changed","test"));
            string path = result.GetProperty("assetPath").GetString()!;
            if (!Path.Exists(path) || !File.Exists(path+".meta")) throw new InvalidDataException("Missing asset or metadata.");
            return path;
        }
        void Reject(string type,string directory,string name)
        {
            try { Change("createAsset",new {type,directory,name}); }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or InvalidOperationException) { return; }
            throw new InvalidDataException("Accepted invalid asset: " + name);
        }
        string sub = Create("folder",assets,"测试资源");
        string nested = Create("folder",sub,"组件");
        Reject("folder",assets,"测试资源");
        Reject("folder",d.ProjectRoot,"outside");
        Reject("folder",sub,"..");
        Reject("script",sub,"../Outside");
        Reject("script",sub,"CON");
        Reject("script",sub,"class");
        Reject("script",sub,"9Player");
        Reject("script",sub,"bad name");
        Reject("script",sub,"Start");
        Reject("scriptAttach",sub,"Update");
        Reject("prefab",sub,".hidden");
        d.Selected=d.Scene.Objects.IndexOf(d.MainCamera);
        Reject("prefab",sub,"Camera");
        var script = Create("script",nested,"SpinProbe");
        string content = File.ReadAllText(script), meta = File.ReadAllText(script+".meta");
        Reject("script",nested,"SpinProbe");
        Reject("script",assets,"SpinProbe");
        if (d.Dirty || d.CanUndo || File.ReadAllText(script)!=content || File.ReadAllText(script+".meta")!=meta)
            throw new InvalidDataException("Creating a file altered scene history or replaced another file.");
        Console.WriteLine("PASS nested folders, name validation, path boundaries and no-overwrite");
        Change("create",new {shape="cube"});
        int cube = d.Selected;
        var attached = Create("scriptAttach",nested,"旋转组件");
        if (Path.GetDirectoryName(script)!=nested || Path.GetDirectoryName(attached)!=nested)
            throw new InvalidDataException("Manual scripts must use the selected folder.");
        foreach (var file in new[] { script, attached })
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var expected = SyntaxFactory.ParseCompilationUnit(
                $$"""using CuiGuang; public class {{name}} : Behaviour { void Start() {} void Update() {} }""");
            if (!SyntaxFactory.AreEquivalent(expected, SyntaxFactory.ParseCompilationUnit(File.ReadAllText(file))))
                throw new InvalidDataException("New scripts must contain only empty Start and Update methods.");
        }
        var compiled = CuiGuang.Editor.GameCompiler.Compile([script,attached]);
        if (compiled.Assembly == null) throw new InvalidDataException(string.Join(" / ",compiled.Issues.Select(i=>i.Message)));
        if (d.Object.Get<ScriptComponent>()?.ClassName!="旋转组件") throw new InvalidDataException("Missing new script");
        d.History(false);
        if (!File.Exists(attached) || d.Object.Get<ScriptComponent>()!=null) throw new InvalidDataException("Undo must detach only.");
        d.History(true);
        if (d.Object.Get<ScriptComponent>()==null) throw new InvalidDataException("Redo must reattach.");
        Console.WriteLine("PASS C# component template compile and reversible attachment");
        Change("create",new {shape="sphere",parent=cube});
        d.Selected=cube;
        var prefab=Create("prefab",sub,"带子对象的方块");
        Reject("prefab",sub,"带子对象的方块");
        Change("instantiate",new {path=prefab});
        if (d.Object.Get<ScriptComponent>()?.ClassName!="旋转组件" || d.Scene.DescendantsOf(d.Object).Count()!=1 ||
            d.Object.PrefabId=="" || d.Selected==cube) throw new InvalidDataException("Prefab instance lost its hierarchy or script.");
        Console.WriteLine("PASS prefab subtree, script and asset reference roundtrip");
        int instance=d.Selected;
        if (d.Scene.Objects[cube].PrefabId!=d.Object.PrefabId) throw new InvalidDataException("Prefab link missing.");
        Change("addComponent",new {type="Rotate"});
        d.Scene.Objects[cube].Layer=6;
        Change("applyPrefab",new {confirmed=true});
        Change("refreshPrefab",new {id=cube});
        if(d.Object.Get<RotateComponent>()==null || d.Object.Layer!=6)
            throw new InvalidDataException("Prefab sync lost either template or local change.");
        d.History(false);
        d.Scene.Objects[cube].Position=new(3,4,5);
        Change("revertPrefab",new {id=cube});
        if(d.Object.Get<RotateComponent>()==null || d.Object.Layer!=0 || d.Object.Position!=new System.Numerics.Vector3(3,4,5))
            throw new InvalidDataException("Prefab change or placement lost.");
        d.History(false);
        if(d.Scene.Objects[cube].Get<RotateComponent>()!=null) throw new InvalidDataException("Prefab undo failed.");
        File.SetLastWriteTimeUtc(prefab,File.GetLastWriteTimeUtc(prefab).AddSeconds(5));
        try {Change("applyPrefab",new {confirmed=true});throw new Exception("External change overwritten.");}
        catch(IOException) {}
        Console.WriteLine("PASS prefab link, apply, sync with overrides, revert, undo, external conflict");
        int child=d.Scene.Objects.IndexOf(d.Scene.DescendantsOf(d.Scene.Objects[cube]).Single());
        int count=d.Scene.Objects.Count;
        int[] ids=[cube,child,instance];
        Change("enabled",new {ids,value=false});
        if(ids.Any(i=>d.Scene.Objects[i].Enabled)) throw new InvalidDataException("Batch toggle failed.");
        d.History(false);
        if(ids.Any(i=>!d.Scene.Objects[i].Enabled)) throw new InvalidDataException("Batch undo failed.");
        Change("duplicate",new {ids});
        if(d.Scene.Objects.Count!=count+4) throw new InvalidDataException("Duplicate descendants twice.");
        d.History(false);
        Change("delete",new {ids});
        if(d.Scene.Objects.Count!=count-4) throw new InvalidDataException("Batch deletion failed.");
        d.History(false);
        var history=new FrameHistory();
        for(int n=0;n<130;n++)
        {
            history.Command("undo",1.25);
            history.Command("select",.25);
            history.Add(n*.016,n*.016+.003,n*.016+.014,n,1,new(1,2,3,4,5),new(256,n,1,200,3),n==10 ? null : 1024L*n);
        }
        var stats=JsonSerializer.SerializeToElement(history.Report());
        if(stats.GetProperty("samples").GetArrayLength()!=120 || Math.Abs(stats.GetProperty("p95").GetDouble()-16)>.00001)
            throw new InvalidDataException("Profiler ring failed.");
        Console.WriteLine("PASS batch toggle, undo, duplicate, delete, rolling CPU profile");
        var frames=stats.GetProperty("timeline");
        var extra=frames[119].GetProperty("extra");
        if (extra.GetProperty("command").GetString()!="undo" || extra.GetProperty("commands").GetDouble()!=1.5 ||
            Math.Abs(extra.GetProperty("untracked").GetDouble()-.5)>.001)
            throw new InvalidDataException("Command and idle timings must not overlap.");
        if(frames[0].GetProperty("stepBytes").ValueKind!=JsonValueKind.Null ||
            frames[119].GetProperty("stepBytes").GetInt64()!=129*1024)
            throw new InvalidDataException("Simulated frame allocation counter lost its sample.");
        Console.WriteLine("PASS per-frame allocations follow ring wrap and distinguish missing data");
        if(frames[0].GetProperty("renderStats").GetProperty("TransformUpdates").GetInt32()!=10 ||
            frames[119].GetProperty("renderStats").GetProperty("TransformUpdates").GetInt32()!=129 ||
            frames[119].GetProperty("renderStats").GetProperty("DrawCalls").GetInt32()!=3)
            throw new InvalidDataException("Render ECS counters do not match the selected frames.");
        Console.WriteLine("PASS render ECS counters stay with their frames in the profiler history");
        if(frames.GetArrayLength()!=120 || frames[0].GetProperty("id").GetInt32()!=10 || frames[119].GetProperty("id").GetInt32()!=129 ||
            frames[119].GetProperty("step").GetProperty("animation").GetDouble()!=4 || frames[0].GetProperty("gpu").ValueKind!=JsonValueKind.Null ||
            Math.Abs(frames[119].GetProperty("submit").GetDouble()-10)>.0001)throw new InvalidDataException("帧分析编号或分段时间不正确。");
        var play=d.Scene.Clone();
        var initial=play.Objects.ToArray();
        initial[cube].Position=new(6,2,4);
        initial[cube].Rotation=new(0,25,0);
        initial[instance].Scale=new(2);
        play.Objects.Reverse();
        if(!d.KeepTransforms(play,initial,[cube,instance],true) || d.Object.Position!=initial[cube].Position ||
            d.Object.Rotation==initial[cube].Rotation || d.Scene.Objects[instance].Scale==initial[instance].Scale)
            throw new InvalidDataException("Incorrect position-only copy.");
        if(!d.KeepTransforms(play,initial,[cube,instance],false) || d.Object.Rotation!=initial[cube].Rotation ||
            d.Scene.Objects[instance].Scale!=initial[instance].Scale)
            throw new InvalidDataException("Incorrect transform copy.");
        d.History(false);
        if(d.Object.Rotation==initial[cube].Rotation) throw new InvalidDataException("Runtime copy undo failed.");
        play.Objects.Remove(initial[instance]);
        try {d.KeepTransforms(play,initial,[cube,instance],false);throw new Exception("Destroyed runtime object accepted.");}
        catch(InvalidOperationException){}
        if(d.Object.Rotation==initial[cube].Rotation) throw new InvalidDataException("Runtime copy was not atomic.");
        Console.WriteLine("PASS runtime position and transform capture, reordered objects, undo, stale object rejection");
        var definition=Path.Combine(sub,"Loadout.cs");
        File.WriteAllText(definition,"""
            using CuiGuang;
            namespace Game.Configs;
            [AssetMenu(MenuName="配置/角色",FileName="初始装备.asset",Order=-2)]
            public class Loadout:DataAsset {
                public Loadout()=>throw new System.Exception("do not instantiate");
                public int count=-2;
                [Serialize] private string title="铜剑";
                public int other=System.Environment.TickCount;
            }
            public class Equip : Behaviour { public Loadout item; }
            """);
        var config=AssetTemplates.Configs(d.ProjectRoot).Single();
        if(config.title!="配置/角色" || config.file!="初始装备" || config.type!="Game.Configs.Loadout") throw new InvalidDataException("Config menu");
        var command=new {type="config",name=config.file,config=config.type,directory=sub};
        Change("createAsset",command);
        var configPath=Path.Combine(sub,"初始装备.asset");
        if (JsonSerializer.SerializeToElement(d.Message("changed","test")).GetProperty("assetPath").GetString()!=configPath ||
            !File.Exists(configPath+".meta")) throw new InvalidDataException("Config must use the selected folder");
        using var json=JsonDocument.Parse(File.ReadAllBytes(configPath));
        var fields=json.RootElement.GetProperty("fields");
        if(json.RootElement.GetProperty("type").GetString()!=config.type || fields.GetProperty("count").GetInt32()!=-2 ||
            fields.GetProperty("title").GetString()!="铜剑" || fields.TryGetProperty("other",out _)) throw new InvalidDataException("Config data");
        try { Change("createAsset",command); throw new Exception("Replaced existing config"); } catch(IOException){}
        Change("create",new {shape="empty"});
        Change("attachScript",new {path=definition,className="Game.Configs.Equip"});
        const string configAddress="Assets/测试资源/初始装备.asset";
        Change("property",new {index=0,name="item",value=configAddress});
        if (d.Object.Get<ScriptComponent>()!.Fields["item"]!="@a:"+configAddress)
            throw new InvalidDataException("Config reference must retain the full asset path");
        Console.WriteLine("PASS AssetMenu in selected folder, full reference, namespace, literal defaults, no execution or overwrite");
        Change("create",new {shape="empty"});
        int view=d.Selected;
        Change("addComponent",new {type="Canvas"});
        foreach(int i in new[]{0,1}){
            Change("create",new {shape="empty",parent=view});
            Change("rename",new {name="登录/按钮!"});
            Change("addComponent",new {type="Button"});
        }
        d.Selected=view;
        string ui=Create("uiBindings",sub,"LoginView");
        if (ui!=Path.Combine(assets,"Auto","AutoScript","LoginView.cs") || File.Exists(Path.Combine(sub,"LoginView.cs")))
            throw new InvalidDataException("UI bindings must use Assets/Auto/AutoScript regardless of the selected folder.");
        var bound=d.Object.Get<ScriptComponent>()!;
        var buttons=bound.Fields.Where(p=>p.Key.Contains("_Button")).ToArray();
        if(buttons.Length!=2 || buttons.Select(b=>b.Value).Distinct().Count()!=2 || buttons.Any(b=>!b.Value.StartsWith("@c:")))
            throw new InvalidDataException("Duplicate UI names");
        var outputScript=CuiGuang.Editor.GameCompiler.Compile([ui]);
        if(outputScript.Assembly==null) throw new InvalidDataException(string.Join(",",outputScript.Issues.Select(i=>i.Message)));
        Reject("uiBindings",sub,"LoginView");
        d.History(false);
        if(d.Object.Get<ScriptComponent>()!=null || !File.Exists(ui)) throw new Exception("UI binding undo");
        d.History(true);
        if(d.Object.Get<ScriptComponent>()?.Fields.Count!=bound.Fields.Count) throw new Exception("UI binding redo");
        Console.WriteLine("PASS UI bindings, duplicate names, stable component IDs, compile, undo and redo");
    }
}

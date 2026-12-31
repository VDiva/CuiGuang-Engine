using CuiGuang.Core;
using CuiGuang.Editor;
using System.Numerics;
using FrameWork;

static void Check(bool ok,string message)
{
    if (!ok) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}

var temp = Path.GetFullPath(Path.Combine("work","migration-checks",Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(temp);
string fixture = Path.Combine(temp,"hierarchy.unity");
File.WriteAllText(fixture,"""
    %YAML 1.1
    %TAG !u! tag:unity3d.com,2011:
    --- !u!1 &10
    GameObject:
      m_Name: "\u73A9\u5BB6"
      m_Layer: 8
      m_TagString: Player
      m_IsActive: 1
    --- !u!4 &11
    Transform:
      m_GameObject: {fileID: 10}
      m_LocalPosition: {x: 0, y: 1, z: 2}
      m_Father: {fileID: 21}
    --- !u!33 &12
    MeshFilter:
      m_GameObject: {fileID: 10}
      m_Mesh: {fileID: 10202, guid: 0000000000000000e000000000000000, type: 0}
    --- !u!54 &13
    Rigidbody:
      m_GameObject: {fileID: 10}
      m_Mass: 3
      m_UseGravity: 0
    --- !u!65 &14
    BoxCollider:
      m_GameObject: {fileID: 10}
      m_Size: {x: 2, y: 3, z: 4}
      m_IsTrigger: 1
    --- !u!1 &20
    GameObject:
      m_Name: Parent
    --- !u!4 &21
    Transform:
      m_GameObject: {fileID: 20}
      m_LocalPosition: {x: 5, y: 0, z: 0}
      m_Father: {fileID: 0}
    """);
var sample = UnityImport.Read(fixture);
var node = sample.Scene.Clone().Objects.Single(x=>x.Name=="玩家");
Check(node.Parent?.Name=="Parent" && node.WorldPosition == new Vector3(5,1,-2) &&
    node.UnitySource is { Layer:8,Tag:"Player" }, "coordinate reflection, metadata and forward parent reference");
Check(node.Meshes.Count==1 && node.Get<ColliderComponent>() is {Trigger:true} &&
    node.Get<RigidBodyComponent>() is {Mass:3,Gravity:false}, "built-in mesh, collider, rigidbody");
var prefab=Path.Combine(temp,"parent.prefab");
File.Copy(fixture,prefab);
string instanceFile=Path.Combine(temp,"instances.unity");
string guid=Guid.NewGuid().ToString("N");
File.WriteAllText(prefab+".meta","guid: "+guid);
File.WriteAllText(instanceFile,$$"""
    --- !u!1001 &60
    PrefabInstance:
      m_Modification:
        m_TransformParent: {fileID: 0}
        m_Modifications:
        - target: {fileID: 10, guid: {{guid}}, type: 3}
          propertyPath: m_Name
          value: First
        - target: {fileID: 10, guid: {{guid}}, type: 3}
          propertyPath: m_IsActive
          value: 0
        - target: {fileID: 11, guid: {{guid}}, type: 3}
          propertyPath: m_LocalPosition.z
          value: 7
        - target: {fileID: 11, guid: {{guid}}, type: 3}
          propertyPath: m_LocalScale.y
          value: 2
        - target: {fileID: 11, guid: {{guid}}, type: 3}
          propertyPath: m_LocalRotation.y
          value: 0.70710678
        - target: {fileID: 11, guid: {{guid}}, type: 3}
          propertyPath: m_LocalRotation.w
          value: 0.70710678
      m_SourcePrefab: {fileID: 100100000, guid: {{guid}}, type: 3}
    --- !u!4 &72 stripped
    Transform:
      m_CorrespondingSourceObject: {fileID: 11, guid: {{guid}}, type: 3}
      m_PrefabInstance: {fileID: 60}
    --- !u!1 &80
    GameObject:
      m_Name: Extra
    --- !u!4 &81
    Transform:
      m_GameObject: {fileID: 80}
      m_Father: {fileID: 72}
    --- !u!1001 &70
    PrefabInstance:
      m_SourcePrefab: {fileID: 100100000, guid: {{guid}}, type: 3}
    """);
var instances=UnityImport.Read(instanceFile,UnityImport.Index(temp));
string saved=Path.Combine(temp,"instances.cgs");
SceneFile.Save(instances.Scene,saved);
var loaded=SceneFile.Load(saved);
var first=loaded.Objects.Single(o=>o.Name=="First");
Check(instances.Notes.Count==0 && !first.Enabled && first.Position.Z==-7 && first.Scale.Y==2 &&
    Math.Abs(first.Rotation.Y+90)<.001 && first.UnitySource?.TransformId==11 &&
    loaded.Objects.Single(o=>o.Name=="Extra").Parent==first,"prefab instance overrides and stripped transform reference");
Check(loaded.Objects.Single(o=>o.Name=="玩家").Position.Z==-2,"second prefab instance retains original values");
File.WriteAllText(fixture,File.ReadAllText(fixture).Replace("m_Father: {fileID: 0}","m_Father: {fileID: 11}"));
try { UnityImport.Read(fixture); throw new Exception("cycle accepted"); }
catch(InvalidDataException) { Console.WriteLine("PASS cyclic hierarchy rejected"); }

MediaChecks.Run(temp);
RectChecks.Run(temp);
LabelChecks.Run(temp);
WidgetChecks.Run(temp);
if (args.Length == 0) return;
string dest = args.Length > 1 ? Path.GetFullPath(args[1]) : Path.Combine(temp,"FrameWork");
var report = UnityProject.ConvertProject(args[0],dest);
Check(report.Errors.Length==0, string.Join("\n", report.Errors.Prepend("framework conversion")));
var db = ProjectDatabase.Open(dest);
var convertedScripts=report.Converted.Where(x=>x.Target.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)).ToArray();
var hasBusinessSources=File.Exists(Path.Combine(args[0],"Assets","FrameWork","Scripts","GameEntry.cs"));
if(hasBusinessSources)
{
    Check(convertedScripts.Count(x=>x.Target.Contains("/PrefabScript/UiRoot/UiRoot",StringComparison.Ordinal))==6,
        "verified six UiRoot partial source files");
    foreach (string name in new[]{"GameEntry.cs","Test/Test.cs"})
    {
        var port=convertedScripts.Single(x=>x.Target.EndsWith("/"+name,StringComparison.Ordinal));
        var source=File.ReadAllText(Path.Combine(dest,port.Target));
        Check(source.Contains("async Task ") && !source.Contains("UniTask"),"migrated async source " + name);
    }
}
if(db.Items.FirstOrDefault(item=>item.Name=="TestVideo.cgs") is {} videoScene)
    WidgetChecks.RealScene(SceneFile.Load(videoScene.Path));
Check(db.LastScene()?.Name=="Boot.cgs" && db.Items.Count(x=>x.Extension==".cgs")>=3, "boot scene selected");
foreach (var entry in report.Converted.Where(e=>e.Guid.Length==32))
    Check(db.Find(entry.Guid)?.Path==Path.GetFullPath(entry.Target,dest),"GUID " + entry.Source);
var pref=db.Items.Single(x=>x.Name=="UiRoot.prefab");
var tree=PrefabAsset.Load(pref);
Check(tree.Tree.Objects.Count>=7 && tree.Tree.ChildrenOf(tree.Root).Any(n=>n.Name=="Camera"),"UiRoot prefab");
var checkSource=Path.Combine(temp,"Probe.cs");
File.WriteAllText(checkSource,"""
    using Xlsx;
    public sealed class QueryProbe : IGamePlugin {
        bool done;
        public void OnLoad(Scene s) {}
        public void OnUnload() {}
        public void OnFrame(float dt) {
            if(done || !FrameWork.FrameworkLauncher.HotUpdateStarted) return;
            done=true;
            var asset=FrameWork.Tool.LoadXlsxAsset<XlsxAsset_Test>("XlsxAsset_Test");
            if(Xlsx_Test_Query.XlsxDataAsOneKey.ByKeyGetValue("Test").Key=="Test" && Xlsx_Test_Query.data.Count>0 &&
                ReferenceEquals(asset.Rows,Xlsx_Test_Query.data))
                Debug.Log("QueryProbe.OK");
        }
    }
    """);
var built=GameCompiler.Compile(Directory.GetFiles(db.AssetRoot,"*.cs",SearchOption.AllDirectories).Append(checkSource).ToArray());
if(built.Assembly==null) throw new Exception(string.Join("\n",built.Issues.Select(x=>x.Message)));
Console.WriteLine("PASS generated C# + mixed project compilation");
string exported=Path.Combine(temp,"player");
FrameworkLauncher.ExportAssets(db.Root,exported);
foreach(string root in new[]{ db.Root,exported })
{
    var log=new List<string>();
    CuiGuang.Debug.Sink=log.Add;
    var scene=SceneFile.Load(db.LastScene()!.Path);
    using var library=new ScriptLibrary(built.Assembly);
    using var session=new PlaySession(scene);
    session.Start(library,root);
    for (int i=0; i<600 && !log.Contains("QueryProbe.OK"); i++)
    {
        session.Step(1f/60);
        Thread.Sleep(3);
    }
    if (!log.Contains("QueryProbe.OK")) throw new Exception(string.Join("\n",log));
    if(hasBusinessSources)
    {
        var ui=UiManager.Root!;
        Check(ui.GetType().GetField("CameraCamera")?.GetValue(ui) is UnityEngine.Camera &&
              ui.GetType().GetField("RectTransformCamera")?.GetValue(ui) is UnityEngine.RectTransform &&
              ui.GetType().GetField("AddScriptsCamera")?.GetValue(ui) is UnityEngine.MonoBehaviour,
            "UiRoot.Awake resolves camera, transform, script and shared typed table rows");
    }
    Check(UiManager.GetCamera()!=null && FrameworkLauncher.HotUpdateStarted,"boot, config, UI camera and generated Test key " + (root==exported ? "staged" : "project"));
    CuiGuang.Debug.Sink=null;
}
Check(!FrameworkLauncher.IsRunning && !ABMrg.IsInitialized,"shutdown and references");
{
    var log=new List<string>();
    CuiGuang.Debug.Sink=log.Add;
    using var library=new ScriptLibrary(built.Assembly);
    using var session=new PlaySession(SceneFile.Load(db.Items.First(a=>a.Name=="Test.cgs").Path));
    session.Start(library,db.Root);
    for(int i=0;i<300 && !log.Contains("Test"); i++) {session.Step(1f/60); Thread.Sleep(3);}
    Check(log.Contains("Test"),"ported Unity Test scene query via key enum");
    CuiGuang.Debug.Sink=null;
}
var release = Path.Combine(temp,"content.cgpack");
var versionA = Path.Combine(temp,"A");
var versionB = Path.Combine(temp,"B");
var rebuilt = Path.Combine(temp,"rebuilt");
ContentRelease.Build(dest,null,release);
ContentRelease.Rebuild(null,release,versionA);
ContentRelease.Rebuild(null,release,versionB);
File.Delete(Path.Combine(versionB,"Assets","FrameWork","Asset","Ui","UiRoot.prefab"));
File.WriteAllText(Path.Combine(versionB,"Assets","FrameWork","Asset","extra.txt"),"Sample");
File.WriteAllText(Path.Combine(versionB,Config.AssetPath),"{}");
var patch = Path.Combine(temp,"update.cgpack");
var delta=ContentRelease.Build(versionB,versionA,patch);
Check(delta.Changed.Length==2 && delta.Removed.Length==1,"incremental add, replacement and removal");
var versionC=ContentRelease.Rebuild(versionA,patch,rebuilt);
Check(versionC.Files.SequenceEqual(ContentRelease.Capture(versionB).Files),"rebuild and validate version");
try { ContentRelease.Rebuild(versionB,patch,Path.Combine(temp,"wrong")); throw new Exception("accepted wrong baseline"); }
catch(InvalidDataException) { Console.WriteLine("PASS mismatched baseline rejected"); }
try { UnityProject.ConvertProject(args[0],dest);throw new Exception("overwrote project"); }
catch(IOException) { Console.WriteLine("PASS existing destination protected"); }

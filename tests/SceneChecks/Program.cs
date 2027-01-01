using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Editor;
using CuiGuang.Networking;
using CuiGuang.Runtime;
using System.Numerics;
using SM = CuiGuang.Core.SceneManager;
using Mode = CuiGuang.Core.LoadSceneMode;

static void Check(bool ok,string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine("PASS " + label);
}

static bool Rejected(Action action)
{
    try { action(); return false; }
    catch (Exception error) when (error is InvalidDataException or FileNotFoundException) { return true; }
}

static void CheckGltfLighting(DirectoryInfo temp)
{
    // One real triangle. A black base colour makes any albedo-dependent glow incorrect.
    string path = Path.Combine(temp.FullName,"lighting.gltf");
    using (var writer = new BinaryWriter(File.Create(Path.ChangeExtension(path,".bin"))))
        foreach (float x in new float[] {
            0,0,0, 1,0,0, 0,1,0,
            0,0, 1,0, 0,1,
            .25f,.25f, .75f,.25f, .5f,.75f })
            writer.Write(x);
    File.WriteAllText(path, """
        {
          "asset":{"version":"2.0"},
          "extensionsUsed":["KHR_materials_emissive_strength"],
          "buffers":[{"uri":"lighting.bin","byteLength":84}],
          "bufferViews":[{"buffer":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":24},
                         {"buffer":0,"byteOffset":60,"byteLength":24}],
          "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3","min":[0,0,0],"max":[1,1,0]},
                       {"bufferView":1,"componentType":5126,"count":3,"type":"VEC2"},
                       {"bufferView":2,"componentType":5126,"count":3,"type":"VEC2"}],
          "images":[{"uri":"data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAEElEQVR4AQEFAPr/AID/QP8GgQK/vfGHuwAAAABJRU5ErkJggg=="}],
          "textures":[{"source":0}],
          "materials":[{
            "pbrMetallicRoughness":{"baseColorFactor":[0,0,0,1],"baseColorTexture":{"index":0},
                                    "metallicRoughnessTexture":{"index":0}},
            "occlusionTexture":{"index":0,"texCoord":1},
            "emissiveTexture":{"index":0,"texCoord":1},"emissiveFactor":[0.125,0.25,0.5],
            "extensions":{"KHR_materials_emissive_strength":{"emissiveStrength":6}}
          }],
          "meshes":[{"primitives":[{"attributes":{"POSITION":0,"TEXCOORD_0":1,"TEXCOORD_1":2},"material":0}]}],
          "nodes":[{"mesh":0}],"scenes":[{"nodes":[0]}],"scene":0
        }
        """);
    // On Windows exercise the default decoder. Other platforms supply the PNG's single BGRA pixel.
    ModelLoader.DecodeImage? decode = OperatingSystem.IsWindows() ? null : _ => (new byte[] {64,255,128,255},1,1);
    var imported = ModelLoader.Load(path,out var report,decode);
    var mesh = imported.Meshes.Single();
    var slot = imported.MaterialSlots[0];
    Check(report.Triangles==1 && report.MissingImages==0 &&
        mesh.Vertices[1].UV==new Vector2(1,0) &&
        slot.SecondaryUV is { Length:3 } uv && uv[1]==new Vector2(.75f,.25f) &&
        slot.UseSecondaryUV==(MaterialSlot.SecondaryMaps.Occlusion | MaterialSlot.SecondaryMaps.Emissive),
        "glTF keeps albedo and metallic-roughness on UV0, occlusion and emission on UV1");
    // sRGB (128,255,64) -> linear (55,255,13) times normalized tint (.25,.5,1).
    Check(slot.Emission==3 && slot.EmissionMap is { Width:1, Height:1, Bgra:[13,128,14,255] },
        "glTF emissive texture preserves linear RGB and KHR strength independently of black albedo");
}

static void CheckBakedChannels()
{
    var scene=World.Create(true);
    var sun=World.FindPrimaryLight(scene)!;
    sun.Rotation=new(0,180,0);
    var env=sun.Add(new EnvironmentComponent { SunRadiance=Vector3.Zero });
    var panel=new GameObject("Panel") { Tint=new(0,0,0,1) };
    Vertex V(float x,float y) => new(new(x,y,0),Vector3.UnitZ,Vector4.One,new(.25f+x*.02f,.5f+y*.02f));
    var mesh=new Mesh([V(-2,-2),V(2,-2),V(0,2)],[0,1,2],new Material("Panel"));
    panel.Meshes.Add(mesh);
    scene.AddObject(panel);
    var slot=panel.MaterialSlots[0]=new MaterialSlot
    {
        SecondaryUV=mesh.Vertices.Select(v=>v.UV+new Vector2(.5f,0)).ToArray(),
        EmissionMap=new("Glow",2,1,[0,0,255,255, 255,64,0,255]), Emission=3,
        UseSecondaryUV=MaterialSlot.SecondaryMaps.Emissive
    };
    var anchor=new GameObject("Probe") { Position=Vector3.UnitZ };
    var probe=anchor.Add(new ReflectionProbeComponent());
    scene.AddObject(anchor);
    Vector3 Sample()
    {
        LightBaker.Bake(scene,new(BakeQuality.Preview,ProbeGrid:0));
        var hdr=probe.Capture!.Reflection;
        // Sample the -Z direction, near the centre of the triangle.
        int i=4*(hdr.Width/4+hdr.Width*(hdr.Height/2));
        var data=hdr.Bgra;
        return new Vector3(data[i+2],data[i+1],data[i]) * MathF.ScaleB(1,data[i+3]-136);
    }
    var glow=Sample();
    slot.UseSecondaryUV=0;
    var fallback=Sample();
    Check(glow.Z>2.9f && glow.X<.05f && Math.Abs(glow.Y-.75f)<.04f && fallback.X>2.9f && fallback.Z<.05f,
        "baker samples independent linear HDR emission using the selected UV even on a black surface");
    panel.Tint=Vector4.One;
    slot.EmissionMap=null;
    slot.Emission=0;
    slot.Metallic=1;
    slot.Orm=new("ORM",2,1,[0,255,0,255, 255,64,255,255]);
    slot.UseSecondaryUV=MaterialSlot.SecondaryMaps.Occlusion;
    var diffuse=Sample();
    slot.UseSecondaryUV|=MaterialSlot.SecondaryMaps.MetallicRoughness;
    Check(diffuse.X>.14f && Sample().X<.01f,"baker samples occlusion independently of metallic and roughness");
    env.SunRadiance=new Vector3(4);
    slot.Roughness=1;
    slot.Orm=new("Metal",2,1,[255,255,255,255, 255,128,255,255]);
    slot.UseSecondaryUV=0;
    var rough=Sample();
    slot.UseSecondaryUV=MaterialSlot.SecondaryMaps.MetallicRoughness;
    Check(Sample().X>rough.X+.5f,"reflection capture follows the selected roughness channel");
    slot.Orm=null;
    slot.Metallic=0;
    slot.Normal=new("Normal",2,1,[255,128,128,255, 128,128,255,255]);
    slot.UseSecondaryUV=0;
    var flat=Sample();
    slot.UseSecondaryUV=MaterialSlot.SecondaryMaps.Normal;
    Check(flat.X>Sample().X+.5f,"baker uses the normal map's UV chart for tangent-space lighting");
}

static void CheckPersistentRig()
{
    var scene = World.CreateEditorScene(true);
    scene.Name = "Persistent";
    using var play = new PlaySession(scene);
    play.Start();
    var persistent = SM.GetPersistentScene();
    Check(persistent.isLoaded && persistent.rootCount == 0 && SM.GetSceneByName(scene.Name) == SM.GetActiveScene() &&
        !SM.GetActiveScene().isPersistent, "empty persistent scene does not shadow a level with the same name");

    var camera = World.FindMainCamera(scene)!;
    var sun = World.FindPrimaryLight(scene)!;
    camera.Get<CameraComponent>()!.Depth = 100;
    var rig = new GameObject("Rig") { Persistent = true };
    scene.AddObject(rig);
    Check(scene.Reparent(camera,rig) && scene.Reparent(sun,rig) && persistent.GetRootGameObjects().SequenceEqual([rig]) &&
        World.FindMainCamera(scene) == camera && World.FindPrimaryLight(scene) == sun, "persistent rig supplies a fallback camera and light");
    Check(Rejected(() => SceneFile.WriteText(scene,Stream.Null)) && Rejected(() => SceneFile.Write(scene,Stream.Null)),
        "saving cannot leave a level without a camera when the only rig is persistent");
    var localCamera = new GameObject("Level camera") { Components = { new CameraComponent() } };
    var localSun = new GameObject("Level sun") { Components = { new LightComponent() } };
    scene.AddObject(localCamera);
    scene.AddObject(localSun);
    var snapshot = new RenderSnapshot();
    snapshot.Capture(scene);
    Check(World.FindMainCamera(scene) == localCamera && World.FindPrimaryLight(scene) == localSun &&
        World.FindMainCamera(snapshot.Scene)?.Name == localCamera.Name && World.FindPrimaryLight(snapshot.Scene)?.Name == localSun.Name,
        "active camera and light take priority over the persistent rig in live and captured frames");
}

static void CheckPlayerExport(DirectoryInfo temp)
{
    string template = temp.CreateSubdirectory("Player").FullName;
    string player = Path.Combine(template, "CuiGuang.Player.exe");
    string native = NativeEngine.Library + ".dll";
    File.WriteAllText(player, "template");
    File.WriteAllText(Path.Combine(template, native), "native");
    string Export() => GameBuilder.WriteGame(Path.Combine(temp.FullName,"Build"), World.Create(false), player, null, null);
    string legacy = Export();
    Check(File.ReadAllText(Path.Combine(legacy,native)) == "native" && !Directory.Exists(Path.Combine(legacy,"libvlc")),
        "legacy player template without LibVLC");

    string vlc = Path.Combine(template, "libvlc", "win-x64");
    Directory.CreateDirectory(Path.Combine(vlc,"plugins","codec"));
    string[] required = ["libvlc.dll", "libvlccore.dll", "LGPL-2.1.txt", "plugins/codec/test.dll"];
    foreach (var file in required) File.WriteAllText(Path.Combine(vlc,file), file);
    File.WriteAllText(Path.Combine(vlc,"extra.dll"), "ignore");
    File.WriteAllText(Path.Combine(vlc,"plugins","plugins.dat"), "ignore");
    string exported = Path.Combine(Export(), "libvlc", "win-x64");
    Check(Directory.GetFiles(exported,"*",SearchOption.AllDirectories).Length == required.Length &&
        required.All(file => File.ReadAllText(Path.Combine(exported,file)) == file),
        "LibVLC exports libraries, plugin subdirectories and license only");
    File.Delete(Path.Combine(vlc,"LGPL-2.1.txt"));
    Check(Rejected(() => Export()), "incomplete LibVLC template blocks export");
}

var temp = Directory.CreateTempSubdirectory("cg-scenes-");
var root = temp.FullName;
var assets = temp.CreateSubdirectory("Assets");
var levels = assets.CreateSubdirectory("Levels");
List<string> log = [];
CuiGuang.Debug.Sink = log.Add;
try
{
    CheckGltfLighting(temp);
    CheckBakedChannels();
    BounceChecks.Run(args.Contains("--bake-timeout"));
    CheckPlayerExport(temp);
    CheckPersistentRig();
    string script = Path.Combine(assets.FullName,"Level.cs");
    File.WriteAllText(script, """
        using CuiGuang;
        public class Level : Behaviour
        {
            string name => gameObject.Name;
            int ticks;
            void Awake()
            {
                Debug.Log("awake-" + name);
                if (name == "Keep")
                {
                    gameObject.Persistent = true;
                    SceneManager.sceneLoaded += Loaded;
                }
            }
            void Loaded(SceneHandle scene, LoadSceneMode mode) => Debug.Log("loaded-" + scene.name);
            void OnEnable() => Debug.Log("enable-" + name);
            void Start() => Debug.Log("start-" + name);
            void Update() { if (name == "Keep") Debug.Log("tick-" + (++ticks)); }
            void OnDisable() => Debug.Log("disable-" + name);
            void OnDestroy() => Debug.Log("destroy-" + name);
        }
        """);
    var compiled = GameCompiler.Compile([script]);
    if (compiled.Assembly == null) throw new Exception(string.Join("\n",compiled.Issues.Select(e=>e.Message)));
    using var library = new ScriptLibrary(compiled.Assembly!);
    string Make(string name, float camera)
    {
        var scene = World.Create(false);
        scene.Name = name;
        scene.Objects[0].Position = new(camera,0,4);
        var node = new GameObject(name);
        node.Add(new ScriptComponent { ClassName = "Level" });
        scene.Objects.Add(node);
        if (name == "A")
        {
            var keeper = new GameObject("Keep");
            keeper.Add(new ScriptComponent { ClassName = "Level" });
            scene.Objects.Add(keeper);
            var child = new GameObject("Child");
            scene.Objects.Add(child);
            scene.Reparent(child,keeper);
        }
        if (name == "B")
        {
            File.WriteAllBytes(Path.Combine(assets.FullName,"audio.wav"), [0,1]);
            node.Add(new AudioSourceComponent { File="Assets/audio.wav" });
        }
        if (name == "C") node.Add(new PickupComponent { Points=3 });
        string file = Path.Combine(levels.FullName,name + ".cgs");
        SceneFile.Save(scene,file);
        return file;
    }
    string launch = Make("A",1);
    Make("B",2);
    Make("C",3);
    var editor = assets.CreateSubdirectory("Editor");
    File.WriteAllBytes(Path.Combine(editor.FullName,"Ignore.cgs"),[1]);
    var resources = assets.CreateSubdirectory("Resources").FullName;
    File.WriteAllText(Path.Combine(resources,"data.asset"),"{\"type\":\"Game.Ability\",\"fields\":{\"power\":2}}");
    File.WriteAllText(Path.Combine(resources,"raw.asset"),"%YAML 1.1");
    File.WriteAllText(Path.Combine(resources,"other.asset"),"{\"type\":42,\"fields\":[]}");
    var current = SceneFile.Load(launch);
    Check(ProjectSettings.Load(root) == new ProjectSettings() && ProjectSettings.Load(null) == new ProjectSettings() &&
        !Directory.Exists(Path.Combine(root,"ProjectSettings")) && ProjectSettings.ResolveScene(null,"",current) == current,
        "legacy projects and loose scenes use defaults without writing files");
    Check(ProjectSettings.Scenes(root).SequenceEqual(["Assets/Levels/A.cgs","Assets/Levels/B.cgs","Assets/Levels/C.cgs"]),
        "start scene choices match the runtime catalog");
    string playerSettings = Path.Combine(temp.CreateSubdirectory("ProjectSettings").FullName, "Player.json");
    File.WriteAllText(playerSettings, """{"Width":1280}""");
    Check(ProjectSettings.Load(root) is { ApplicationIdentifier:"", BuildNumber:1, DefaultIcon:"",
            RunInBackground:true, AllowFullscreenSwitch:true, ForceSingleInstance:false, UsePlayerLog:true,
            DevelopmentBuild:false, AllowUnsafeCode:false, ScriptingDefineSymbols:"" },
        "legacy settings retain window, logging and script defaults");
    Check(ProjectSettings.Load(root).RenderPipeline is { Preset: RenderPipelinePreset.BuiltIn,
        Path: RenderPath.Forward, WaterReflections: true,
        Weather: true, PostProcessing: true, LightTiles: true }, "legacy settings preserve the full forward pipeline");
    File.WriteAllText(playerSettings, """{"RenderPipeline":{"Path":"Deferred"}}""");
    Check(ProjectSettings.Load(root).RenderPipeline == new RenderPipelineAsset { Path=RenderPath.Deferred },
        "a partial pipeline uses defaults for omitted features");
    foreach (var preset in Enum.GetValues<RenderPipelinePreset>())
    {
        File.WriteAllText(playerSettings, $$"""{"RenderPipeline":{"Preset":"{{preset}}"} }""");
        var asset = ProjectSettings.Load(root).RenderPipeline;
        Check(asset == RenderPipelineAsset.ForPreset(preset) && asset.Preset == preset,
            $"preset {preset} applies defaults when individual settings are missing");
        var custom = asset with { Path = asset.Path == RenderPath.Forward ? RenderPath.Deferred : RenderPath.Forward,
            WaterReflections = !asset.WaterReflections, PostProcessing = false, LightTiles = false };
        new ProjectSettings { RenderPipeline = custom }.Save(root);
        Check(ProjectSettings.Load(root).RenderPipeline == custom, $"preset {preset} preserves explicit overrides");
    }
    foreach (string json in new[] { "null", """{"Path":-1}""", """{"Path":"Unknown"}""",
        """{"Preset":"Unknown"}""", """{"Preset":999}""" })
    {
        File.WriteAllText(playerSettings, """{"RenderPipeline":""" + json + "}");
        Check(Rejected(() => ProjectSettings.Load(root)), "reject invalid pipeline " + json);
    }
    foreach (string json in new[] { "null", """{"Names":{"32":"X"}}""", """{"Names":{"2":null}}""",
        """{"DisabledCollisions":null}""", """{"DisabledCollisions":[{"First":1}]}""",
        """{"DisabledCollisions":[{"First":-1,"Second":31}]}""",
        """{"DisabledCollisions":[{"First":1,"Second":2},{"First":2,"Second":1}]}""" })
    {
        File.WriteAllText(playerSettings, """{"PhysicsLayers":""" + json + "}");
        Check(Rejected(() => ProjectSettings.Load(root)), "reject invalid layer settings " + json);
    }
    var settings = new ProjectSettings
    {
        ProductName="场景测试", CompanyName="淬光", Version="2.0-beta", StartScene="Assets/Levels/B.cgs",
        ApplicationIdentifier="com.game.test", BuildNumber=21, AllowFullscreenSwitch=false, ForceSingleInstance=true,
        UsePlayerLog=false, RunInBackground=false, ScriptingDefineSymbols="DEMO;TEST2",
        Width=1280, Height=720, Fullscreen=true, Resizable=false, FrameRate=30, Shadows=false, RenderHeight=720,
        PhysicsLayers = new() { Names = { [31]="道具" }, DisabledCollisions = [new(0,31)] },
        RenderPipeline = new() { Path=RenderPath.Deferred, WaterReflections=false, Weather=false,
            PostProcessing=false, LightTiles=false }
    };
    settings.Save(root);
    foreach (var broken in new[] { settings with { ApplicationIdentifier="demo" }, settings with { ApplicationIdentifier="com.0test" },
        settings with { ApplicationIdentifier="com..game" }, settings with { BuildNumber=0 }, settings with { BuildNumber=2100000001 },
        settings with { DefaultIcon="../app.ico" }, settings with { DefaultIcon="Assets/../icon.png" },
        settings with { DefaultIcon="Assets/Editor/private.png" }, settings with { DefaultIcon="Assets/missing.png" },
        settings with { DefaultIcon="Assets/Level.cs" }, settings with { ScriptingDefineSymbols="DEMO;not valid" } })
        Check(Rejected(()=>broken.Save(root)) && ProjectSettings.Load(root)==settings,
            "invalid build settings cannot overwrite the project");
    Check(ProjectSettings.Load(root) == settings && ProjectSettings.ResolveScene(root,settings.StartScene,current).Name == "B" &&
        current.Name == "A","settings round-trip and independent startup scene selection");
    Check(Rejected(() => (settings with { Width=0 }).Save(root)) &&
        Rejected(() => (settings with { FrameRate=15 }).Save(root)) &&
        Rejected(() => (settings with { RenderPipeline=new() { Path=(RenderPath)42 } }).Save(root)) &&
        Rejected(() => (settings with { PhysicsLayers=new() { DisabledCollisions=[new(1,32)] } }).Save(root)) &&
        Rejected(() => (settings with { StartScene="Assets/Editor/Ignore.cgs" }).Save(root)) &&
        Rejected(() => ProjectSettings.ResolveScene(root,launch,current)) &&
        Rejected(() => ProjectSettings.ResolveScene(root,"Assets/Levels/../Levels/A.cgs",current)) &&
        ProjectSettings.Load(root) == settings,"invalid settings and non-catalog scenes leave saved defaults intact");
    string second = Path.Combine(root,settings.StartScene);
    File.Move(second,second+".moved");
    Check(ProjectSettings.Load(root) == settings && Rejected(() => settings.Save(root)) &&
        Rejected(() => ProjectSettings.ResolveScene(root,settings.StartScene,current)),
        "a moved startup scene can be corrected without silently changing the build");
    File.Move(second+".moved",second);
    string target = GameBuilder.WriteGame(Path.Combine(root,"Build"),current,Environment.ProcessPath!,compiled.Assembly,root);
    if (OperatingSystem.IsWindows())
    {
        var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(Path.Combine(target,"Game.exe"));
        Check(info.ProductName==settings.ProductName && info.CompanyName==settings.CompanyName &&
            info.ProductVersion==settings.Version, "Windows product name, company and human-readable version");
    }
    var packed = Path.Combine(target,"Game_Data","resources.cgdata");
    var originalPack = File.ReadAllBytes(packed);
    Check(!Directory.Exists(Path.Combine(target,"Assets")) && !Directory.Exists(Path.Combine(target,"ProjectSettings")) &&
        !new[]{"Game.cgs","Game.scene","Scripts.dll"}.Any(f=>File.Exists(Path.Combine(target,f))) &&
        originalPack.AsSpan().IndexOf("Assets/Levels/A.cgs"u8) < 0 && originalPack.AsSpan().IndexOf(compiled.Assembly!) < 0,
        "release hides asset tree, settings, script bytes and entry names");
    var damaged = originalPack.ToArray();
    damaged[12] ^= 1;
    File.WriteAllBytes(packed,damaged);
    Check(Rejected(()=>GameFiles.Mount(target)), "altered archive directory rejected");
    File.WriteAllBytes(packed,originalPack);
    using var mount = GameFiles.Mount(target);
    Check(ProjectSettings.Load(target) == settings with { StartScene="" } && ProjectSettings.Load(root) == settings &&
        GameFiles.ReadAllText(Path.Combine(target,"Game.scene")) == "Assets/Levels/A.cgs",
        "player receives window and graphics settings while the selected snapshot overrides the project default");
    Check(GameFiles.Exists(Path.Combine(target,"Assets","Levels","C.cgs")) &&
        GameFiles.Exists(Path.Combine(target,"Assets","audio.wav")) && GameFiles.Exists(Path.Combine(target,"Assets","Resources","data.asset")) &&
        !GameFiles.Exists(Path.Combine(target,"Assets","Resources","raw.asset")) && !GameFiles.Exists(Path.Combine(target,"Assets","Resources","other.asset")) &&
        !GameFiles.Exists(Path.Combine(target,"Assets","Editor","Ignore.cgs")) && !GameFiles.Exists(Path.Combine(target,"Assets","Level.cs")),
        "export scenes, secondary audio and Resource assets without editor data or source");
    SceneHandle persistent;
    Tween retained;
    using var exitSave = new MemoryStream();
    using (var play = new PlaySession(SceneFile.Load(Path.Combine(target,"Game.cgs")).Clone()))
    {
        play.Start(library,target);
        Check(play.Settings.ProductName == settings.ProductName && play.Settings.CompanyName == settings.CompanyName &&
            play.Settings.Version == settings.Version,"scripts can read exported player identity");
        void TickUntil(Func<bool> ready)
        {
            for(int i=0; i<3000 && !ready(); ++i) { play.Step(.02f); Thread.Sleep(1); }
            Check(ready(),"operation completed");
        }
        Check(SM.sceneCountInBuildSettings == 3 && SM.GetActiveScene().path == "Assets/Levels/A.cgs" &&
            log.IndexOf("loaded-A") >= 0 && log.IndexOf("loaded-A") < log.IndexOf("start-A"),"startup path and lifecycle");
        var old = SM.GetActiveScene();
        var keeper = play.Find("Keep")!;
        var child = play.Find("Child")!;
        var victim = play.Find("A")!;
        retained = new Transform(child).DOLocalMoveY(1, 1).SetLoops(-1, LoopType.Yoyo);
        var outgoing = new Transform(victim).DOMoveX(5, 1).Pause();
        persistent = SM.GetPersistentScene();
        Check(persistent.isPersistent && persistent.isLoaded && persistent.name == "Persistent" && persistent.buildIndex == -1 &&
            persistent.path == "" && SM.sceneCount == 1 && SM.GetSceneAt(0) == old &&
            persistent.GetRootGameObjects().SequenceEqual([keeper]) && !old.GetRootGameObjects().Contains(keeper),
            "Awake assigns the root exclusively to a runtime-only persistent scene");
        foreach (bool binary in new[] { false, true })
        {
            using var stream = new MemoryStream();
            if (binary) SceneFile.Write(play.Scene,stream); else SceneFile.WriteText(play.Scene,stream);
            stream.Position = 0;
            var saved = SceneFile.Read(stream);
            Check(saved.Objects.Any(o => o.Name == "A") && !saved.Objects.Any(o => o.Name is "Keep" or "Child"),
                (binary ? "binary" : "text") + " scene save excludes the persistent tree");
        }
        int changes=0, callbacks=0;
        play.SceneChanged += () => changes++;
        SM.sceneUnloaded += scene => log.Add("unloaded-" + scene.name);
        SM.activeSceneChanged += (previous,next) => log.Add(previous.name + ">" + next.name);
        var op = SM.LoadSceneAsync("Assets/Levels/B.cgs");
        op.allowSceneActivation = false;
        op.completed += _ => callbacks++;
        TickUntil(() => op.progress >= .9f);
        play.Step(.02f);
        Check(!op.isDone && SM.GetActiveScene() == old && play.Scene.Objects.Contains(victim),"activation barrier");
        float beforeActivation = retained.Elapsed();
        Check(outgoing.IsActive(), "outgoing tween survives pending load");
        op.allowSceneActivation = true;
        TickUntil(() => op.isDone);
        Check(op.error == null && op.progress == 1 && callbacks == 1 && changes == 1 && SM.GetActiveScene().name=="B" &&
            !old.isLoaded && play.Scene.Objects.Contains(keeper) && play.Scene.Objects.Contains(child) && !play.Scene.Objects.Contains(victim) && play.Find("A") == null, "replace and persist complete object tree");
        Check(!outgoing.IsActive() && retained.IsPlaying() && retained.Elapsed() > beforeActivation,
            "scene replacement cancels outgoing tweens and advances persistent children");
        Check(log.Contains("disable-A") && log.Contains("destroy-A") && log.Contains("unloaded-A") && log.Contains("A>B") &&
            log.IndexOf("enable-B") < log.IndexOf("loaded-B") && log.IndexOf("loaded-B") < log.IndexOf("start-B") &&
            log.Count(s=>s=="awake-Keep")==1 && log.Contains("tick-2"),"script callbacks and persistent instance continuity");

        var b = SM.GetActiveScene();
        Check(SM.GetPersistentScene() == persistent && persistent.GetRootGameObjects().SequenceEqual([keeper]) &&
            child.Parent == keeper && !b.GetRootGameObjects().Contains(keeper), "Single keeps the same persistent scene and hierarchy");
        SM.LoadScene("C",Mode.Additive);
        play.Step(.02f);
        var c = SM.GetSceneByName("C");
        Check(SM.sceneCount == 2 && c.isLoaded && SM.GetActiveScene().name == "B" && play.Goal==3 &&
            c.GetRootGameObjects().Contains(play.Find("C")!) &&
            SM.SetActiveScene(c) && World.FindMainCamera(play.Scene)!.WorldPosition.X==3, "additive ownership and active camera");
        try { SM.UnloadSceneAsync(persistent); throw new Exception("persistent scene unload accepted"); }
        catch (InvalidOperationException) { }
        Check(!SM.SetActiveScene(persistent) && SM.GetActiveScene() == c, "persistent scene cannot be unloaded or activated");
        var fromB = play.Find("B")!;
        fromB.Persistent = true;
        Check(persistent.GetRootGameObjects().Contains(fromB) && !b.GetRootGameObjects().Contains(fromB),
            "a root from an inactive level can become persistent");
        fromB.Persistent = false;
        Check(b.GetRootGameObjects().Contains(fromB) && !c.GetRootGameObjects().Contains(fromB),
            "clearing persistence returns the root to its original level while loaded");
        var runtime = new GameObject("Runtime");
        play.Scene.AddObject(runtime);
        runtime.Persistent = true;
        Check(persistent.rootCount == 2 && persistent.GetRootGameObjects().Contains(runtime) &&
            !c.GetRootGameObjects().Contains(runtime), "a runtime root can become persistent immediately");
        var unload = SM.UnloadSceneAsync(c);
        play.Step(.02f);
        Check(unload.isDone && !c.IsValid() && SM.sceneCount==1 && SM.GetActiveScene().name=="B" && play.Find("C")==null && play.Goal==0 &&
            World.FindMainCamera(play.Scene)!.WorldPosition.X==2, "unload active additive scene");
        Check(persistent.rootCount == 2 && !b.GetRootGameObjects().Contains(runtime), "additive unload preserves persistent ownership");
        runtime.Persistent = false;
        Check(persistent.GetRootGameObjects().SequenceEqual([keeper]) && b.GetRootGameObjects().Contains(runtime),
            "clearing persistence after unload returns the root to the active level");
        var stale = SM.LoadSceneAsync("A");
        stale.allowSceneActivation = false;
        TickUntil(() => stale.progress >= .9f);
        stale.Cancel();
        var next = SM.LoadSceneAsync("C");
        TickUntil(() => next.isDone);
        Check(stale.error is OperationCanceledException && next.error == null && !log.Contains("B>A") &&
            SM.GetActiveScene().name=="C", "cancelled async load does not activate or block the next scene");
        Check(!play.Scene.Objects.Contains(runtime) && !log.Contains("destroy-Keep"), "only the released root is removed on the next load");
        try { SM.LoadSceneAsync("../outside"); throw new Exception("bad path accepted"); }
        catch (ArgumentException) { }
        Check(SM.GetActiveScene().name=="C","bad path leaves current scene untouched");
        File.WriteAllBytes(packed,new byte[originalPack.Length]);
        var bad = SM.LoadSceneAsync(1);
        TickUntil(()=>bad.isDone);
        File.WriteAllBytes(packed,originalPack);
        Check(bad.error != null && SM.GetActiveScene().name=="C","decode failure rolls back");
        CuiGuang.Debug.Sink += message =>
        {
            if (message == "destroy-Keep") SceneFile.WriteText(play.Scene,exitSave);
        };
    }
    CuiGuang.Debug.Sink = log.Add;
    Check(SM.sceneCount == 0 && !SM.GetActiveScene().IsValid(),"session teardown");
    Check(!retained.IsActive(), "shutdown releases persistent tweens");
    Check(!persistent.IsValid() && persistent.rootCount == 0 && !SM.GetPersistentScene().IsValid() &&
        log.Count(s => s == "destroy-Keep") == 1, "session teardown invalidates the persistent scene and destroys its script once");
    exitSave.Position = 0;
    var savedOnExit = SceneFile.Read(exitSave);
    Check(savedOnExit.Objects.Any(o => o.Name == "C") && !savedOnExit.Objects.Any(o => o.Name is "Keep" or "Child"),
        "saving in OnDestroy excludes the persistent tree after scene handles have expired");
    using (var remote = new PlaySession(World.Create(false)))
    using (var host = new PlaySession(SceneFile.Load(Path.Combine(target,"Game.cgs")).Clone()))
    {
        var old = host.Find("A")!;
        old.Add(new NetworkRoomComponent { Mode = NetworkMode.Menu, KeepAliveOnSceneLoad = true });
        var template = new GameObject("Team") { Enabled=false, Components={ new NetworkTransform() } };
        host.Scene.Objects.Add(template);
        remote.Start();
        host.Start(library,target);
        var net = host.Network;
        var peer = remote.Network;
        net.RegisterTemplate("player",template);
        peer.RegisterPrefab("player",()=>new GameObject("Team") { Components={ new NetworkTransform() } });
        var transport = TcpTransport.Listen(0);
        net.StartHost(transport,"player");
        peer.StartClient(TcpTransport.Connect("127.0.0.1",transport.Port));
        void WaitFor(Func<bool> ready)
        {
            for(int i=0;i<3000 && !ready();i++) {host.Step(.025f);remote.Step(.025f);Thread.Sleep(1);}
            if (!ready()) throw new InvalidOperationException(net.LastError ?? peer.LastError ?? "Network timeout");
        }
        WaitFor(()=>peer.Objects.Count==2);
        var player = net.LocalPlayer!;
        var remoteId = peer.LocalPlayerId;
        old.Position = new(7,0,0);
        Check(host.Scene.Reparent(player.Actor,old,false),"player riding an outgoing scene object");
        var before = player.Actor.WorldPosition;
        SM.LoadScene("C");
        WaitFor(()=>SM.GetActiveScene().name=="C" && peer.Objects[player.NetId].Actor.WorldPosition==before);
        Check(net.Transport==transport && peer.LocalPlayerId==remoteId && net.LocalPlayer==player &&
            player.Actor.Parent==null && player.Actor.WorldPosition==before && !host.Scene.Objects.Contains(old) &&
            host.Scene.Objects.Contains(template), "Single keeps the network room and players while unloading the old platform");
        peer.Stop();
        WaitFor(()=>net.Room.Players.Count==1);
        net.JoinCheckpoint = new(5,2,1);
        peer.StartClient(TcpTransport.Connect("127.0.0.1",transport.Port));
        WaitFor(()=>peer.Objects.Count==2 && peer.LocalPlayer!=null);
        Check(peer.LocalPlayerId!=remoteId && peer.LocalPlayer!.Actor.WorldPosition==net.JoinCheckpoint,
            "player template remains available for a fresh connection after a chapter switch");
        SM.LoadScene("A",Mode.Additive);
        host.Step(.025f);
        var additive = SM.GetSceneByName("A");
        var deck = host.Find("A")!;
        deck.Position = new(10,0,0);
        Check(host.Scene.Reparent(player.Actor,deck,false),"boarding an additive platform");
        before = player.Actor.WorldPosition;
        var unload = SM.UnloadSceneAsync(additive);
        WaitFor(()=>unload.isDone && peer.Objects[player.NetId].Actor.WorldPosition==before);
        Check(!host.Scene.Objects.Contains(deck) && player.Actor.Parent==null && player.Actor.WorldPosition==before &&
            net.Active && peer.Active, "additive unload preserves network actors in world space");
        net.KeepAliveOnSceneLoad = false;
        SM.LoadScene("A");
        host.Step(.025f);
        Check(!net.Active && net.Objects.Count==0 && !host.Scene.Objects.Contains(player.Actor) &&
            !host.Scene.Objects.Contains(template), "disabling retention restores ordinary Single teardown");
    }
}
catch { Console.WriteLine(string.Join(" | ",log.Take(60))); throw; }
finally { CuiGuang.Debug.Sink = null; temp.Delete(true); }

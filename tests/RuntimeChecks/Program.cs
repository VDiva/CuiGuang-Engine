using System.Numerics;
using CuiGuang;
using CuiGuang.Core;
using CuiGuang.Runtime;

int count=0;
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine($"  {++count:00}  {name}");
}
var tmp=Directory.CreateTempSubdirectory("CG-Checks-");
try
{
    var world=new EntityWorld();
    var items = Enumerable.Range(0,4096).Select(_=>world.Create()).ToArray();
    foreach (var id in items) { world.Set(id,Vector3.Zero); world.Set(id,2f); }
    world.Remove<float>(items[100]);
    world.Destroy(items[8]);
    var replacement=world.Create();
    Check(replacement.Index==items[8].Index && !world.Alive(items[8]) && world.Count==4096,"ECS generation and dense removal");
    world.Each<Vector3,float>((Entity e,ref Vector3 position,ref float velocity)=>position.X+=velocity,4);
    Check(world.TryGet<Vector3>(items[100],out var missing) && missing==default &&
        world.TryGet<Vector3>(items[^1],out var moved) && moved.X==2,"parallel join with missing components");
    try { world.Each<float>((Entity e,ref float v)=>world.Destroy(e)); throw new Exception(); }
    catch (InvalidOperationException) { Check(world.Count==4096,"reject structural mutation"); }
    var graph=new JobGraph();
    int total=0;
    var both=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task Signal(CancellationToken ct)
    {
        if (Interlocked.Increment(ref total)==2) both.SetResult();
        await both.Task.WaitAsync(TimeSpan.FromSeconds(3),ct);
    }
    graph.Add("a",Signal); graph.Add("b",Signal);
    graph.Add("merge",_=>{ total*=2; return Task.CompletedTask; },"a","b");
    await graph.RunAsync(2);
    Check(total==4,"job overlap and dependency barrier");
    var fail=new JobGraph();
    fail.Add("fail",_=>throw new IOException()); fail.Add("skip",_=>{ total++; return Task.CompletedTask; },"fail");
    try { await fail.RunAsync(1); throw new Exception(); }
    catch(IOException) { Check(total==4,"dependency failure prevents execution"); }

    string At(string name)=>Path.Combine(tmp.FullName,name);
    var scene=World.Create(false);
    var parent=World.Primitive("立方体"); parent.Name="root"; parent.Position=new(-.05f,0,0);
    var child=World.Primitive("球体"); child.Name="child"; child.Position=new(50,0,0);
    scene.Objects.Add(parent); scene.Objects.Add(child); scene.Reparent(child,parent,false);
    var far=new GameObject("far"){ Position=new(64,0,0) }; scene.Objects.Add(far);
    string archivePath=At("world.cgw");
    await WorldArchive.BakeAsync(scene,archivePath,16);
    var archive=new WorldArchive(archivePath);
    var stream=await archive.OpenAsync();
    await stream.MoveAsync(new(-.3f,0,0),0);
    Check(archive.Count==3 && stream.LoadedCount==1 && stream.Scene.Objects.Single(o=>o.Name=="child").Parent?.Name=="root",
        "negative cell preserves complete hierarchy");
    var old=stream.Scene.Objects.Single(o=>o.Name=="root");
    await stream.MoveAsync(Vector3.Zero,1);
    Check(stream.LoadedCount==2 && stream.Scene.Objects.Contains(old),"reuse resident cells");
    try { await stream.MoveAsync(far.Position,0,new CancellationToken(true)); throw new Exception(); }
    catch(OperationCanceledException) { Check(stream.Scene.Objects.Contains(old),"cancel before swap"); }
    await stream.MoveAsync(far.Position,0);
    Check(stream.LoadedCount==1 && !stream.Scene.Objects.Contains(old) && stream.Scene.Objects[^1].Name=="far","unload old regions");
    var valley=WorldBuilder.CreateScene(WorldPlan.Generate(73));
    int Indices(Scene s)=>s.Objects.Sum(o=>o.Meshes.Sum(m=>m.Indices.Length));
    var ground=valley.Objects.Single(o=>o.Name=="地表");
    ground.Add(new LodGroupComponent { VirtualGeometry=true, PixelError=1.25f, CullDistance=180 });
    await WorldArchive.BakeAsync(valley,At("mountains.cgw"),12);
    var terrain=await new WorldArchive(At("mountains.cgw")).OpenAsync();
    await terrain.MoveAsync(Vector3.Zero,0);
    Check(Indices(terrain.Scene)>0 && Indices(terrain.Scene)<Indices(valley),"partial generated terrain");
    await terrain.MoveAsync(Vector3.Zero,5);
    Check(Indices(terrain.Scene)==Indices(valley) && terrain.LoadedCount>=16,"all world cells restore original triangles");
    var streamedIndices=terrain.Scene.Objects.Where(o=>o.Get<LodGroupComponent>() is
        { VirtualGeometry:true, PixelError:1.25f, CullDistance:180 }).SelectMany(o=>o.Meshes).Sum(m=>m.Indices.Length);
    Check(streamedIndices==ground.Meshes.Single().Indices.Length,"all streamed ground fragments retain virtual geometry settings");
    SceneFile.Save(scene,At("test.cgs"));
    string packPath=At("assets.cgpack");
    await AssetPack.BuildAsync(packPath,new Dictionary<string,string>{{"Assets/场景.cgs",At("test.cgs")}});
    var pack=new AssetPack(packPath);
    Check((await pack.ReadAsync(pack.Keys[0])).SequenceEqual(File.ReadAllBytes(At("test.cgs"))) &&
        (await pack.LoadSceneAsync(pack.Keys[0])).Objects.Count==scene.Objects.Count,"async asset and scene decoding");
    try { await AssetPack.BuildAsync(packPath,new Dictionary<string,string>{{"../test",At("test.cgs")}}); throw new Exception(); }
    catch(InvalidDataException) { Check(new AssetPack(packPath).Keys.Count==1,"invalid key does not replace archive"); }
    await AssetPackChecks.Run(tmp.FullName, Check);

    var shot=new RenderSnapshot(); shot.Capture(scene);
    var frozen=shot.Scene.Objects.Single(o=>o.Name=="child");
    var point=frozen.WorldPosition; parent.Position+=Vector3.UnitZ; child.Meshes.Clear();
    Check(frozen.WorldPosition==point && frozen.Meshes.Count>0,"render snapshot independent of live transforms");
    shot.Capture(scene);
    Check(frozen.WorldPosition==point+Vector3.UnitZ && frozen.Meshes.Count==0,"reuse render objects");
    RenderSnapshotChecks.Run(Check);
    var db=ProjectDatabase.Create(At("Sample"));
    var model=db.Import(WriteAsset(At("ref.obj")),db.Folder("Models"));
    string WriteAsset(string path) { File.WriteAllText(path,"v 0 0 0"); return path; }
    var second=db.Import(WriteAsset(At("copy.obj")),db.Folder("Models"));
    parent.AssetId=model.Id;
    child.Add(new AudioSourceComponent {File="Assets/gone.wav"});
    child.Add(new CameraFollowComponent {Target="ambiguous"});
    scene.Objects.AddRange([new("ambiguous"),new("ambiguous")]);
    PrefabAsset.Save(scene,parent,Path.Combine(db.Folder("Prefabs"),"pair.prefab"));
    db.Refresh();
    IReadOnlyList<AuditRow> Scan()=>ProjectAudit.Scan(scene,null,db.Root,db.Items.ToArray());
    var rows=Scan();
    Check(rows.Count(r=>r.Level==Finding.Link && r.Kind=="模型")==2 && rows.Any(r=>r.Level==Finding.Duplicate),
        "asset references in scene and prefab, duplicate detection");
    Check(rows.Any(r=>r.Level==Finding.Error && r.Kind=="音频") &&
        rows.Any(r=>r.Level==Finding.Warning && r.Kind=="跟随" && r.Detail.Contains("同名")),"invalid sound and ambiguous names");
    var removed=db.Trash(model);
    Check(Scan().Any(r=>r.Level==Finding.Warning && r.Kind=="模型"),"embedded mesh source lost");
    db.Restore(removed);
    Check(!Scan().Any(r=>r.Level==Finding.Warning && r.Kind=="模型"),"restored links");

    var trial=GameDemo.Create();
    var tape=InputTape.Begin(trial);
    Vector3 Run(bool record)
    {
        using var game=new PlaySession(trial.Clone());
        game.Start();
        for(int i=0;i<55;i++)
        {
            if (record)
            {
                Input.Sample(i==0 ? ["W","Space"] : ["W"],new(i,2));
                tape.Capture(1f/60,i==7 ? [3] : []);
                if (i==7) game.Act(GameAction.AddScore,"",game.Scene.Objects[0]);
            }
            else tape.Frames[i].Apply(index=>{ if (index==3) game.Act(GameAction.AddScore,"",game.Scene.Objects[0]); });
            game.Step(tape.Frames[i].Delta);
        }
        if (game.Score<1 || Input.MousePosition.X!=54) throw new Exception("lost button/mouse");
        return game.Find("玩家")!.Position;
    }
    var first=Run(true);
    tape.Save(At("run.cgr")); tape=InputTape.Load(At("run.cgr"));
    Check(tape.SceneId==InputTape.Fingerprint(trial.Clone()) && Run(false)==first,"record and replay simulation with mouse, HUD, and keyboard");
    Input.Sample([],default,[]);
    GamepadState pad=new(2,PadButtons.A|PadButtons.Y,22000,-8000,short.MinValue,0,30,200);
    Input.Sample([],default,[pad]);
    float horizontal=Input.GetAxis("Horizontal");
    Check(horizontal is >.4f and <.8f && Input.GetAxis("Vertical")<0 && Input.GetAxis("RightStickX")==-1 &&
        Input.GetAxis("LeftTrigger")==0 && Input.GetAxis("RightTrigger") is >.7f and <.8f &&
        Input.GetJoystickNames() is ["","", "XInput Controller"],"XInput stick direction, trigger normalization and slot identity");
    Check(Input.GetButtonDown("Jump") && Input.GetButtonDown("Fire1") &&
        Input.GetKeyDown("Joystick3Button0") &&
        !Input.GetKeyDown("Joystick1Button0"),"gamepad face, trigger and per-device buttons");
    var padTape=InputTape.Begin(trial);
    padTape.Capture(.01f,[]);
    Input.Sample(["A"],default,[pad,new(0,PadButtons.B,3000)]);
    Check(Input.GetAxis("Horizontal")==-1 && Input.GetButtonDown("Cancel") &&
        !Input.GetButtonDown("Jump"),"keyboard precedence and multiple simultaneous controllers");
    Input.Sample([],default,[new(0,PadButtons.Up,2000)]);
    Check(Input.GetAxis("Vertical")==1 && Input.GetButtonUp("Jump"),"D-pad and disconnect releases");
    padTape.Capture(.02f,[]);
    padTape.Save(At("pad.cgr"));
    var pads=InputTape.Load(At("pad.cgr"));
    Input.Sample([],default,[new(0,0,1000,1000,2000,2000)]);
    Check(Input.GetAxis("Horizontal")==0 && Input.GetAxis("RightStickY")==0,"radial dead zone");
    pads.Frames[0].Apply();
    Check(Input.GetAxis("Horizontal")==horizontal && Input.GetButtonDown("Submit") &&
        Input.GetKey("Joystick3Button3"),"pad tape restores analog and digital state");
    pads.Frames[1].Apply();
    Check(Input.GetButtonUp("Submit") && Input.GetAxis("Vertical")==1,"pad tape release");
    tape.Frames[0].Apply();
    Check(Input.GetJoystickNames().Length==0 && Input.GetAxis("RightTrigger")==0,"legacy tape clears gamepad state");
    PlayerOptionsChecks.Run(tmp.FullName,Check);
    File.WriteAllText(At("broken.cgr"),"{\"Frames\":[null]}");
    try { InputTape.Load(At("broken.cgr")); throw new Exception(); }
    catch(InvalidDataException) { Check(true,"reject malformed tape"); }
    Console.WriteLine($"All {count} runtime checks passed.");
}
finally { tmp.Delete(true); }

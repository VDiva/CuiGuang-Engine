using CuiGuang.Core;
using FrameWork;
using FrameWork.Pathfinding;
using FrameWork.Video;
using CuiGuang.Runtime;
using UnityEngine.Video;
using Timer = FrameWork.Timer;
using UiObject = UnityEngine.GameObject;

static void Check(bool valid, string label)
{
    if (!valid) throw new InvalidOperationException(label);
}

static async Task Expect<T>(Func<Task> work) where T : Exception
{
    try { await work(); }
    catch (T) { return; }
    throw new InvalidOperationException("Expected " + typeof(T).Name);
}

var temp = Directory.CreateTempSubdirectory("CuiGuang-FrameWork-");
try
{
    var db = ProjectDatabase.Create(Path.Combine(temp.FullName, "Project"));
    var assets = Path.Combine(db.AssetRoot,"FrameWork","Asset");
    string FileIn(string path)
    {
        var file = Path.Combine(assets,path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        return file;
    }
    File.WriteAllText(FileIn("A/Twin.txt"), "one");
    File.WriteAllText(FileIn("B/Twin.txt"), "two");
    File.WriteAllText(FileIn("Base/Hero.txt"), "配置");
    File.WriteAllText(FileIn("Base/ConfigData.json"), """{"versions":"1.2","serverIp":"wss://example.invalid:7443/game","tcpPort":5600}""");
    File.WriteAllText(FileIn("Base/NoExport.cs"), "// private source");
    File.WriteAllText(FileIn("Base/Skip.dll"), "excluded");
    File.WriteAllText(FileIn(".local/private.txt"), "ignored");
    var tree = World.Create(false);
    var hero = World.Primitive("立方体");
    var child = new GameObject("Hand");
    tree.Objects.AddRange([hero,child]);
    Check(tree.Reparent(child,hero,false),"fixture");
    PrefabAsset.Save(tree,hero,FileIn("Models/Hero.prefab"));
    child.Name = "Camera";
    PrefabAsset.Save(tree,hero,FileIn("Ui/UiRoot.prefab"));
    new HudAsset([new HudComponent { Text = "背包", Kind = HudKind.Label }]).Save(FileIn("Ui/Bag.cgui"));
    new TableAsset().Save(FileIn("Data/Items.cgtable"));
    db.Refresh();
    var id = db.At(FileIn("Models/Hero.prefab"))!.Id;
    var addresses = FrameworkLauncher.InspectAssets(db.Root);
    Check(addresses.Count == 8 && addresses.Any(x => x.Id == id), "only allowlisted business assets");
    var output = Path.Combine(temp.FullName,"Player");
    FrameworkLauncher.ExportAssets(db.Root,output);
    Check(FrameworkLauncher.InspectAssets(output).SequenceEqual(addresses),"export preserves GUIDs");
    Check(!File.Exists(Path.Combine(output,"Assets/FrameWork/Asset/Base/NoExport.cs")), "no script sources");
    var scene = World.Create(false);
    using var game = new PlaySession(scene);
    game.Start(projectRoot: output);
    var progress = new List<(float,string)>();
    FrameworkLauncher.ProgressChanged += (fraction,stage) => progress.Add((fraction,stage));
    FrameworkLauncher.ReportStartupProgress(1.5f,"ready");
    FrameworkLauncher.MarkHotUpdateStarted();
    Check(FrameworkLauncher.HotUpdateStarted && progress.SequenceEqual([(1f,"ready")]), "startup events");
    int original = scene.Objects.Count;

    Check(ABMrg.HasAsset<PrefabAsset>("Hero") && ABMrg.HasAsset<UiObject>("Hero") &&
        ABMrg.HasAsset<string>("hero") && !ABMrg.HasAsset<string>("Twin"),"typed aliases and ambiguous names");
    Check(!ABMrg.HasAsset<string>("../Base/Hero.txt"),"path escape");
    await Expect<InvalidDataException>(() => ABMrg.LoadAsync<string>("Twin"));
    await Config.InitializeAsync();
    Check(Config.ClientVersion == "1.2" && Config.TcpServerIp == "tcp://example.invalid:5600","config mapping");
    Check(!ABMrg.TryGetLoaded<string>(Config.AssetPath,out _),"configuration releases raw data");
    var table = await ABMrg.LoadAsync<TableAsset>("Items");
    Check(table.Rows.Count != 0 && ABMrg.ReleaseAsset<TableAsset>("Items"), "typed table");
    Tool.DeferredXlsxAssets.Add("Items");
    await Tool.LoadAllXlsx();
    Check(ABMrg.GetRefCount<TableAsset>("Items") == 0, "deferred table");
    await Tool.LoadDeferredXlsxAsync();
    await Tool.LoadDeferredXlsxAsync();
    Check(ABMrg.GetRefCount<TableAsset>("Items") == 1 &&
        Tool.LoadXlsxAsset<TableAsset>("Items").Rows[0].Id == "potion", "idempotent table preload");
    var rows = new[] { (Key:"b", No:4), (Key:"a", No:8), (Key:"a", No:5) };
    var byKey = new XlsxData<string,(string Key,int No)>(row => row.Key,rows);
    Check(byKey.ByKeyGetValue("a").No == 8 && byKey.ByKeyGetValues("a")?.Count == 2 &&
        byKey.ByKeyGetValues("c") == null, "typed one-key groups");
    var byPair = new XlsxData<string,int,(string Key,int No)>(row => row.Key,row => row.No,rows);
    Check(byPair.ByKeyGetValue("a",5) == rows[2],"typed composite lookup");
    await Expect<ArgumentException>(() => Task.FromResult(
        new XlsxData<string,int,(string Key,int No)>(row => row.Key,row => row.No,[rows[0],rows[0]])));
    Check(ABMrg.Load<string>("A/Twin.txt") == "one" && ABMrg.Load<string>("B/Twin.txt") == "two","full aliases");
    await Expect<FileNotFoundException>(() => ABMrg.PreloadAsync<string>(["Hero","Missing"]));
    Check(ABMrg.GetRefCount<string>("Hero") == 0,"failed preload rollback");
    await Expect<OperationCanceledException>(() => ABMrg.LoadAsync<string>("Hero",new CancellationToken(true)));
    var loads = await Task.WhenAll(ABMrg.LoadAsync<PrefabAsset>("Hero"), ABMrg.LoadAsync<PrefabAsset>(id));
    Check(ReferenceEquals(loads[0],loads[1]) && ABMrg.GetRefCount<PrefabAsset>("Hero.prefab") == 2,"shared cache");
    Check(!ABMrg.ReleaseAsset<PrefabAsset>("Hero") && ABMrg.GetRefCount<PrefabAsset>(id) == 1,"retain");
    var obj = await ABMrg.InstantiateAsync("Hero");
    var other = await ABMrg.InstantiateAsync("Hero",obj.transform);
    Check(ABMrg.ReleaseAsset<PrefabAsset>(id) && obj && other && scene.Objects.Count == original + 4,"independent instances");
    ABMrg.ReleaseInstantiate(obj);
    ABMrg.ReleaseInstantiate(obj);
    Check(!obj && !other && scene.Objects.Count == original,"subtree release");
    var template = await ABMrg.LoadAsync<UiObject>("Hero");
    var clone = UnityEngine.Object.Instantiate(template);
    Check(clone.transform.Find("Hand") != null && clone != template, "Unity-style prefab instantiate");
    UnityEngine.Object.Destroy(clone);
    game.Step(.02f);
    Check(!clone && scene.Objects.Count == original && ABMrg.ReleaseAsset<UiObject>("Hero"), "Unity-style destroy");
    Console.WriteLine("PASS  aliases / cache leases / async rollback / data export / config");

    var actor = new Hero();
    Check(!actor.isInit,"no virtual calls during actor constructor");
    game.Step(.034f);
    await actor.Initialization.WaitAsync(TimeSpan.FromSeconds(1));
    Check(actor.isInit && actor.GetGameObject().transform.Find("Hand") != null && actor.Calls.Take(3).SequenceEqual(["awake","enable","start"]),"actor init");
    Check(actor.Calls.Contains("fixed") && actor.Calls.Contains("update") && actor.Calls[^1]=="late","actor tick");
    var sibling = new Hero();
    game.Step(.02f);
    Check(ABMrg.GetRefCount<PrefabAsset>("Hero") == 2 &&
        ReferenceEquals(actor.GetGameObject().Raw.Meshes[0],sibling.GetGameObject().Raw.Meshes[0]), "shared live actor templates");
    sibling.Dispose();
    Check(ABMrg.GetRefCount<PrefabAsset>("Hero") == 1, "sibling template release");
    FrameworkLauncher.Contact(scene,actor.GetGameObject().Raw,true);
    Check(actor.Calls[^1] == "trigger","actor contact");
    actor.GetGameObject().SetActive(false);
    game.Step(.02f);
    Check(actor.Calls[^1] == "disable","deactivate");
    actor.Dispose();
    actor.Dispose();
    Check(actor.Calls.Count(e => e == "destroy") == 1 && scene.Objects.Count == original,"actor cleanup");
    var failure = new Broken();
    game.Step(.02f);
    await Expect<FileNotFoundException>(() => failure.Initialization);
    Check(scene.Objects.Count == original,"failed actor spawn");
    Console.WriteLine("PASS  actor lifecycle / scene integration / failed spawn");

    var wall = new GameObject("Wall") { Position = new(0,1,0) };
    wall.Add(new ColliderComponent { Static = true, Size = new(.02f,2,8) });
    scene.Objects.Add(wall);
    var grid = PathfindingSystem.DefaultGrid;
    var query = new PathQuery(new(-2.25f,1,0),new(2.25f,1,0));
    var ground = await PathfindingSystem.FindPathAsync(grid,query);
    Check(ground.IsSuccess && ground.VisitedNodes > 0 && ground.Waypoints.Any(p => Math.Abs(p.z) > 4),
        "ground detour around sub-cell wall");
    var air = await PathfindingSystem.FindFlightPathAsync(query.Start,query.End,altitudeOffset:3);
    Check(air.IsSuccess && air.VisitedNodes == 0 && air.Waypoints[0].y == 4,"air visibility");
    var drone = PathfindingSystem.FindFlightPath3DSync(query.Start,query.End);
    Check(drone.IsSuccess && drone.Waypoints.Any(p => p.y < 0 || p.y > 2) &&
        drone.TotalCost < ground.TotalCost,"3D flight");
    scene.Objects.Remove(wall);
    var batch = await PathfindingSystem.FindPathsBatchAsync(grid,[query,query]);
    Check(batch.All(result => result.TotalCost == ground.TotalCost) &&
        PathfindingSystem.FindPathSync(query.Start,query.End).VisitedNodes == 0, "navigation snapshot / batch");
    await Expect<OperationCanceledException>(() => PathfindingSystem.FindPathAsync(grid,query,new CancellationToken(true)));
    Console.WriteLine("PASS  8/26-way navigation / occlusion / altitude / batch / cancellation");

    var paused = new List<bool>();
    var uiRoot = new UiRoot();
    var rootReady = UiManager.InitAsync(uiRoot);
    Check(UiManager.GetCamera() == null, "camera pending");
    game.Step(.02f);
    await rootReady;
    Check(UiManager.GetCamera()?.gameObject.name == "Camera", "UI camera lookup");
    var layered = UiManager.OpenUi<Overlay>();
    game.Step(.02f);
    var popup = (await layered)!;
    Check(popup.transform.parent == UiManager.GetTransform(Mode.Popup), "UI parent layer");
    EventMrg.Trigger(MessageType.UiMessage,UiMessageType.Hide,popup.GetIndex());
    Check(!UiManager.IsShowUi<Overlay>(), "legacy UI hide");
    EventMrg.Trigger(MessageType.UiMessage,UiMessageType.Show,popup.GetIndex());
    Check(UiManager.IsShowUi<Overlay>(), "legacy UI show");
    EventMrg.Trigger(MessageType.UiMessage,UiMessageType.Remove,popup.GetIndex());
    Check(!UiManager.IsOpenUi<Overlay>(), "legacy UI remove");
    uiRoot.Dispose();
    Check(UiManager.GetCamera() == null, "camera released");
    UiManager.OnGameplayPauseChanged += paused.Add;
    var pending = UiManager.OpenUi<Bag>(["first"]);
    var pendingAgain = UiManager.OpenUi<Bag>(["second"]);
    game.Step(.02f);
    var first = await pending.WaitAsync(TimeSpan.FromSeconds(1));
    Check(first != null && first == await pendingAgain && first.Arg=="first" && first.Opens==1, "coalesced open");
    Check(first!.GetGameObject().Raw.Get<HudComponent>()?.Text == "背包" && UiManager.IsShowUi<Bag>(), "HUD template");
    UiManager.HideUi<Bag>();
    game.Paused = true;
    game.Step(.04f);
    Check(await UiManager.OpenUi<Bag>() == first, "reuse hidden");
    game.Step(.08f);
    Check(UiManager.IsShowUi<Bag>() && first.Opens==2, "reopen cancels timeout");
    UiManager.Back();
    game.Step(.08f);
    Check(!UiManager.IsOpenUi<Bag>() && scene.Objects.Count == original, "unscaled auto destroy");
    Check(paused.SequenceEqual([true,false,true,false]), "gameplay pause notifications");
    var canceled = UiManager.OpenUi<Bag>();
    UiManager.HideUi<Bag>();
    game.Step(.02f);
    Check(await canceled == null && !UiManager.IsOpenUi<Bag>(),"hide pending");
    var hud = UiManager.OpenUi<Overlay>();
    game.Step(.02f);
    Check(await hud != null,"overlay created");
    UiManager.HideUi<Overlay>();
    game.Step(.09f);
    Check(UiManager.IsOpenUi<Overlay>(), "permanent");
    UiManager.RemoveAllUi();
    Console.WriteLine("PASS  UI singleton / invalidated requests / timeout / permanent / HUD layer");

    var received = new List<int>();
    void Second(int value) => received.Add(value * 2);
    EventMrg.Subscribe<int>(1,2, value => { received.Add(value); EventMrg.Unsubscribe<int>(1,2,Second); });
    EventMrg.Subscribe<int>(1,2, _ => throw new InvalidOperationException("isolated"));
    EventMrg.Subscribe<int>(1,2,Second);
    EventMrg.Trigger(1,2,4);
    EventMrg.Trigger(1,2,5);
    Check(received.SequenceEqual([4,8,5]),"listener snapshot and exception isolation");
    int calls = 0;
    Timer.AddTimeAsReset("key",0,() => calls += 100);
    Timer.AddTimeAsReset("key",0,() => { calls++; Timer.AddTimeAsReset("key",0,() => calls++); });
    Timer.DelayCall(.01f, () => calls += 10,true);
    game.Step(.02f);
    Check(calls==10,"real time while paused");
    game.Paused=false;
    game.Step(.02f);
    Check(calls==11,"replacement scheduled next tick");
    game.Step(.02f);
    Check(calls==12,"replacement fires");
    var repeated = Timer.IntervalCallAsCount(0,2,() => calls++);
    for (int i=0;i<3;i++) game.Step(.02f);
    Check(calls==14 && !repeated.IsRunning,"bounded timer");
    CuiGuang.Time.timeScale = 0;
    var scaled = Timer.DelayCall(.01f, () => calls++);
    game.Step(.02f);
    Check(calls == 14 && scaled.IsRunning,"time scale");
    Timer.DestroyTimer(scaled);
    CuiGuang.Time.timeScale = 1;
    var completion = new TaskCompletionSource<object>();
    var pool = new ObjectPool<object>(() => completion.Task,1);
    var a = pool.DeQueue();
    Check(await pool.DeQueue() == null,"async pool capacity reserved");
    completion.SetResult(new object());
    var pooled = (await a)!;
    Check(pool.EnQueue(pooled) && !pool.EnQueue(pooled) && (await pool.DeQueue()) == pooled,"pool reuse");
    Timer.DelayCall(0,() => calls++);
    game.Dispose();
    EventMrg.Trigger(1,2,9);
    Check(!ABMrg.IsInitialized && received.Count == 3 && scene.Objects.Count == original, "session cleanup");
    using var fresh = new PlaySession(World.Create(false));
    fresh.Start();
    FrameworkLauncher.ReportStartupProgress(0,"reset");
    Check(!FrameworkLauncher.HotUpdateStarted && progress.Count == 1, "startup reset");
    fresh.Step(.02f);
    Check(calls == 14 && !ABMrg.HasAsset<string>("Hero"),"fresh session isolated");
    Console.WriteLine("PASS  event snapshot / timers / pool / cleanup");
    fresh.Dispose();
    using var demo = new PlaySession(World.Create(false));
    demo.Start(projectRoot: Path.Combine(AppContext.BaseDirectory,"Demo"));
    var plugin = new BackpackDemo();
    plugin.OnLoad(demo.Scene);
    demo.Step(.02f);
    Check(UiManager.GetUi<BackpackWindow>()?.GetGameObject().Raw.Get<HudComponent>()?.Text.Contains("回春丹")==true, "example");
    plugin.OnUnload();
    Console.WriteLine("PASS  sample plugin / window / item text");
    demo.Dispose();

    var videoPath = Path.Combine(db.Folder("Video"),"开场.mp4");
    var streamPath = Path.Combine(db.Folder("StreamingAssets"),"credits.wmv");
    var scriptedVideo = Path.Combine(db.Folder("Cutscenes"),"teaser.mp4");
    File.WriteAllBytes(scriptedVideo,[7,8,9]);
    File.WriteAllBytes(videoPath,[1,2,3]);
    File.WriteAllBytes(streamPath,[4,5,6]);
    File.WriteAllText(Path.Combine(db.Folder("StreamingAssets"),"skip.txt"),"excluded");
    db.Refresh();
    var movieScene = World.Create(false);
    var owner = new GameObject("Opening");
    movieScene.Objects.Add(owner);
    var movie = owner.Add(new VideoPlayerComponent
    {
        File="Assets/Video/开场.mp4", Loop=true, Mute=true, Volume=.2f, PlaybackRate=1.5f, WidthPercent=50
    });
    foreach (var blocked in new[] { videoPath,"../opening.avi","Assets/Video/../Video/开场.mp4",
        "file:///a.avi","https://example.invalid/a.mp4","Assets/FrameWork/Asset/Base/Hero.txt" })
        Check(VideoPlayerComponent.ResolveFile(db.Root,blocked) == null,"reject nonlocal or invalid video");
    Check(VideoPlayerComponent.ResolveFile(db.Root,"credits.wmv") == streamPath,"streaming asset alias");
    Check(VideoPlayerComponent.ResolveFile(db.Root,"Cutscenes/teaser.mp4") == scriptedVideo,"video outside StreamingAssets");
    Check(ProjectAudit.Scan(movieScene,null,db.Root,db.Items.ToArray()).Any(
        row => row.Level == Finding.Link && row.AssetPath == videoPath), "project video dependencies");
    VideoPlayerComponent.ExportVideos(movieScene,db.Root,output);
    Check(File.ReadAllBytes(VideoPlayerComponent.ResolveFile(output,movie.File)!).SequenceEqual(new byte[] { 1,2,3 }) &&
        VideoPlayerComponent.ResolveFile(output,"credits.wmv") != null &&
        VideoPlayerComponent.ResolveFile(output,"Cutscenes/teaser.mp4") != null &&
        !File.Exists(Path.Combine(output,"Assets","StreamingAssets","skip.txt")), "project video export");
    var sceneFile = Path.Combine(output,"Game.cgs");
    SceneFile.Save(movieScene,sceneFile);
    var savedMovie = SceneFile.Load(sceneFile).Objects.Single(x=>x.Name=="Opening").Get<VideoPlayerComponent>();
    Check(savedMovie is { PlayOnStart:true,Loop:true,Mute:true,Volume:.2f,PlaybackRate:1.5f,WidthPercent:50 } &&
        savedMovie.File == movie.File, "video scene roundtrip");
    File.WriteAllBytes(Path.Combine(output,"Assets","Video","teaser.png"),[4,5,6]);
    using var intro = new PlaySession(movieScene);
    intro.Start(projectRoot:output);
    var player = UiObject.Wrap(owner).GetComponent<FrameworkVideoPlayer>()!;
    var opening = movie.Playback!;
    Check(player.IsPlaying && player.IsLooping && player.InitialSource == movie.File, "framework video on start");
    int completed=0, failed=0;
    player.OnError += _ => failed++;
    player.OnCompleted += () => completed++;
    player.Play("https://example.invalid/test.mp4");
    Check(failed == 1 && movie.Playback == opening, "invalid source keeps last playback");
    player.Play("credits.wmv");
    opening.Ended();
    Check(completed == 0 && player.IsPlaying, "ignore stale decoder callbacks");
    var credits = player.Player.Playback!;
    player.SetTimeMs(4500);
    credits.Opened(320,240,3);
    Check(credits.TryGetSeek(out var destination) && destination == 3 && player.IsPrepared, "seek before prepared");
    var cloneMovie = (VideoPlayerComponent)movie.Clone();
    Check(!cloneMovie.IsPlaying && cloneMovie.File == movie.File,"clone does not inherit playback or callbacks");
    credits.Ended();
    Check(completed == 1 && !player.IsPlaying, "video completion");
    var playButton = new HudComponent { Kind=HudKind.Button, Target=owner.Name, Click=GameAction.PlayVideo };
    intro.Act(playButton.Click,playButton.Target,movieScene.Objects[0]);
    Check(player.IsPlaying && player.CurrentSource == movie.File, "play video action");
    intro.Act(GameAction.PauseVideo,"",owner);
    Check(!player.IsPlaying && movie.Playback != null, "pause video action");
    intro.Act(GameAction.ResumeVideo,owner.Name,owner);
    Check(player.IsPlaying, "resume video action");
    intro.Act(GameAction.StopVideo,"",owner);
    Check(!player.IsPlaying && movie.Playback == null, "stop video action");
    const string teaserPath = "Assets/Cutscenes/teaser.mp4";
    using (File.Open(Path.Combine(output,teaserPath),FileMode.Open,FileAccess.Read,FileShare.None))
    {
        var teaser = ABMrg.Load<VideoClip>("teaser");
        Check(teaser.name == "teaser" && teaser.AssetPath == teaserPath &&
            ReferenceEquals(teaser,await ABMrg.LoadAsync<VideoClip>(teaserPath)), "video aliases share a lightweight clip");
        Check(UnityEngine.Resources.Load<VideoClip>("Video/teaser.png") == null &&
            ReferenceEquals(UnityEngine.Resources.Load("Cutscenes/teaser"),UnityEngine.Resources.Load<VideoClip>(teaserPath)) &&
            UnityEngine.Resources.LoadAll<VideoClip>("Video").Single().name == "开场", "Resources video type filter");
        player.Play(teaser,isLoop:true);
        Check(!ABMrg.ReleaseAsset<VideoClip>(teaserPath) && ABMrg.ReleaseAsset<VideoClip>("teaser") &&
            player.CurrentSource == teaserPath && player.IsLooping, "play loaded video after releasing cache");
    }
    Check(ABMrg.Load<byte[]>(teaserPath).SequenceEqual(new byte[] { 7,8,9 }) &&
        ABMrg.ReleaseAsset<byte[]>(teaserPath), "video raw byte access");
    player.Stop();
    var newPlayer = new UiObject("another clip").AddComponent<FrameworkVideoPlayer>();
    newPlayer.Play("credits.wmv");
    intro.Step(.02f);
    Check(newPlayer.CurrentSource == "credits.wmv","script-created player");
    movie.File="Assets/Video/missing.mp4";
    await Expect<FileNotFoundException>(() =>
    {
        VideoPlayerComponent.ExportVideos(movieScene,db.Root,Path.Combine(temp.FullName,"invalid"));
        return Task.CompletedTask;
    });
    Console.WriteLine("PASS  video path restrictions / staging / scene roundtrip / script playback");
    using var detachedStream = ABMrg.LoadStream(teaserPath);
    var detachedOwner = new GameObject("pending stream");
    movieScene.Objects.Add(detachedOwner);
    var detached = detachedOwner.Add(new VideoPlayerComponent { Enabled=false });
    detached.Play(detachedStream);
    intro.Step(.01f);
    Check(detachedStream.CanRead,"disabled owner keeps pending stream");
    movieScene.Objects.Remove(detachedOwner);
    intro.Step(.01f);
    Check(!detachedStream.CanRead && detached.Playback == null,"removed owner releases unbound stream");
    using var lastStream = ABMrg.LoadStream(teaserPath);
    using var replacedStream = ABMrg.LoadStream(teaserPath);
    player.Play(replacedStream);
    player.Play(lastStream);
    Check(!replacedStream.CanRead && lastStream.CanRead,"replace pending video stream");
    intro.Dispose();
    Check(!lastStream.CanRead && movie.Playback == null,"session cleanup before first video frame");
    Console.WriteLine("PASS  release pending video streams on detach / replace / session shutdown");
    ExportChecks.Run(temp.FullName);
    await ProjectAssetChecks.Run(temp.FullName);
}
finally { temp.Delete(true); }

[ActorInfo("Models","Hero")]
sealed class Hero : Actor
{
    public List<string> Calls { get; } = [];
    public override void Awake() => Calls.Add("awake");
    public override void Start() => Calls.Add("start");
    public override void OnEnable() => Calls.Add("enable");
    public override void OnDisable() => Calls.Add("disable");
    public override void FixedUpdate(float dt) => Calls.Add("fixed");
    public override void Update(float dt) => Calls.Add("update");
    public override void LateUpdate() => Calls.Add("late");
    public override void OnDestroy() => Calls.Add("destroy");
    public override void OnTriggerEnter() => Calls.Add("trigger");
}
[ActorInfo("Ui","Bag"), UiMode(Mode.Normal,AutoDestroyDelaySeconds=.06f)]
sealed class Bag : UiActor
{
    public string? Arg;
    public int Opens;
    public override void Open(object[] args) { Arg = args.FirstOrDefault() as string; Opens++; }
}
[ActorInfo("Ui","UiRoot")]
sealed class UiRoot : UiActor { }
[ActorInfo("Ui","Bag"), UiMode(Mode.Popup,Permanent=true, AutoDestroyDelaySeconds=0)]
sealed class Overlay : UiActor { }
[ActorInfo("Models","Missing")]
sealed class Broken : Actor { }

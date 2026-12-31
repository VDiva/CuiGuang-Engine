using CuiGuang.Core;
using CuiGuang.Core.Navigation;
using CuiGuang.Runtime;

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

var temp = Directory.CreateTempSubdirectory("CuiGuang-Content-");
try
{
    var db = ProjectDatabase.Create(Path.Combine(temp.FullName, "Project"));
    var assets = db.AssetRoot;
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
    var addresses = RuntimeAssets.InspectAssets(db.Root);
    Check(addresses.Count == 8 && addresses.Any(x => x.Id == id), "only allowlisted business assets");
    var output = Path.Combine(temp.FullName,"Player");
    RuntimeAssets.ExportAssets(db.Root,output);
    Check(RuntimeAssets.InspectAssets(output).SequenceEqual(addresses),"export preserves GUIDs");
    Check(!File.Exists(Path.Combine(output,"Assets/Base/NoExport.cs")), "no script sources");
    var scene = World.Create(false);
    using var game = new PlaySession(scene);
    game.Start(projectRoot: output);
    int original = scene.Objects.Count;
    Check(Resources.Load<PrefabAsset>("Hero") != null && Resources.Load<string>("hero")=="配置" &&
        Resources.Load<string>("Twin")==null,"typed aliases and ambiguous names");
    Check(Resources.Load<string>("../Base/Hero.txt")==null,"path escape");
    Check(Resources.Load<string>("Base/ConfigData.json")!.Contains("1.2"), "configuration file");
    var table = Resources.Load<TableAsset>("Items")!;
    Check(table.Rows.Count != 0 && ReferenceEquals(Tool.LoadXlsxAsset<TableAsset>("Items"),table)
          && table.Rows[0].Id=="potion", "typed table and shared cache");
    var rows = new[] { (Key:"b", No:4), (Key:"a", No:8), (Key:"a", No:5) };
    var byKey = new XlsxData<string,(string Key,int No)>(row => row.Key,rows);
    Check(byKey.ByKeyGetValue("a").No == 8 && byKey.ByKeyGetValues("a")?.Count == 2 &&
        byKey.ByKeyGetValues("c") == null, "typed one-key groups");
    var byPair = new XlsxData<string,int,(string Key,int No)>(row => row.Key,row => row.No,rows);
    Check(byPair.ByKeyGetValue("a",5) == rows[2],"typed composite lookup");
    await Expect<ArgumentException>(() => Task.FromResult(
        new XlsxData<string,int,(string Key,int No)>(row => row.Key,row => row.No,[rows[0],rows[0]])));
    Check(Resources.Load<string>("A/Twin.txt") == "one" && Resources.Load<string>("B/Twin.txt") == "two","full aliases");
    var prefab = Resources.Load<PrefabAsset>("Hero")!;
    Check(ReferenceEquals(prefab,Resources.Load<PrefabAsset>(id)), "prefab path and GUID share a cache slot");
    var obj = prefab.Instantiate(scene);
    var other = prefab.Instantiate(scene,obj);
    Check(scene.Objects.Count == original + 4 && obj.Children.Any(o=>o.Name=="Hand"), "clone and nested instances");
    Check(scene.RemoveTree(obj) && !scene.RemoveTree(obj) && !scene.Objects.Contains(other) && scene.Objects.Count==original,
        "subtree release");
    Console.WriteLine("PASS  typed aliases, cached data, tables, prefabs, nested instances and assets export");

    var wall = new GameObject("Wall") { Position = new(0,1,0) };
    wall.Add(new ColliderComponent { Static = true, Size = new(.02f,2,8) });
    scene.Objects.Add(wall);
    var grid = PathfindingSystem.DefaultGrid;
    var query = new PathQuery(new(-2.25f,1,0),new(2.25f,1,0));
    var ground = await PathfindingSystem.FindPathAsync(grid,query);
    Check(ground.IsSuccess && ground.VisitedNodes > 0 && ground.Waypoints.Any(p => Math.Abs(p.Z) > 4),
        "ground detour around sub-cell wall");
    var air = await PathfindingSystem.FindFlightPathAsync(query.Start,query.End,altitudeOffset:3);
    Check(air.IsSuccess && air.VisitedNodes == 0 && air.Waypoints[0].Y == 4,"air visibility");
    var drone = PathfindingSystem.FindFlightPath3DSync(query.Start,query.End);
    Check(drone.IsSuccess && drone.Waypoints.Any(p => p.Y < 0 || p.Y > 2) &&
        drone.TotalCost < ground.TotalCost,"3D flight");
    scene.Objects.Remove(wall);
    var batch = await PathfindingSystem.FindPathsBatchAsync(grid,[query,query]);
    Check(batch.All(result => result.TotalCost == ground.TotalCost) &&
        PathfindingSystem.FindPathSync(query.Start,query.End).VisitedNodes == 0, "navigation snapshot / batch");
    await Expect<OperationCanceledException>(() => PathfindingSystem.FindPathAsync(grid,query,new CancellationToken(true)));
    Console.WriteLine("PASS  8/26-way navigation / occlusion / altitude / batch / cancellation");
    game.Dispose();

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
        "file:///a.avi","https://example.invalid/a.mp4","Assets/Base/Hero.txt" })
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
    var player = movie;
    var opening = movie.Playback!;
    Check(player.IsPlaying && player.IsLooping && player.InitialSource == movie.File, "video on start");
    int completed=0, failed=0;
    player.OnError += _ => failed++;
    player.OnCompleted += () => completed++;
    player.Play("https://example.invalid/test.mp4");
    Check(failed == 1 && movie.Playback == opening, "invalid source keeps last playback");
    player.Play("credits.wmv");
    opening.Ended();
    Check(completed == 0 && player.IsPlaying, "ignore stale decoder callbacks");
    var credits = player.Playback!;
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
    Check(Resources.Load<byte[]>(teaserPath)!.SequenceEqual(new byte[] {7,8,9}), "video raw byte access");
    player.Stop();
    var another = new GameObject("another clip");
    movieScene.AddObject(another);
    var newPlayer = another.AddComponent<VideoPlayerComponent>()!;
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
    using var detachedStream = Resources.OpenStream(teaserPath);
    var detachedOwner = new GameObject("pending stream");
    movieScene.Objects.Add(detachedOwner);
    var detached = detachedOwner.Add(new VideoPlayerComponent { Enabled=false });
    detached.Play(detachedStream);
    intro.Step(.01f);
    Check(detachedStream.CanRead,"disabled owner keeps pending stream");
    movieScene.Objects.Remove(detachedOwner);
    intro.Step(.01f);
    Check(!detachedStream.CanRead && detached.Playback == null,"removed owner releases unbound stream");
    using var lastStream = Resources.OpenStream(teaserPath);
    using var replacedStream = Resources.OpenStream(teaserPath);
    player.Play(replacedStream);
    player.Play(lastStream);
    Check(!replacedStream.CanRead && lastStream.CanRead,"replace pending video stream");
    intro.Dispose();
    Check(!lastStream.CanRead && movie.Playback == null,"session cleanup before first video frame");
    Console.WriteLine("PASS  release pending video streams on detach / replace / session shutdown");
    ExportChecks.Run(temp.FullName);
    ProjectAssetChecks.Run(temp.FullName);
    ResourceCacheChecks.Run(temp.FullName);
    UiManagerChecks.Run(temp.FullName);
    UiScriptChecks.Run(temp.FullName);
    UiTransitionChecks.Run(temp.FullName);
}
finally { temp.Delete(true); }

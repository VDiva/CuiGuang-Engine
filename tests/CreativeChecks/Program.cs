using System.Numerics;
using CuiGuang.Core;

static void Check(bool valid, string test)
{
    if (!valid) throw new InvalidOperationException(test);
}

static void Near(float a, float b, string test) => Check(MathF.Abs(a - b) < .0001f, $"{test}   {a} != {b}");

static void Reject<T>(Action op, string test) where T : Exception
{
    try { op(); }
    catch (T) { return; }
    throw new InvalidOperationException(test);
}

static void Curves()
{
    var curve = new AnimationCurve();
    Near(curve.At(1, 42), 42, "empty");
    curve.Put(new(2, 8));
    curve.Put(new(0, 0));
    Near(curve.At(-1), 0, "clamp left");
    Near(curve.At(3), 8, "clamp right");
    Near(curve.At(.5f), 1.25f, "smooth");
    curve.Put(new(0, 0, CurveMode.Linear));
    Near(curve.At(.5f), 2, "linear");
    curve.Put(new(0, 0, CurveMode.Hold));
    Near(curve.At(1.9999f), 0, "hold");
    Near(curve.At(2), 8, "hold boundary");
    curve.Put(new(0, 0, CurveMode.Hermite, OutSlope: 4));
    curve.Put(new(2, 8, InSlope: 4));
    Near(curve.At(.5f), 2, "tangents in units per second");
    curve.Put(new(1, 3)); curve.Put(new(1, 4));
    Check(curve.Keys.Count == 3 && curve.At(1) == 4, "replace existing key");
    Reject<ArgumentOutOfRangeException>(() => curve.Put(new(float.NaN, 1)), "NaN time");
    Reject<ArgumentOutOfRangeException>(() => curve.Put(new(1, float.PositiveInfinity)), "Infinite value");
    Console.WriteLine("PASS  Curves, tangents, order, bounds");
}

static void Timeline()
{
    var scene = World.Create(false);
    var obj = World.Primitive("球体"); scene.Objects.Add(obj);
    obj.Position = new(4, 1, 0);
    var seq = obj.Add(new TimelineComponent { Duration = 1, Loop = false });
    seq.Capture(obj, 0);
    seq.Track(TrackChannel.PositionY).Put(new(1, 3));
    seq.Track(TrackChannel.Yaw).Put(new(1, 180));
    seq.Track(TrackChannel.ScaleZ).Put(new(1, 2));
    using var game = new PlaySession(scene);
    game.Start();
    for (int i = 0; i < 5; i++) game.Step(.1f);
    Near(obj.Position.Y, 2, "runtime position"); Near(obj.Rotation.Y, 90, "runtime yaw");
    Near(obj.Scale.Z, 1.5f, "runtime scale");
    for (int i = 0; i < 10; i++) game.Step(.1f);
    Near(obj.Position.Y, 3, "stop after duration");
    seq.Loop = true; seq.Update(obj, .5f);
    Near(obj.Position.Y, 2, "loop playback");
    var copy = scene.Clone().Objects[^1].Get<TimelineComponent>()!;
    copy.Track(TrackChannel.Yaw).Keys.Clear();
    Check(seq.Track(TrackChannel.Yaw).Keys.Count == 2, "undo isolation");
    Console.WriteLine("PASS  Timeline playback, loops, clone isolation");
}

static void Cameras()
{
    var scene = World.Create(false);
    var obj = World.Primitive("球体"); scene.Objects.Add(obj);
    obj.Position = new(2, 1, -3);
    var camera = scene.Objects.Single(o => o.Source == World.Camera);
    var seq = camera.Add(new TimelineComponent { Duration = 4, Rig = CameraRig.Orbit, Offset = new(0, 1, 3), Target = obj.Name });
    seq.Sample(camera, 1, scene);
    Near(Vector3.Distance(camera.Position, new(5, 2, -3)), 0, "quarter orbit");
    var lens = new FlyCamera(); lens.Match(camera);
    Near(Vector3.Dot(lens.Forward, Vector3.Normalize(obj.Position - camera.Position)), 1, "lens direction");
    seq.Rig = CameraRig.Follow; obj.Position = new(-4, 1, -6);
    seq.Sample(camera, 2, scene);
    Near(Vector3.Distance(camera.Position, obj.Position + seq.Offset), 0, "follow");
    seq.Rig = CameraRig.Aim; var before = camera.Position;
    obj.Position = new(7, 8, 9);
    seq.Sample(camera, 3, scene); lens.Match(camera);
    Near(Vector3.Dot(lens.Forward, Vector3.Normalize(obj.Position - camera.Position)), 1, "aim");
    Check(before == camera.Position, "aim only");
    seq.Target = "missing"; seq.Sample(camera, 4, scene);
    Check(before == camera.Position, "missing target");

    // The camera is first in the scene and the target animates later in the same frame.
    // A pre-physics-only rig would retain the previous target position on both of these steps.
    seq.Target = obj.Name; seq.Rig = CameraRig.Follow;
    var slide = obj.Add(new TimelineComponent { Duration = 1 });
    slide.Track(TrackChannel.PositionX).Put(new(0, 0, CurveMode.Linear));
    slide.Track(TrackChannel.PositionX).Put(new(1, 10));
    using var game = new PlaySession(scene);
    game.Start(); game.Step(.1f);
    Near(obj.Position.X, 1, "target advanced on this frame");
    Near(Vector3.Distance(camera.Position, obj.Position + seq.Offset), 0, "follow after target moved");
    seq.Rig = CameraRig.Orbit;
    game.Step(.1f); lens.Match(camera);
    Near(obj.Position.X, 2, "target moved a second time");
    var offset = Vector3.Transform(seq.Offset, Matrix4x4.CreateRotationY(.2f / seq.Duration * MathF.Tau));
    Near(Vector3.Distance(camera.Position, obj.Position + offset), 0, "orbit after target moved without double clock");
    Near(Vector3.Dot(lens.Forward, Vector3.Normalize(obj.Position - camera.Position)), 1, "aim after late orbit");
    Console.WriteLine("PASS  Camera aim, follow, orbit, projections and same-frame target motion");
}

static void MaterialGraphs()
{
    var graph = SurfaceGraph.Create();
    graph.Nodes[2].Frequency = 2;
    var map = graph.Bake(2);
    Check(map.Valid && map.Bgra.SequenceEqual(new byte[]
        { 108, 100, 34, 255, 117, 185, 244, 255, 117, 185, 244, 255, 108, 100, 34, 255 }), "checker BGRA order");
    var copy = graph.Copy();
    foreach (var kind in Enum.GetValues<SurfaceNodeKind>())
    {
        copy.Nodes[2].Kind = kind;
        var a = copy.Bake(32);
        Check(a.Valid && a.Bgra.SequenceEqual(copy.Bake(32).Bgra), "deterministic " + kind);
    }
    Check(graph.Nodes[2].Kind == SurfaceNodeKind.Checker, "graph copy");
    copy.Nodes[2].A = 3;
    Reject<InvalidDataException>(() => copy.Bake(), "cycle not detected");
    copy.Nodes[2].A = 1; copy.Remove(1);
    Reject<InvalidDataException>(() => copy.Bake(), "missing input");
    Reject<ArgumentOutOfRangeException>(() => graph.Bake(9999), "unbounded bake");
    var prior = new MaterialSlot { Normal = map, Tint = Vector4.Zero };
    var slot = graph.BuildSlot(prior);
    Check(slot.Tint == Vector4.One && prior.Tint == Vector4.Zero && slot.Normal == map && slot.Albedo?.Width == 256,
        "preserve normal and old slot");
    Console.WriteLine("PASS  Material graph, BGRA bake, topology, safety");
}

static void RoundTrip()
{
    var scene = World.Create(false);
    var target = scene.Objects[^1];
    var seq = target.Add(new TimelineComponent());
    seq.Capture(target, 0); seq.Track(TrackChannel.PositionY).Put(new(1, 2));
    var graph = SurfaceGraph.Create();
    target.Add(new MaterialGraphComponent { Graphs = new() { [0] = graph } });
    target.MaterialSlots[0] = graph.BuildSlot(null);
    target.Add(new HudComponent { Kind = HudKind.Button, X = 23.4f, Click = GameAction.Pause, Text = "{state}" });
    string file = Path.Combine(Path.GetTempPath(), $"CuiGuang-Creative-{Guid.NewGuid():N}.cgs");
    try
    {
        SceneFile.Save(scene, file);
        var opened = SceneFile.Load(file);
        var obj = opened.Objects[^1];
        Near(obj.Get<TimelineComponent>()!.Track(TrackChannel.PositionY).At(.5f), 1, "restored timeline");
        var authored = obj.Get<MaterialGraphComponent>()!.Graphs[0];
        Check(authored.Bake().Bgra.SequenceEqual(obj.MaterialSlots[0].Albedo!.Bgra), "authored and baked surface");
        Check(authored.Nodes[0].Position == graph.Nodes[0].Position, "layout round trip");
        var hud = obj.Get<HudComponent>()!;
        Check(hud.Text == "{state}" && hud.X == 23.4f, "HUD fields");
        using var game = new PlaySession(opened);
        game.Start(); game.Act(hud.Click, hud.Target, obj);
        Check(game.Paused, "button action");
    }
    finally { File.Delete(file); }
    Console.WriteLine("PASS  CGS scene round trip and HUD action");
}

static void Assets()
{
    string root = Path.Combine(Path.GetTempPath(), $"CuiGuang-Sources-{Guid.NewGuid():N}");
    try
    {
        var project = ProjectDatabase.Create(root);
        string PathFor(string file) => Path.Combine(project.AssetRoot, file);
        var scene = World.Create(false);
        var target = World.Primitive("球体"); scene.Objects.Add(target);
        var camera = scene.Objects.Single(o => o.Source == World.Camera);
        var follow = camera.Add(new CameraFollowComponent());
        var clip = new TimelineComponent { Duration = 3, Loop = false };
        clip.Track(TrackChannel.PositionY).Put(new(0, 4));
        var rig = new TimelineComponent { Rig = CameraRig.Orbit, Target = target.Name, Offset = new(0, 2, 4) };
        string seq = PathFor("跳跃.cgtimeline");
        new TimelineAsset(clip, rig).Save(seq);
        var timeline = TimelineAsset.Load(seq);
        var attach = timeline.Prepare(scene, target);
        Check(follow.Enabled && target.Get<TimelineComponent>() == null, "prepare leaves scene intact");
        attach();
        Check(!follow.Enabled && camera.Get<TimelineComponent>()?.Offset == rig.Offset, "bind camera track");
        var applied = target.Get<TimelineComponent>()!;
        Check(applied.Duration == 3 && !applied.Loop && applied.Track(TrackChannel.PositionY).At(2) == 4, "timeline asset");
        timeline.Subject!.Tracks.Clear();
        Check(applied.Tracks.Count == 1, "detached transform curves");
        clip.Track(TrackChannel.PositionY).Keys.Add(new(0, 5));
        Reject<InvalidDataException>(() => new TimelineAsset(clip).Save(seq), "duplicate key");
        Check(TimelineAsset.Load(seq).Subject!.Tracks.Count == 1, "failed save kept source");
        string ui = PathFor("暂停.cgui");
        new HudAsset([new() { Kind = HudKind.Button, Text = "暂停", Click = GameAction.Pause }, new() { X = 44 }]).Save(ui);
        var hud = HudAsset.Load(ui);
        hud.Apply(target); hud.Apply(target);
        hud.Elements[0].Text = "读取后修改";
        Check(target.Components.OfType<HudComponent>().Count() == 2 && target.Get<HudComponent>()?.Text == "暂停"
            && target.Get<TimelineComponent>() == applied, "HUD reapply, component isolation");
        Reject<InvalidDataException>(() => HudAsset.Load(seq), "wrong resource kind");

        string path = PathFor("样本.cgmat");
        var map = new TextureMap("原始贴图", 1, 1, [2, 4, 8, 255]);
        var slot = new MaterialSlot { Normal = map, Albedo = map, Orm = map, Tint = Vector4.One, Tiling = new(3, 5) };
        // Simulate the original gzip schema, including its lack of a Graphs field.
        using (var stream = new System.IO.Compression.GZipStream(File.Create(path), System.IO.Compression.CompressionLevel.Fastest))
            System.Text.Json.JsonSerializer.Serialize(stream, new { Tint = Vector4.One, Metallic = .34f, Roughness = .47f,
                Slots = new Dictionary<int, MaterialSlot> { [0] = slot } }, new System.Text.Json.JsonSerializerOptions { IncludeFields = true });
        var legacy = MaterialAsset.Load(path);
        var uniform = SurfaceGraph.FromSlot(legacy, 0);
        var changed = uniform.BuildSlot(legacy.Slots[0]);
        Check(legacy.Graphs.Count == 0 && uniform.Metallic == .34f && changed.Albedo == legacy.Slots[0].Albedo
            && changed.Normal != null && changed.Orm != null && changed.Tiling == slot.Tiling, "legacy graph preserves imported maps");
        var material = MaterialAsset.Create();
        material.Slots[0].Normal = map;
        material.OriginalAlbedo[0] = map;
        material.Graphs[0].Tiling = new Vector2(4, 3);
        material.Graphs[0].Offset = new Vector2(.15f, .37f);
        material.Slots[0] = material.Graphs[0].BuildSlot(material.Slots[0]);
        material.Save(path); project.Refresh();
        var parent = project.At(path)!;
        material = MaterialAsset.Load(path);
        material.Apply(target, parent.Id);
        var capture = MaterialAsset.Capture(target);
        Check(capture.Graphs[0].Bake().Bgra.SequenceEqual(material.Slots[0].Albedo!.Bgra), "saved source matches bake");
        Check(capture.OriginalAlbedo[0].Bgra.SequenceEqual(map.Bgra) && capture.Slots[0].Offset == new Vector2(.15f, .37f)
            && capture.Slots[0].Tiling == new Vector2(4, 3), "restore original albedo and UV metadata");
        capture.Graphs[0].Nodes.Clear();
        Check(target.Get<MaterialGraphComponent>()?.Graphs[0].Nodes.Count == 3, "material source deep clone");
        string mi = PathFor("变体.cgmi");
        new MaterialInstanceAsset { ParentId = parent.Id, Metallic = .73f, Tint = new(.3f, .8f, .5f, 1) }.Save(mi);
        var variant = MaterialInstanceAsset.Load(mi);
        string moved = project.Move(parent, project.AssetRoot, "重命名.cgmat").Path;
        material.Slots[0].Roughness = .9f; material.Save(moved);
        var resolved = variant.Resolve(project);
        Check(resolved.Slots[0].Metallic == .73f && resolved.Slots[0].Roughness == .9f && resolved.Slots[0].Tint == variant.Tint
            && resolved.Slots[0].Normal!.Bgra.SequenceEqual(map.Bgra), "instance GUID, inherited texture, override precedence");
        Check(MaterialAsset.Load(moved).Slots[0].Metallic != .73f, "instance leaves parent untouched");
        legacy.Apply(target, "plain");
        Check(target.Get<MaterialGraphComponent>() == null, "remove stale graph when switching materials");
        Console.WriteLine("PASS  Timeline, HUD, material source and material instance resources");
    }
    finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
}

Curves(); Timeline(); Cameras(); MaterialGraphs(); RoundTrip(); Assets();

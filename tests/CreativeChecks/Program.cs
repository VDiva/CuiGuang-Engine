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
    SurfaceNodeKind[] legacy = [SurfaceNodeKind.Color, SurfaceNodeKind.Checker, SurfaceNodeKind.Stripe,
        SurfaceNodeKind.Gradient, SurfaceNodeKind.Noise, SurfaceNodeKind.Add, SurfaceNodeKind.Multiply,
        SurfaceNodeKind.Mix, SurfaceNodeKind.Scalar];
    Check(legacy.Select(k => (int)k).SequenceEqual(Enumerable.Range(0, legacy.Length)), "legacy material ordinals");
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
        if (kind.IsPattern())
            Check(!copy.CanDriveEmission(3) && a.Bgra.Where((_, i) => i % 4 == 2).Distinct().Count() > 1, "pattern varies " + kind);
    }
    Check(graph.Nodes[2].Kind == SurfaceNodeKind.Checker, "graph copy");
    copy.Nodes[2].Kind = SurfaceNodeKind.Checker;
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

static void MaterialOperations(ProjectDatabase project)
{
    var graph = SurfaceGraph.Create();
    var a = graph.Nodes[0]; var b = graph.Nodes[1]; var result = graph.Nodes[2];
    a.Rgb = 0xFF0000; b.Rgb = 0x00FF00;
    void Color(SurfaceNodeKind kind, float value, uint rgb)
    {
        result.Kind = kind;
        result.Value = value;
        result.B = kind.InputCount() > 1 ? 2 : 0;
        var pixel = graph.Bake(1).Bgra;
        Check((uint)(pixel[2] << 16 | pixel[1] << 8 | pixel[0]) == rgb, "color operation " + kind);
    }
    Color(SurfaceNodeKind.Hue, 120, 0x00FF00);
    Color(SurfaceNodeKind.Hue, -120, 0x0000FF);
    Color(SurfaceNodeKind.Invert, 0, 0x00FFFF);
    Color(SurfaceNodeKind.Grayscale, 0, 0x363636);
    Color(SurfaceNodeKind.Saturation, 0, 0x363636);
    Color(SurfaceNodeKind.Contrast, 0, 0x808080);
    Color(SurfaceNodeKind.Red, 0, 0xFFFFFF);
    Color(SurfaceNodeKind.Green, 0, 0);
    Color(SurfaceNodeKind.Blue, 0, 0);
    Color(SurfaceNodeKind.Screen, 0, 0xFFFF00);
    Color(SurfaceNodeKind.Overlay, 0, 0xFF0000);
    a.Rgb = 0x8040F0;
    Color(SurfaceNodeKind.Posterize, 2, 0xFF00FF);
    Color(SurfaceNodeKind.Threshold, .5f, 0);

    a.Kind = b.Kind = SurfaceNodeKind.Scalar;
    a.Value = .75f; b.Value = .25f;
    Color(SurfaceNodeKind.Subtract, 0, 0x808080);
    Color(SurfaceNodeKind.Maximum, 0, 0xBFBFBF);
    Color(SurfaceNodeKind.Minimum, 0, 0x404040);
    Color(SurfaceNodeKind.Difference, 0, 0x808080);
    Color(SurfaceNodeKind.Power, 2, 0x8F8F8F);
    result.A = result.Id;
    Reject<InvalidDataException>(graph.Validate, "cycle in unary node");
    result.A = 1;
    graph.EmissionInput = result.Id;
    result.Kind = SurfaceNodeKind.Divide; result.B = 2;
    Near(graph.BuildSlot(null).Emission, 3, "HDR division");
    b.Value = 0;
    Near(graph.BuildSlot(null).Emission, 0, "safe division by zero");

    a.Value = 1;
    result.Kind = SurfaceNodeKind.Mix;
    result.Weight = .25f;
    result.Mask = 1;
    Near(graph.BuildSlot(null).Emission, 0, "constant mask replaces mix weight");
    graph.EmissionInput = 0;
    graph.Nodes.Add(new() { Id = 4, Kind = SurfaceNodeKind.Stripe, Frequency = 1, A = 1, B = 2 });
    graph.Nodes.Add(new() { Id = 5, Kind = SurfaceNodeKind.Invert, A = 4 });
    result.Mask = 5;
    graph.RoughnessInput = 3;
    var map = graph.Bake(2).Bgra;
    Check(map[0] == 255 && map[4] == 0 && !graph.CanDriveEmission(3), "mix uses per-pixel mask through unary operation");
    var material = new MaterialAsset(Vector4.One, 0, 1, new() { [0] = graph.BuildSlot(null) }) { Graphs = new() { [0] = graph } };
    string path = Path.Combine(project.AssetRoot, "遮罩混合.cgmat");
    material.Save(path);
    var loaded = MaterialAsset.Load(path);
    var saved = loaded.Graphs[0];
    Check(saved.Nodes[2].Mask == 5 && saved.Bake(2).Bgra.SequenceEqual(map)
        && loaded.Slots[0].Orm!.Bgra[1] == 255 && loaded.Slots[0].Orm!.Bgra[^3] == 0, "mask and ORM round trip");
    result.Mask = 3;
    Reject<InvalidDataException>(graph.Validate, "cycle via optional mask");
    result.Mask = 99;
    Reject<InvalidDataException>(graph.Validate, "invalid mask source");
    saved.Remove(5);
    Check(saved.Nodes[2].Mask == 0 && saved.CanDriveEmission(3) && saved.Bake(1).Bgra[0] == 191, "restore slider after mask removal");
    Console.WriteLine("PASS  Material patterns, channel math, color grading, mask links and persistence");
}

static void MaterialChannels(ProjectDatabase project)
{
    // Both patterns share their scalar inputs. Only the checker varies down the image.
    var graph = new SurfaceGraph
    {
        Nodes =
        [
            new() { Id = 1, Kind = SurfaceNodeKind.Color, Rgb = 0x123456 },
            new() { Id = 2, Kind = SurfaceNodeKind.Scalar, Value = .2f },
            new() { Id = 3, Kind = SurfaceNodeKind.Scalar, Value = .8f },
            new() { Id = 4, Kind = SurfaceNodeKind.Checker, A = 2, B = 3, Frequency = 2 },
            new() { Id = 5, Kind = SurfaceNodeKind.Stripe, A = 3, B = 2, Frequency = 1 },
            new() { Id = 6, Kind = SurfaceNodeKind.Scalar, Value = 3.25f }
        ],
        Output = 1, MetallicInput = 4, RoughnessInput = 5, EmissionInput = 6,
        Metallic = .37f, Roughness = .69f, Emission = .5f
    };
    var original = new TextureMap("ORM", 1, 1, [7, 13, 127, 163]);
    var slot = graph.BuildSlot(new() { Orm = original });
    Check(slot.Metallic == 1 && slot.Roughness == 1, "procedural channels use unit factors");
    Near(slot.Emission, 3.25f, "HDR scalar emission");
    Check(slot.Albedo!.Bgra.AsSpan(0, 4).SequenceEqual(new byte[] { 0x56, 0x34, 0x12, 255 }),
        "base color uses its own graph root");
    static void CheckOrm(TextureMap map, int x, int y, byte metal, byte rough)
    {
        int offset = (y * map.Width + x) * 4;
        Check(map.Bgra.AsSpan(offset, 4).SequenceEqual(new byte[] { metal, rough, 127, 163 }),
            $"ORM metallic, roughness, original AO and alpha at ({x}, {y})");
    }
    var orm = slot.Orm!;
    Check(orm.Valid && orm.Width >= 256 && orm.Height >= 256, "baked pattern resolution");
    CheckOrm(orm, 0, 0, 51, 204);
    CheckOrm(orm, orm.Width - 1, 0, 204, 51);
    CheckOrm(orm, 0, orm.Height - 1, 204, 204);
    CheckOrm(original, 0, 0, 7, 13);
    var partial = graph.Copy();
    partial.MetallicInput = 0;
    var roughOnly = partial.BuildSlot(slot);
    Near(roughOnly.Metallic, .37f, "restore scalar after disconnecting one mask");
    CheckOrm(roughOnly.Orm!, 0, 0, 7, 204);

    var constant = graph.Copy();
    constant.MetallicInput = 2;
    constant.RoughnessInput = 6;
    constant.Nodes.Add(new() { Id = 7, Kind = SurfaceNodeKind.Multiply, A = 6, B = 3 });
    constant.EmissionInput = 7;
    var uniform = constant.BuildSlot(slot);
    Near(uniform.Metallic, .2f, "scalar metallic");
    Near(uniform.Roughness, 1, "clamped scalar roughness");
    Near(uniform.Emission, 2.6f, "constant expression preserves HDR emission");
    CheckOrm(uniform.Orm!, 0, 0, 255, 255);
    Check(constant.CanDriveEmission(7), "constant expression is a valid emission source");
    constant.Nodes.Single(n => n.Id == 7).B = 5;
    Check(!constant.CanDriveEmission(7), "emission rejects a pattern nested in an expression");

    var invalid = graph.Copy();
    invalid.Nodes.Single(n => n.Id == 4).A = 4;
    Reject<InvalidDataException>(invalid.Validate, "cycle reachable only from metallic");
    invalid = graph.Copy();
    invalid.RoughnessInput = 99;
    Reject<InvalidDataException>(invalid.Validate, "missing roughness root");
    invalid = graph.Copy();
    invalid.EmissionInput = 4;
    Reject<InvalidDataException>(() => invalid.BuildSlot(null), "spatially varying emission");
    invalid = graph.Copy();
    invalid.Nodes.Single(n => n.Id == 6).Value = float.NaN;
    Reject<InvalidDataException>(invalid.Validate, "non-finite scalar");

    string path = Path.Combine(project.AssetRoot, "多通道.cgmat");
    var material = new MaterialAsset(Vector4.One, 0, 1, new() { [0] = slot }) { Graphs = new() { [0] = graph } };
    material.Save(path);
    project.Refresh();
    var loaded = MaterialAsset.Load(path);
    var saved = loaded.Graphs[0];
    Check(saved.MetallicInput == 4 && saved.RoughnessInput == 5 && saved.EmissionInput == 6 &&
        saved.Nodes.Single(n => n.Id == 6).Value == 3.25f, "material channel links and scalar round trip");
    Check(loaded.Slots[0].Orm!.Bgra.SequenceEqual(orm.Bgra), "material ORM round trip");
    saved.Remove(4); saved.Remove(5); saved.Remove(6);
    Check(saved.MetallicInput == 0 && saved.RoughnessInput == 0 && saved.EmissionInput == 0, "remove clears channel links");
    var restored = saved.BuildSlot(loaded.Slots[0]);
    Check(restored.Metallic == .37f && restored.Roughness == .69f && restored.Emission == .5f &&
        restored.Orm!.Bgra.SequenceEqual(original.Bgra), "disconnect after reload restores imported ORM and defaults");
    // Unlinked scene copies must restore their own source maps without reloading the parent asset.
    var scene = World.Create(false);
    var imported = World.Primitive("球体");
    var generated = World.Primitive("立方体");
    scene.Objects.AddRange([imported, generated]);
    material.Apply(imported, "");
    (material with { Slots = new() { [0] = graph.BuildSlot(null) } }).Apply(generated, "");
    string scenePath = Path.ChangeExtension(path, ".cgs");
    SceneFile.Save(scene, scenePath);
    var opened = SceneFile.Load(scenePath);
    static TextureMap? Disconnect(GameObject owner)
    {
        var channels = owner.Get<MaterialGraphComponent>()!.Graphs[0];
        Check(channels.MetallicInput == 4 && channels.RoughnessInput == 5, "scene retains mask links");
        channels.MetallicInput = channels.RoughnessInput = 0;
        return channels.BuildSlot(owner.MaterialSlots[0]).Orm;
    }
    Check(Disconnect(opened.Objects[^2]) is { Width: 1, Height: 1 } source && source.Bgra.SequenceEqual(original.Bgra),
        "scene disconnect restores imported ORM");
    Check(Disconnect(opened.Objects[^1]) == null, "scene disconnect removes generated-only ORM");

    string instancePath = Path.ChangeExtension(path, ".cgmi");
    new MaterialInstanceAsset { ParentId = project.At(path)!.Id, Metallic = .73f, Emission = 0 }.Save(instancePath);
    var resolved = MaterialInstanceAsset.Load(instancePath).Resolve(project);
    Check(resolved.Graphs[0].MetallicInput == 0 && resolved.Graphs[0].RoughnessInput == 5 &&
        resolved.Graphs[0].EmissionInput == 0, "instance disconnects overridden channels only");
    var variant = resolved.Slots[0];
    Check(variant.Metallic == .73f && variant.Emission == 0, "instance overrides scalar and pattern");
    CheckOrm(variant.Orm!, 0, 0, 255, 204);
    CheckOrm(variant.Orm!, variant.Orm!.Width - 1, 0, 255, 51);
    CheckOrm(MaterialAsset.Load(path).Slots[0].Orm!, 0, 0, 51, 204);
    Console.WriteLine("PASS  Material channel graphs, masks, disconnects, validation and instance overrides");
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
        var orbit = World.Primitive("球体");
        orbit.Name = "伴飞物体";
        scene.Objects.Add(orbit);
        new TimelineAsset(clip, rig) { Bindings=[new(orbit.Name,clip)] }.Save(seq);
        var timeline = TimelineAsset.Load(seq);
        orbit.Name = "不匹配";
        Reject<InvalidOperationException>(()=>timeline.Prepare(scene,target),"reject missing extra track");
        orbit.Name = "伴飞物体";
        var attach = timeline.Prepare(scene, target);
        Check(follow.Enabled && target.Get<TimelineComponent>() == null, "prepare leaves scene intact");
        attach();
        Check(!follow.Enabled && camera.Get<TimelineComponent>()?.Offset == rig.Offset, "bind camera track");
        var applied = target.Get<TimelineComponent>()!;
        Check(orbit.Get<TimelineComponent>() is { Duration: 3 } extra && extra!=applied, "independent named track");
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
        MaterialChannels(project);
        MaterialOperations(project);
        AdvancedSurfaces(project);
    }
    finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
}

static void AdvancedSurfaces(ProjectDatabase project)
{
    var input = new TextureMap("采样", 2, 1, [10, 20, 30, 0, 100, 110, 120, 192]);
    var priorMap = new TextureMap("原图", 1, 1, [41, 52, 63, 74]);
    var graph = new SurfaceGraph
    {
        BakeSize = 64, Output = 1, AlphaInput = 2, OcclusionInput = 2, NormalInput = 3,
        EmissionMapInput = 1, EmissionInput = 4, AlphaMode = MaterialAlphaMode.Blend,
        Animation = new(new(.3f, -.7f), .15f, 1, 3, true, 2, .05f),
        Comments = [new("来源", [1, 2])],
        Nodes =
        [
            new() { Id = 1, Kind = SurfaceNodeKind.Texture, Texture = input },
            new() { Id = 2, Kind = SurfaceNodeKind.Texture, Texture = input, SampleAlpha = true },
            new() { Id = 3, Kind = SurfaceNodeKind.Color, Rgb = 0x8080FF, Parameter = "法线颜色" },
            new() { Id = 4, Kind = SurfaceNodeKind.Scalar, Value = 2, Parameter = "强度" }
        ]
    };
    var tiny = graph.Bake(2);
    Check(tiny.Bgra.AsSpan(0, 8).SequenceEqual(input.Bgra), "texture sampling preserves RGB and explicit alpha");
    graph.Nodes[0].UVOffset = new(-.5f, 0);
    Check(graph.Bake(2).Bgra[0] == 100, "wrapped negative UV offset");
    graph.Nodes[0].UVOffset = default;
    var prior = new MaterialSlot { Albedo = priorMap, Orm = priorMap, Normal = priorMap, EmissionMap = priorMap };
    var baked = graph.BuildSlot(prior);
    Check(baked.Albedo is { Width: 64 } && baked.AlphaMode == MaterialAlphaMode.Blend && baked.Animation == graph.Animation,
        "configurable bake size and dynamic settings");
    Check(baked.Normal!.Bgra.AsSpan(0, 4).SequenceEqual(new byte[] { 255, 128, 128, 255 })
        && baked.Emission == 2 && baked.EmissionMap!.Bgra[0] == baked.Albedo!.Bgra[0], "normal and independent emissive RGB");
    Check(baked.Orm!.Bgra[0] == 41 && baked.Orm.Bgra[1] == 52 && baked.Orm.Bgra[2] == baked.Albedo!.Bgra[3]
        && baked.Orm.Bgra[3] == 74, "AO mask leaves other packed channels untouched");
    var copy = graph.Copy();
    copy.BakeSize = 2048;
    copy.Validate();
    copy.BakeSize = 2049;
    Reject<InvalidDataException>(copy.Validate, "unsupported bake size");
    copy = graph.Copy();
    copy.Comments[0].Members[0] = 2;
    Check(graph.Comments[0].Members[0] == 1, "comment membership is independent in clones");
    Reject<InvalidDataException>(copy.Validate, "duplicate comment membership");
    copy = graph.Copy();
    copy.Nodes[2].Parameter = "强度";
    Reject<InvalidDataException>(copy.Validate, "duplicate parameter names");
    copy = graph.Copy();
    copy.Nodes[0].UVScale = new(float.PositiveInfinity, 1);
    Reject<InvalidDataException>(copy.Validate, "invalid texture transform");
    copy = graph.Copy();
    copy.RestoreAlbedo(0xFFFFFF, new(23, 40));
    var restored = copy.BuildSlot(prior);
    Check(copy.Nodes.Count == 5 && copy.Output == 5 && copy.NormalInput == 3 && copy.AlphaInput == 2
        && copy.EmissionMapInput == 1 && restored.Albedo!.Bgra[0] == 41 && graph.Output == 1, "restore only base color");
    var material = new MaterialAsset(Vector4.One, 0, 1, new() { [0] = baked, [1] = baked.Clone() })
    {
        Graphs = new() { [0] = graph, [1] = graph.Copy() }, OriginalAlbedo = new() { [0] = priorMap, [1] = priorMap }
    };
    string path = Path.Combine(project.AssetRoot, "贴图多槽.cgmat");
    material.Save(path);
    project.Refresh();
    var parent = MaterialAsset.Load(path);
    var variant = new MaterialInstanceAsset { ParentId = project.At(path)!.Id, Metallic = .15f }
        .WithSlot(1, new() { Metallic = .9f, Scalars = new() { ["强度"] = 3.5f }, Colors = new() { ["法线颜色"] = 0xFF8000 } });
    string instancePath = Path.ChangeExtension(path, ".cgmi");
    variant.Save(instancePath);
    var resolved = MaterialInstanceAsset.Load(instancePath).ResolveFrom(parent);
    Check(resolved.Slots[0].Metallic == .15f && resolved.Slots[1].Metallic == .9f && resolved.Slots[1].Emission == 3.5f
        && resolved.Slots[0].Emission == 2 && resolved.Slots[1].Normal!.Bgra[0] == 0
        && parent.Slots[1].Normal!.Bgra[0] == 255 && parent.Graphs[1].Nodes[3].Value == 2, "slot and named overrides isolate cached parent");
    var inherited = variant.WithSlot(1, new()).Resolve(project);
    Check(inherited.Slots[1].Metallic == .15f && inherited.Slots[1].Emission == 2, "reset overrides inherits global then parent");
    Reject<InvalidDataException>(() => variant.WithSlot(0, new() { Roughness = float.NaN }).ResolveFrom(parent),
        "non-finite instance data");
    var saved = parent.Graphs[0];
    Check(saved.Comments.Single().Members.SequenceEqual(new[] { 1, 2 }), "comment group round trip");
    Check(saved.BakeSize == 64 && saved.Animation == graph.Animation && saved.Nodes[0].Texture!.Bgra.SequenceEqual(input.Bgra),
        "sampled images and animation round trip");
    saved.Remove(1); saved.Remove(2); saved.Remove(3);
    Check(saved.Comments.Count == 0, "last member removes comment");
    saved.Output = 4;
    restored = saved.BuildSlot(parent.Slots[0]);
    Check(restored.Normal!.Bgra.SequenceEqual(priorMap.Bgra) && restored.EmissionMap!.Bgra.SequenceEqual(priorMap.Bgra)
        && restored.Orm!.Bgra.SequenceEqual(priorMap.Bgra) && saved.AlphaInput == 0, "disconnect restores all original channels");
    Console.WriteLine("PASS  Texture sampling, AO, normals, alpha, emission, dynamic controls and per-slot graph parameters");
}

Curves(); Timeline(); Cameras(); MaterialGraphs(); RoundTrip(); Assets(); ShaderChecks.Run(); SurfaceAuthoringChecks.Run();

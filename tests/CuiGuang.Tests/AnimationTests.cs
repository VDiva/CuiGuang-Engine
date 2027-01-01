using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using CuiGuang.Core;

public static class AnimationTests
{
    // Three synthetic 1x1 PNG texels (normal, metallic/roughness, and occlusion).
    static readonly string[] Pixels = [
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXY2ho+P8fAAaCAv+ce/dzAAAAAElFTkSuQmCC",
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXY2BIvvcfAAPpAkGOxfpRAAAAAElFTkSuQmCC",
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAANSURBVBhXYzBnYPgPAAHgATe7A1P5AAAAAElFTkSuQmCC"
    ];

    static (byte[]?, int, int) Decode(ReadOnlyMemory<byte> content)
    {
        byte[] bgra = Array.IndexOf(Pixels, Convert.ToBase64String(content.Span)) switch
        {
            0 => [255, 128, 128, 255],
            1 => [222, 99, 0, 255],
            2 => [0, 0, 55, 255],
            _ => throw new InvalidDataException("Unknown test image")
        };
        return (bgra, 1, 1);
    }

    static void Check(bool value, string reason)
    {
        if (!value) throw new InvalidOperationException(reason);
    }

    // Two triangles, two bones and two animation tracks. The first mesh is skinned,
    // the second follows a rigid node. Nothing is read from an external library.
    internal static string Model(string dir, int triangleCopies = 1, bool includeNormals = true)
    {
        var binary = new MemoryStream();
        List<object> views = [], accessors = [];
        int Accessor(byte[] bytes, string type, int count, int componentType = 5126, float[]? min = null, float[]? max = null)
        {
            // Only the per-vertex attributes have three elements. The benchmark
            // repeats them to exercise the same two tracks on a high-poly mesh.
            if (triangleCopies > 1 && count == 3)
            {
                var repeated = new byte[checked(bytes.Length * triangleCopies)];
                for (int i = 0; i < repeated.Length; i += bytes.Length) bytes.CopyTo(repeated, i);
                bytes = repeated;
                count *= triangleCopies;
            }
            while (binary.Length % 4 != 0) binary.WriteByte(0);
            int offset = (int)binary.Length;
            binary.Write(bytes);
            int index = views.Count;
            views.Add(new { buffer = 0, byteOffset = offset, byteLength = bytes.Length });
            accessors.Add(new { bufferView = index, type, count, componentType, min, max });
            return index;
        }
        static byte[] Floats(params float[] numbers) => MemoryMarshal.AsBytes(numbers.AsSpan()).ToArray();
        int positions = Accessor(Floats(0, 0, 0, 1, 0, 0, 0, 1, 0), "VEC3", 3, min: [0, 0, 0], max: [1, 1, 0]);
        int? normals = includeNormals ? Accessor(Floats(0, 0, 1, 0, 0, 1, 0, 0, 1), "VEC3", 3) : null;
        int uvs = Accessor(Floats(0, 0, 1, 0, 0, 1), "VEC2", 3);
        int joints = Accessor([0, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0], "VEC4", 3, 5121);
        int weights = Accessor(Floats(1, 0, 0, 0, .5f, .5f, 0, 0, 1, 0, 0, 0), "VEC4", 3);
        Matrix4x4[] bind = [Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, -1, 0)];
        int inverseBind = Accessor(MemoryMarshal.AsBytes(bind.AsSpan()).ToArray(), "MAT4", 2);
        int time = Accessor(Floats(0, 1), "SCALAR", 2, min: [0], max: [1]);
        int left = Accessor(Floats(0, 1, 0, 2, 1, 0), "VEC3", 2);
        int up = Accessor(Floats(0, 1, 0, 0, 3, 0), "VEC3", 2);
        int rigid = Accessor(Floats(0, 3, 0, 0, 5, 0), "VEC3", 2);
        object Animation(string name, int output) => new
        {
            name,
            samplers = new[] { new { input = time, output }, new { input = time, output = rigid } },
            channels = new[] {
                new { sampler = 0, target = new { node = 1, path = "translation" } },
                new { sampler = 1, target = new { node = 3, path = "translation" } }
            }
        };
        var model = new
        {
            asset = new { version = "2.0" }, scene = 0, scenes = new[] { new { nodes = new[] { 0, 2, 3 } } },
            nodes = new object[] {
                new { name = "Base", children = new[] { 1 } },
                new { name = "Tip", translation = new[] { 0, 1, 0 } },
                new { name = "Skin", mesh = 0, skin = 0 },
                new { name = "Rigid", mesh = 1, translation = new[] { 0, 3, 0 } }
            },
            skins = new[] { new { inverseBindMatrices = inverseBind, skeleton = 0, joints = new[] { 0, 1 } } },
            meshes = new object[] {
                new { primitives = new[] { new { material = 0, attributes = new { POSITION = positions, NORMAL = normals,
                    TEXCOORD_0 = uvs, JOINTS_0 = joints, WEIGHTS_0 = weights } } } },
                new { primitives = new[] { new { attributes = new { POSITION = positions, NORMAL = normals } } } }
            },
            images = Pixels.Select(data => new { uri = "data:image/png;base64," + data }),
            textures = Pixels.Select((_, source) => new { source }),
            materials = new[] { new {
                name = "mat", normalTexture = new { index = 0, scale = .65f }, occlusionTexture = new { index = 2, strength = .5f },
                pbrMetallicRoughness = new { roughnessFactor = .45f, metallicFactor = .7f, metallicRoughnessTexture = new { index = 1 } }
            } },
            animations = new[] { Animation("Lean", left), Animation("Stretch", up) },
            buffers = new[] { new { byteLength = binary.Length, uri = "data:application/octet-stream;base64," + Convert.ToBase64String(binary.ToArray()) } },
            bufferViews = views, accessors
        };
        string path = Path.Combine(dir, "rig.gltf");
        File.WriteAllText(path, JsonSerializer.Serialize(model, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        }));
        return path;
    }

    static void CheckClipExport(string path)
    {
        var model = SharpGLTF.Schema2.ModelRoot.Load(path);
        model.Extras = new System.Text.Json.Nodes.JsonObject { ["cuiguangFps"] = 24, ["cuiguangFbxHash"] = "original" };
        var animation = model.LogicalAnimations[1];
        var rigid = model.LogicalNodes[3];
        animation.CreateScaleChannel(rigid, new Dictionary<float, Vector3>
            { [.375f] = Vector3.One, [.5f] = new(2, 1, 1), [.625f] = new(3, 1, 1) }, false);
        animation.CreateRotationChannel(rigid, new Dictionary<float, Quaternion>
            { [0] = Quaternion.Identity, [1] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2) }, true);
        animation.CreateTranslationChannel(model.LogicalNodes[0], new Dictionary<float, (Vector3, Vector3, Vector3)>
            { [0] = (default, Vector3.Zero, Vector3.UnitY), [1] = (Vector3.UnitX, Vector3.UnitZ, default) });

        var bytes = ModelClipExporter.Trim(model, 1, .25f, .75f, "伸展中段");
        var exported = SharpGLTF.Schema2.ModelRoot.ParseGLB(bytes);
        var clip = exported.LogicalAnimations.Single();
        Check(clip.Name == "伸展中段" && clip.Duration == .5f && clip.Channels.Count == animation.Channels.Count,
            "Trim must select one named clip and shift all channels to zero");
        Check(model.LogicalAnimations.Count == 2 && animation.Duration == 1 && animation.Name == "Stretch" &&
              model.Extras["cuiguangFbxHash"] != null && exported.Extras?["cuiguangFbxHash"] == null &&
              exported.Extras?["cuiguangFps"]?.GetValue<int>() == 24, "Source model changed or Studio metadata lost");
        foreach (float t in new[] { 0f, .125f, .25f, .375f, .5f })
            foreach (var node in model.LogicalNodes)
            {
                var expected = node.GetWorldMatrix(animation, t + .25f);
                var actual = exported.LogicalNodes[node.LogicalIndex].GetWorldMatrix(clip, t);
                Check(Vector3.Distance(actual.Translation, expected.Translation) < 1e-5f &&
                      Vector3.Distance(Vector3.Transform(Vector3.One, actual), Vector3.Transform(Vector3.One, expected)) < 1e-5f,
                    $"Cropped pose mismatch at {t}, node {node.Name}");
            }
        var file = Path.ChangeExtension(path, ".glb");
        File.WriteAllBytes(file, bytes);
        var actor = ModelLoader.Load(file, Decode);
        Check(actor.Meshes.Count == 2 && actor.MaterialSlots[0].Normal?.Valid == true &&
              actor.Get<AnimatorComponent>()!.Clips.Single().Contains("伸展中段"), "Trimmed GLB failed to reimport");

        foreach (var (index, start, end) in new[] { (-1, 0f, 1f), (2, 0f, 1f), (1, -.1f, .5f), (1, .5f, .5f),
                     (1, .7f, .3f), (1, 0f, 1.1f), (1, float.NaN, .5f), (1, 0f, float.PositiveInfinity) })
        {
            try { ModelClipExporter.Trim(model, index, start, end, "Invalid"); throw new InvalidOperationException("Invalid trim accepted"); }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("PASS  Model clip export / interpolation / GLB reimport");
    }

    static void CheckSampling()
    {
        var model = SharpGLTF.Schema2.ModelRoot.CreateModel();
        var scene = model.UseScene("Rig");
        var root = scene.CreateNode("Root");
        var mid = root.CreateNode("Mid");
        var tip = mid.CreateNode("Tip");
        var leaf = tip.CreateNode("Leaf");
        mid.LocalMatrix = tip.LocalMatrix = Matrix4x4.CreateTranslation(Vector3.UnitY);
        leaf.LocalMatrix = Matrix4x4.CreateTranslation(Vector3.UnitZ);
        var clip = model.CreateAnimation("Curves");
        clip.CreateRotationChannel(root, new Dictionary<float, Quaternion>
        {
            [0] = Quaternion.Identity,
            [1] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 3),
            [2] = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2)
        }, false);
        clip.CreateTranslationChannel(mid, new Dictionary<float, (Vector3, Vector3, Vector3)>
        {
            [0] = (default, Vector3.UnitY, Vector3.UnitX),
            [2] = (-Vector3.UnitZ, Vector3.UnitX, default)
        });
        clip.CreateScaleChannel(tip, new Dictionary<float, Vector3> { [0] = Vector3.One, [2] = new(2, 3, 1) }, true);

        var actor = new GameObject("curve test");
        var animator = actor.Add(new AnimatorComponent { Data = model.WriteGLB().ToArray(), Loop = false });
        animator.Start(actor);
        foreach (float t in new[] { 0f, .375f, 1f, 1.5f, 2f })
        {
            animator.Play("Curves", 0, t / 2);
            animator.Update(actor, 0);
            foreach (var node in new[] { root, mid, tip, leaf })
            {
                var expected = node.GetWorldMatrix(clip, t);
                Check(animator.TryGetBoneLocalMatrix(node.Name!, out var actual) &&
                      Vector3.Distance(actual.Translation, expected.Translation) < 1e-5f &&
                      Vector3.Distance(Vector3.Transform(Vector3.One, actual), Vector3.Transform(Vector3.One, expected)) < 1e-5f,
                    $"Parent-first STEP / CUBICSPLINE / LINEAR sampling at {t}, node {node.Name}");
            }
        }
        animator.Play("Curves");
        animator.Layers.Add(new() { RootBoneMask = "Mid", Time = 1.5f, Speed = 0 });
        animator.Update(actor, 0);
        Check(animator.TryGetBoneLocalMatrix("Root", out var basePose) && basePose == Matrix4x4.Identity &&
              animator.TryGetBoneLocalMatrix("Leaf", out var overlay) &&
              Vector3.Distance(overlay.Translation, leaf.GetWorldMatrix(clip, 1.5f).Translation) < 1e-5f,
            "Layer subtree includes descendants only");
        animator.Layers.Clear();
        animator.IkTargets.Add(new() { TipBone = "Tip", TargetWorldPosition = new(1, 1, 0), PoleWorldPosition = Vector3.UnitY });
        animator.Update(actor, 0);
        Check(animator.TryGetBoneLocalMatrix("Tip", out var goal) && Vector3.Distance(goal.Translation, new(1, 1, 0)) < 1e-5f &&
              animator.TryGetBoneLocalMatrix("Leaf", out var child) && Vector3.Distance(child.Translation, Vector3.One) < 1e-5f,
            "IK solves the chain and propagates its result to children");

        // Both probes start at y=2. Planting Tip on the floor moves Leaf into
        // range of its short probe, so the second result must be refreshed.
        animator.IkTargets.Clear();
        animator.Tracks = new() { Dynamics = new() { Feet = [new("Tip",0,1.5f), new("Leaf",.2f,.3f)] } };
        var world = new Scene();
        var floor = new GameObject("floor") { Position = new(0,.5f,0) };
        floor.Add(new ColliderComponent { Static = true, Size = new(8,1,8) });
        world.AddObject(floor);
        var self = new GameObject("self") { Position = new(0,1.5f,0), Parent = actor };
        self.Add(new ColliderComponent { Static = true, Size = new(3,.5f,3) });
        world.AddObject(actor);
        world.AddObject(self);
        using var game = new PlaySession(world);
        game.Start();
        animator.Play("Curves");
        animator.Update(actor, 0);
        Check(animator.TryGetBoneLocalMatrix("Leaf",out child) &&
              Vector3.Distance(child.Translation,new(0,1.2f,1)) < 1e-5f,
            $"Shared IK chain requires a fresh ray at the moved foot, got {child.Translation}");
        floor.Position = new(0,.25f,0);
        animator.Update(actor, 0);
        Check(animator.TryGetBoneLocalMatrix("Leaf",out child) &&
              Vector3.Distance(child.Translation,new(0,.95f,1)) < 1e-5f,
            $"Foot probes observe a moved floor, got {child.Translation}");
    }

    static void CheckPoseQueries(GameObject original)
    {
        var actors = Enumerable.Range(0, 4).Select(_ => original.Clone()).ToArray();
        var animations = actors.Select(actor => actor.Get<AnimatorComponent>()!).ToArray();
        for (int i = 0; i < actors.Length; i++)
        {
            var actor = actors[i];
            actor.Position = new(i, -i, 2);
            actor.Scale = new(-2, .5f, 3);
            actor.LocalRotation = Quaternion.CreateFromYawPitchRoll(.5f, .3f, .9f);
            animations[i].Start(actor);
            animations[i].Update(actor, .125f * i);
            _ = actor.Bounds();
        }
        Check(animations[0].SkinPalette != animations[1].SkinPalette &&
              animations[0].SkinPalette![1] != animations[1].SkinPalette![1], "Shared asset leaked a palette across instances");
        foreach (var actor in actors) actor.Get<AnimatorComponent>()!.Update(actor, .125f);
        long before = GC.GetAllocatedBytesForCurrentThread();
        foreach (var actor in actors) _ = actor.Bounds();
        Check(GC.GetAllocatedBytesForCurrentThread() == before, "Bounds materialized or cloned a skin");
        foreach (var actor in actors)
        {
            var bounds = actor.Bounds();
            foreach (var mesh in actor.Meshes)
                foreach (var vertex in mesh.Vertices)
                    Check(Vector3.Distance(bounds.Center, Vector3.Transform(vertex.Position, actor.World)) <= bounds.Radius + 1e-5f,
                        "World-space bounds missed a skinned or rigid vertex");
        }
        animations[0].Update(actors[0], .125f);
        var delayed = actors[0].Meshes[0];
        for (int i = 0; i < 3; i++) animations[0].Update(actors[0], .125f);
        for (int i = 0; i < 4; i++) animations[i].Start(actors[i]);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 0; frame < 32; frame++)
            for (int i = 0; i < 4; i++) animations[i].Update(actors[i], 1f / 60);
        Check(GC.GetAllocatedBytesForCurrentThread() - before < 32 * 100_000L, "Four-actor animation allocation budget");
        Check(delayed.Vertices[2].Position == new Vector3(.5f, 1, 0), "Restart changed an older captured pose");
    }

    static void CheckStateBlends(string folder)
    {
        var rig = SharpGLTF.Schema2.ModelRoot.CreateModel();
        var joint = rig.UseScene("Rig").CreateNode("Probe");
        foreach (int i in new[] { 0, 1, 2 })
            rig.CreateAnimation($"Pose{i}").CreateTranslationChannel(joint, new Dictionary<float, Vector3>
                { [0] = new(i * 10, 0, 0), [i + 1] = new(i * 10, 1, 0) }, true);
        var actor = new GameObject("Blended");
        var animator = actor.Add(new AnimatorComponent { Data = rig.WriteGLB().ToArray() });
        var state = new StateMachineAsset
        {
            StateBlends = { [0] = new() { Parameter = "Speed", Nodes = [new(2, 3), new(0, 0), new(1, 1)] } },
            Transitions = [
                new(0, 1, "Jump", AnimationCondition.Trigger, Fade: .2f)
                    { AdditionalConditions = [new("Grounded", AnimationCondition.If)] },
                new(1, 0, "Cancel", AnimationCondition.Trigger, Fade: 0)
                    { MatchAny = true, AdditionalConditions = [new("Land", AnimationCondition.Trigger)] }
            ]
        };
        state.Apply(animator);
        var world = World.Create(true);
        world.Objects.Add(actor);
        string file = Path.Combine(folder, "blend-state.cgs");
        SceneFile.Save(world, file);
        actor = SceneFile.Load(file).Objects.Last();
        animator = actor.Get<AnimatorComponent>()!;
        animator.Start(actor);
        void Pose(float x, float y)
        {
            Check(animator.TryGetBoneLocalMatrix("Probe", out var m) &&
                Vector3.Distance(m.Translation, new Vector3(x, y, 0)) < .0001f, $"Mixed pose {x}, {y} after save/load");
        }
        animator.SetFloat("Speed", 2);
        animator.Update(actor, 1.25f);
        Pose(15, .5f);
        animator.SetFloat("Speed", .5f);
        animator.Update(actor, 0);
        Pose(5, .5f);
        animator.SetFloat("Speed", 6);
        animator.SetTrigger("Jump");
        animator.Update(actor, 0);
        Pose(20, .5f);
        animator.SetBool("Grounded", true);
        animator.Update(actor, 0);
        Check(animator.State == 1 && animator.Blending, "Blocked AND keeps pending trigger");
        Pose(20, .5f);
        animator.Update(actor, .2f);
        Pose(10, .1f);
        animator.SetTrigger("Land");
        animator.Update(actor, 0);
        animator.Update(actor, 0);
        Check(animator.State == 0, "Second OR branch accepted and previous AND trigger consumed");
        animator.SetTrigger("Jump");
        animator.Update(actor, 0);
        animator.Update(actor, 0);
        Check(animator.State == 1, "OR trigger consumed once");
        Console.WriteLine("PASS  State blend spaces, phase, crossfade, AND / OR, scene round trip");
    }

    static void CheckAdvancedController(string folder)
    {
        var rig = SharpGLTF.Schema2.ModelRoot.CreateModel();
        var body = rig.UseScene("Rig").CreateNode("Body");
        var arm = body.CreateNode("Arm");
        var hand = arm.CreateNode("Hand");
        hand.LocalMatrix = Matrix4x4.CreateTranslation(Vector3.UnitZ);
        var upper = body.CreateNode("Shoulder");
        upper.CreateNode("Wrist").LocalMatrix = Matrix4x4.CreateTranslation(Vector3.UnitX);
        for (int i = 0; i < 3; i++)
        {
            var clip = rig.CreateAnimation($"Move{i}");
            clip.CreateTranslationChannel(body, new Dictionary<float, Vector3>
                { [0] = new(i * 10, 0, 0), [i + 1] = new(i * 10, 1, 0) }, true);
            clip.CreateTranslationChannel(arm, new Dictionary<float, Vector3>
                { [0] = new(0, i, 0), [i + 1] = new(0, i, 0) }, true);
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (i - 1) * MathF.PI * .4f);
            clip.CreateRotationChannel(upper, new Dictionary<float, Quaternion> { [0] = turn, [i + 1] = turn }, true);
        }
        var state = new StateMachineAsset
        {
            StateBlends2D = { [0] = new() { ParameterX = "X", ParameterY = "Y",
                Nodes = [new(0, 0, 0), new(1, 1, 0), new(2, 0, 1)] } },
            StateSettings = { [0] = new(2, true), [1] = new(-1, false) },
            Layers = [new AnimationLayer { Clip = 2, Weight = 1, LocalSpace = true, BoneMask = ["Arm"] }],
            Transitions = [
                new(0, 1, "Fire", AnimationCondition.Trigger, Fade: .2f) { ExitTime = 1 },
                new(1, 2, "", AnimationCondition.If, Fade: 0) { ExitOnly = true, ExitTime = .9f }
            ]
        };
        var weights = new float[3];
        state.StateBlends2D[0].Evaluate(1, 0, weights);
        Check(weights.SequenceEqual(new[] { 0f, 1f, 0f }), "An exact sample has full weight");
        state.StateBlends2D[0].Evaluate(.5f, .5f, weights);
        Check(weights.All(w => Math.Abs(w - 1f / 3) < 1e-6f), "Cartesian blend weights");
        state.StateBlends2D[0].Evaluate(-5, -6, weights);
        Check(weights.SequenceEqual(new[] { 1f, 0f, 0f }), "Out of range axes clamp at the nearest sample");
        string path = Path.Combine(folder, "advanced.cgstate");
        state.Save(path);
        var actor = new GameObject("Advanced");
        var animator = actor.Add(new AnimatorComponent { Data = rig.WriteGLB().ToArray() });
        state = (StateMachineAsset)LogicAsset.Load(path);
        state.Apply(animator);
        state.Layers![0].BoneMask!.Clear();
        state.StateBlends2D[0].Nodes[1] = new(1, 0, 0);
        try { state.Apply(animator); throw new InvalidOperationException("Duplicate 2D sample accepted"); }
        catch (InvalidDataException) { }
        var copy = new StateMachineAsset();
        copy.CopyControllerFrom((AnimatorComponent)animator.Clone());
        Check(copy.Layers![0].BoneMask!.Contains("Arm") && copy.StateSettings.Count == 2 &&
            copy.StateBlends2D[0].Nodes[1].X == 1, "Controller clone and apply own sample and mask data");
        var scene = World.Create(true);
        scene.Objects.Add(actor);
        string file = Path.Combine(folder, "advanced.cgs");
        SceneFile.Save(scene, file);
        actor = SceneFile.Load(file).Objects.Last();
        animator = actor.Get<AnimatorComponent>()!;
        animator.Start(actor);
        animator.SetFloat("X", .5f);
        animator.SetFloat("Y", .5f);
        animator.SetTrigger("Fire");
        animator.Update(actor, .5f);
        void At(string bone, Vector3 expected)
        {
            Check(animator.TryGetBoneLocalMatrix(bone, out var m) && Vector3.Distance(m.Translation, expected) < .0001f,
                $"Layered pose {bone}: expected {expected}, got {m.Translation}");
        }
        At("Body", new(10, .5f, 0));
        At("Arm", new(10, 2.5f, 0));
        At("Hand", new(10, 2.5f, 1));
        Check(animator.TryGetBoneLocalMatrix("Wrist", out var wrist) &&
            Math.Abs(Vector3.Distance(new(10, .5f, 0), wrist.Translation) - 1) < .0001f,
            "Blended child keeps its length when parent samples have different rotations");
        Check(animator.State == 0 && animator.StateProgress == .5f, "Exit gate holds trigger during blended playback");
        animator.Update(actor, .6f);
        animator.SetFloat("X", 0);
        animator.SetFloat("Y", 0);
        animator.Update(actor, 0);
        Check(animator.State == 1 && animator.Blending && animator.NormalizedTime == 1 && !animator.PlaybackLoop &&
            animator.LastTransition == 0, "Reverse one-shot enters at the end, after crossing the loop boundary");
        At("Body", new(10, .1f, 0));
        animator.Update(actor, 1.9f);
        Check(animator.State == 1 && Math.Abs(animator.NormalizedTime - .05f) < 1e-5f, "Independent reverse playback speed");
        animator.Update(actor, 0);
        Check(animator.State == 2 && animator.PlaybackSpeed == 1 && animator.PlaybackLoop && animator.LastTransition == 1,
            "Exit-only transition returns to inherited playback");
        new StateMachineAsset().Apply(animator);
        Check(animator.Layers.Count == 1 && animator.StateSettings == null && animator.StateBlends2D == null,
            "Legacy controllers preserve existing layers");
        new StateMachineAsset { Layers = [] }.Apply(animator);
        Check(animator.Layers.Count == 0, "Explicit empty layer list clears previous layers");
        CheckActionTracks(animator.Data,folder);
        Console.WriteLine("PASS  2D blending / masked hierarchy / per-state clocks / exit gates / scene and controller round trip");
    }

    static void CheckActionTracks(byte[] model,string folder)
    {
        var actor = new GameObject("Action tracks");
        var animator=actor.Add(new AnimatorComponent {Data=model});
        var state=new StateMachineAsset
        {
            Tracks=new AnimationTracks
            {
                Feet={ [0]=new("Gait",.1f,.7f), [1]=new("Gait",.35f,.85f) },
                Pins=[new("Hand",new(0,1,1),new(0,1,0),0)],
                Windows={ [0]=[new(.15f,.25f,"Touch","Lift","Hold")] },
                Montages=[
                    new() { Name="Swing",Slot="Upper",RootBone="Arm",FadeIn=0,FadeOut=.1f,Sections=[
                        new() { Name="Wind",Clip=2,Start=.2f,End=.4f,Windows=[new(.1f,.9f,"Enter","Exit","Tick")] },
                        new() { Name="Cut",Clip=1,End=.5f,Loop=true,Windows=[new(.1f,.2f,"Hit","Done")] }] },
                    new() { Name="Cancel",Slot="Upper",Sections=[new() {Name="Stop",Clip=2}] }
                ]
            },
            Transitions=[new(0,1,"Run",AnimationCondition.Trigger,Fade:0)]
        };
        var path=Path.Combine(folder,"tracks.cgstate");
        state.Save(path);
        var restored=(StateMachineAsset)LogicAsset.Load(path);
        restored.Apply(animator);
        restored.Tracks!.Montages[0].Sections[0].Windows.Clear();
        var clone=(AnimatorComponent)animator.Clone();
        clone.Tracks!.Montages.Clear();
        Check(animator.Tracks!.Montages[0].Sections[0].Windows.Count==1 &&
            animator.Tracks.Pins[0].Target.Y==1,"IK serialization and independent montage sections");
        var f=animator.Tracks.Feet[0];
        var g=animator.Tracks.Feet[1];
        Check(Math.Abs(f.MapTo(g,.4f)-.6f)<1e-5 && Math.Abs(f.MapTo(g,.9f)-.1f)<1e-5 &&
            f.MapTo(new("Other",0,.5f),.7f)==.7f,"Sync markers including wrap and unrelated group");
        var scene=World.Create(false);
        scene.Objects.Add(actor);
        using var play=new PlaySession(scene);
        play.Start();
        void Events(params string[] expected)
        {
            var actual=play.AnimationEvents.Select(e=>e.Method).ToArray();
            Check(actual.SequenceEqual(expected),$"Window events expected {string.Join(",",expected)}, got {string.Join(",",actual)}");
            play.AnimationEvents.Clear();
        }
        animator.Update(actor,.18f);
        Events("Touch","Hold");
        animator.Update(actor,.22f);
        Events("Lift");
        animator.SetTrigger("Run");
        animator.Update(actor,0);
        Check(animator.State==1 && Math.Abs(animator.NormalizedTime-.6f)<1e-5 && animator.StateProgress==0,
            "Sync phase on state transition without advancing its exit gate");
        var pathPoints=animator.Trajectory(1,"Hand");
        Check(pathPoints.Length==65 && Math.Abs(pathPoints[^1].Y-pathPoints[0].Y-1)<.0001,"Read-only bone trajectory");
        Check(animator.PlayMontage("Swing"),"Start upper-body montage");
        animator.Update(actor,.15f);
        Events("Enter","Tick");
        Check(animator.TryGetBoneLocalMatrix("Arm",out var arm) &&
            animator.TryGetBoneLocalMatrix("Body",out var body) &&
            Math.Abs(body.Translation.X-10)<1e-5 && Math.Abs(arm.Translation.Y-body.Translation.Y-2)<1e-5,
            "Montage subtree preserves base parent");
        Check(animator.JumpToSection("Upper","Cut"),"Jump to section");
        Events("Exit");
        animator.Update(actor,1.25f);
        Events("Hit","Done","Hit","Done");
        Check(animator.GetMontage("Upper") is {Section:"Cut",Progress:>.24f and <.26f},"Looped section status");
        Check(animator.PlayMontage("Swing"),"Same-slot replacement");
        animator.Update(actor,.15f);
        Events("Enter","Tick");
        Check(animator.StopMontage("Upper"),"Interrupt action");
        Events("Exit");
        animator.Update(actor,.05f);
        Check(animator.GetMontage("Upper") is {FadingOut:true,Weight:>.49f and <.51f},"Freeze and fade on stop");
        animator.Update(actor,.1f);
        Check(!animator.PlayingMontage,"Fade cleanup");
        Events();
        animator.PlayMontage("Swing");
        animator.Update(actor,.75f);
        Events("Enter","Exit","Hit");
        animator.PlayMontage("Cancel");
        Events("Done");
        Check(animator.GetMontage("Upper")?.Name=="Cancel","Interrupt on slot contention");
        animator.StopMontage("Upper",true);
        state.Tracks.Feet[1]=new("Gait",.5f,.5f);
        try { state.Apply(animator); throw new InvalidOperationException("Coincident contacts accepted"); }
        catch(InvalidDataException) {}
        Check(animator.Tracks.Feet[1]==g,"Rejected sync edit leaves actor intact");
        Console.WriteLine("PASS  Contacts / trajectory / windows / montage phases, masking, interruption, jump and slot arbitration");
    }

    static void CheckStateAsset(GameObject original)
    {
        var actor = original.Clone();
        var controller = actor.Get<AnimatorComponent>()!;
        var state = new StateMachineAsset
        {
            Transitions = [new(0, 1, "Speed", AnimationCondition.Greater, .5f, .15f),
                new(-1, 0, "Reset", AnimationCondition.Trigger)],
            Markers = [new(1, .05f, "OnFootstep")]
        };
        state.Apply(controller);
        var scene = World.Create(true);
        scene.Objects.Add(actor);
        actor.Add(new ScriptComponent { ClassName = nameof(AnimationMarkerProbe) });
        using var scripts = new ScriptLibrary(File.ReadAllBytes(typeof(AnimationMarkerProbe).Assembly.Location));
        using var play = new PlaySession(scene);
        play.Start(scripts);
        play.Step(.02f);
        controller.SetFloat("Speed",1);
        play.Step(.06f);
        Check(controller.State == 1 && controller.Blending && play.Score == 1, "Authored transition and script marker");
        controller.SetTrigger("Reset");
        play.Step(.03f);
        Check(controller.State == 0, "Any-state trigger");
        play.Step(.06f);
        play.Step(.02f);
        Check(controller.State == 1 && play.Score == 2, "Trigger consumed and marker fired once on re-entry");
        controller.Speed = 25;
        play.Step(.1f);
        Check(play.Score == 4, "Two complete marker crossings in a single fast update");
        controller.Speed = -25;
        play.Step(.1f);
        Check(play.Score == 6, "Two reverse crossings in a single fast update");
        state.Markers[0] = new(1, 1.25f, "OnFootstep");
        try { state.Apply(controller); throw new InvalidOperationException("Out-of-range marker accepted"); }
        catch (InvalidDataException) { }
        Check(controller.Markers![0].Time == .05f, "Animator unchanged after failed marker validation");
        state.Markers.Clear();
        state.Nodes.Add(new(2,50,60));
        try { state.Apply(controller); throw new InvalidOperationException("Out-of-range clip accepted"); }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS  .cgstate transition priority, event script, clip and marker limits");
    }

    public static void Run()
    {
        string work = Path.GetFullPath("work");
        string folder = Path.Combine(work, "animation-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Model(folder);
            var original = ModelLoader.Load(path, Decode);
            Check(original.MaterialSlots.TryGetValue(0, out var slot) && slot.Normal?.Bgra[0] == 255 &&
                  slot.NormalStrength == .65f && slot.Orm?.Bgra.SequenceEqual(new byte[] { 222, 99, 155, 255 }) == true,
                "Normal strength, ORM packing, occlusion strength");
            var animator = original.Get<AnimatorComponent>() ?? throw new InvalidOperationException("No animation component");
            Check(animator.Clips.Length == 2 && animator.Clips[0].Contains("Lean") && animator.Data.Length > 0, "Animation metadata");
            Check(original.Meshes.Count == 2, "Expected two animated meshes");
            CheckStateAsset(original);
            CheckStateBlends(folder);
            CheckAdvancedController(folder);
            CheckSampling();
            CheckClipExport(path);
            CheckPoseQueries(original);
            var scene = World.Create(false);
            scene.Objects.Add(original);
            var copy = original.Clone();
            var test = copy.Get<AnimatorComponent>()!;
            test.Start(copy);
            test.Update(copy, .5f);
            static void Near(Vector3 actual, Vector3 expected, string message) =>
                Check(Vector3.Distance(actual, expected) < 1e-5f, $"{message}: expected {expected}, got {actual}");
            Near(copy.Meshes[0].Vertices[0].Position, Vector3.Zero, "Fixed root vertex");
            Near(copy.Meshes[0].Vertices[1].Position, new(1.5f, 0, 0), "Weighted vertex");
            Near(copy.Meshes[0].Vertices[2].Position, new(1, 1, 0), "Inverse bind pose");
            Near(copy.Meshes[1].Vertices[0].Position, new(0, 4, 0), "Node track");
            Near(original.Meshes[0].Vertices[2].Position, new(0, 1, 0), "Source mesh isolation");
            var previousPose = copy.Meshes[0].Vertices;
            Near(previousPose[1].Normal, Vector3.UnitZ, "Skinned normal");
            Check(previousPose[1].UV == original.Meshes[0].Vertices[1].UV &&
                previousPose[1].Color == original.Meshes[0].Vertices[1].Color, "Nonanimated attributes changed");
            test.Update(copy, .75f);
            Near(previousPose[1].Position, new(1.5f, 0, 0), "Updated a mesh captured by a prior frame");
            Near(copy.Meshes[0].Vertices[2].Position, new(.5f, 1, 0), "Loop wrap");
            test.FadeSeconds = .5f;
            test.Clip = 1; test.Update(copy, .25f);
            Near(copy.Meshes[0].Vertices[2].Position, new(.5f,1.25f,0), "Blend transition");
            test.Loop = false; test.Update(copy, 2);
            Near(copy.Meshes[0].Vertices[2].Position, new(0, 3, 0), "Clamp at clip end");
            var clamped = copy.Meshes.ToArray();
            test.Update(copy, .02f);
            Check(copy.Meshes.SequenceEqual(clamped), "Clamped animation generated duplicate upload buffers");
            copy.Meshes[0] = original.Meshes[0];
            test.Update(copy, .02f);
            Near(copy.Meshes[0].Vertices[2].Position, new(0, 3, 0), "External mesh replacement");

            animator.Clip = 1; animator.Speed = .5f; animator.MovingClip = 0;
            string saved = Path.Combine(folder, "animation.cgs");
            SceneFile.Save(scene, saved);
            File.Delete(path);
            var loaded = SceneFile.Load(saved);
            var actor = loaded.Objects.Single(o => o.Get<AnimatorComponent>() != null);
            var restored = actor.Get<AnimatorComponent>()!;
            Check(actor.MaterialSlots[0].Orm?.Bgra[2] == 155 && actor.MaterialSlots[0].Normal?.Valid == true,
                "Scene did not restore imported normal and ORM maps");
            Check(restored.Clips.SequenceEqual(animator.Clips) && restored.Data.SequenceEqual(animator.Data),
                "Scene did not restore animation metadata before entering play mode");
            loaded.Start(); loaded.Update(1);
            Near(actor.Meshes[0].Vertices[2].Position, new(0, 2, 0), "Playback after scene round trip");
            var body = actor.Add(new RigidBodyComponent { Gravity = false, Velocity = Vector3.UnitX });
            loaded.Update(.2f);
            Check(restored.State == 0, "Movement clip selection");
            body.Gravity = true; restored.JumpClip = 1;
            loaded.Update(.2f);
            Check(restored.State == 1, "Airborne clip selection");
            var view=copy.Get<AnimatorComponent>()!;
            view.Speed=1;
            view.Play("Lean",0,.5f);
            test.Update(copy,0);
            Check(view.State == 0 &&
                view.NormalizedTime==.5f,"Animator seek by name");
            var delayed=copy.Meshes[0];
            test.Transitions=[new ClipTransition(0,1,"Jump",AnimationCondition.Trigger,0,.2f)];
            view.SetTrigger("Jump");
            test.Update(copy,.1f);
            Check(view.State == 1 && view.Blending,"Animator trigger blend");
            Near(delayed.Vertices[1].Position,new(1.5f,0,0),"Deferred snapshot after transition");
            test.Update(copy,.21f);
            Check(!view.Blending,"Animator transition exit");
            CheckPoseQueries(ModelLoader.Load(Model(folder, includeNormals: false), Decode));
        }
        finally
        {
            if (Path.GetDirectoryName(folder) == work && Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}

public sealed class AnimationMarkerProbe : CuiGuang.Behaviour
{
    void OnFootstep() => PlaySession.Current!.Act(GameAction.AddScore, "", gameObject);
}

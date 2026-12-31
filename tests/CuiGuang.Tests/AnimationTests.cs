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
    internal static string Model(string dir, int triangleCopies = 1)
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
        int normals = Accessor(Floats(0, 0, 1, 0, 0, 1, 0, 0, 1), "VEC3", 3);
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
            Near(copy.Meshes[0].Vertices[2].Position, new(.25f, 1.25f, 0), "Blend transition");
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
            var view=UnityEngine.GameObject.Wrap(copy).GetComponent<UnityEngine.Animator>()!;
            view.speed=1;
            view.Play("Base Layer.Lean",0,.5f);
            test.Update(copy,0);
            Check(view.GetCurrentAnimatorStateInfo(0).IsName("Lean") &&
                view.GetCurrentAnimatorStateInfo(0).normalizedTime==.5f,"Animator seek by name");
            var delayed=copy.Meshes[0];
            test.Transitions=[new ClipTransition(0,1,"Jump",AnimationCondition.Trigger,0,.2f)];
            view.SetTrigger("Jump");
            test.Update(copy,.1f);
            Check(view.GetCurrentAnimatorStateInfo(0).IsName("Stretch") && view.IsInTransition(0),"Animator trigger blend");
            Near(delayed.Vertices[1].Position,new(1.5f,0,0),"Deferred snapshot after transition");
            test.Update(copy,.21f);
            Check(!view.IsInTransition(0),"Animator transition exit");
        }
        finally
        {
            if (Path.GetDirectoryName(folder) == work && Directory.Exists(folder)) Directory.Delete(folder, true);
        }
    }
}

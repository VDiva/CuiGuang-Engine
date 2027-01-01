using System.Numerics;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    // A deterministic transparent PNG keeps portrait checks independent of editor
    // screenshots, the user's project files and any network services.
    static byte[] McpPortraitFixture()
    {
        const int w = 192, h = 320;
        byte[] pixels = new byte[w * h * 4];
        void Limb(Vector2 a, Vector2 b, float r)
        {
            Vector2 axis = b - a;
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    var p = new Vector2(x, y);
                    float t = Math.Clamp(Vector2.Dot(p - a, axis) / Math.Max(1, axis.LengthSquared()), 0, 1);
                    if (Vector2.DistanceSquared(p, a + axis * t) > r * r) continue;
                    int i = (y * w + x) * 4;
                    pixels[i] = 210;
                    pixels[i + 1] = 140;
                    pixels[i + 2] = 45;
                    pixels[i + 3] = 255;
                }
        }
        Limb(new(96, 43), new(96, 43), 32);
        Limb(new(96, 66), new(96, 100), 13);
        Limb(new(96, 109), new(96, 157), 33);
        foreach (int s in new[] { -1, 1 })
        {
            Limb(new(96, 96), new(96 + 35 * s, 96), 13);
            Limb(new(96 + 35 * s, 96), new(96 + 76 * s, 176), 10);
            Limb(new(96 + 15 * s, 171), new(96 + 29 * s, 290), 13);
            Limb(new(96 + 29 * s, 290), new(96 + 43 * s, 293), 11);
        }
        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, pixels, w * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    static int CheckMcpTools()
    {
        static void Verify(bool value, string label)
        {
            if (!value) throw new InvalidDataException("MCP check failed: " + label);
        }

        var scratch = Directory.CreateTempSubdirectory("CuiGuang-Mcp-");
        var output = Console.Out;
        try
        {
            using var studio = new Viewport(0, false);
            using var events = new StringWriter();
            Console.SetOut(events);
            void Editor(object args) => studio.Handle(JsonSerializer.SerializeToElement(args), studio.Clock);
            JsonElement Call(string tool, object? args = null) => JsonSerializer.SerializeToElement(
                studio.Mcp(tool, JsonSerializer.SerializeToElement(args ?? new { }), studio.Clock));
            void Reject(string tool, object? args = null)
            {
                try { Call(tool, args); }
                catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException) { return; }
                throw new InvalidDataException("Unexpectedly accepted: " + tool);
            }
            static int Selected(JsonElement state) => state.GetProperty("selected").GetInt32();

            Verify(Selected(Call("session_info")) == -1, "startup");
            Reject("scene_get");
            Editor(new { op = "new" });
            Reject("scene_save");
            Reject("asset_list");
            Reject("rig2d_create", new { path = "Assets/test.cgrig2d" });
            Reject("rig2d_recognize", new { image = "Assets/test.png" });
            Reject("rig2d_from_image", new { image = "Assets/test.png", path = "Assets/test.cgrig2d" });
            Reject("history_undo");
            Reject("play_control", new { action = "pause" });
            Reject("openScript", new { path = "unused" });
            Reject("object_create", new { shape = "cube", op = "delete" });
            Reject("object_create", new { shape = "cube", parent = 99 });
            Reject("object_delete", new { id = 0 });
            Reject("scene_get", new { limit = 201 });
            var catalog = Call("session_info");
            var shapes = catalog.GetProperty("shapes").Deserialize<string[]>()!;
            var components = catalog.GetProperty("componentTypes").Deserialize<string[]>()!;
            Verify(shapes.Contains("tmpText") && !shapes.Contains("text") && shapes.Contains("scrollView") &&
                components.Contains("ScrollView") && components.Contains("LayoutElement") && components.Contains("ContentSizeFitter") &&
                shapes.Contains("horizontalLayoutGroup") && shapes.Contains("verticalLayoutGroup") && shapes.Contains("gridLayoutGroup"),
                "UI catalog");
            var doc = new StudioDocument();
            var camera = new FlyCamera();
            foreach (var shape in catalog.GetProperty("shapes").EnumerateArray())
            {
                doc.Open("", true);
                doc.Change("create", JsonSerializer.SerializeToElement(new { shape }), camera);
            }
            foreach (var type in catalog.GetProperty("componentTypes").EnumerateArray())
            {
                doc.Open("", true);
                doc.Change("create", JsonSerializer.SerializeToElement(new { shape = "empty" }), camera);
                doc.Change("addComponent", JsonSerializer.SerializeToElement(new { type }), camera);
            }

            int id = Selected(Call("object_create", new { shape = "cube", name = "测试方块" }));
            Verify(Call("object_get").GetProperty("name").GetString() == "测试方块", "named creation");
            Verify(Call("history_undo").GetProperty("count").GetInt32() == 2, "single undo");
            Verify(Selected(Call("history_redo")) == id, "redo");
            Reject("object_transform", new { id, scale = new[] { 1, 2 } });
            Reject("object_transform", new { id, position = new[] { 1e100, 1, 2 } });
            Reject("object_transform", new { id });
            Call("object_transform", new { id, position = new[] { 1, 2, 3 }, rotation = new[] { 0, 45, 0 }, enabled = false });
            var node = Call("object_get", new { id });
            Verify(node.GetProperty("position")[2].GetInt32() == 3 && node.GetProperty("rotation")[1].GetInt32() == 45 &&
                !node.GetProperty("enabled").GetBoolean() && node.GetProperty("scale")[2].GetInt32() == 1, "partial transform");
            Call("component_add", new { id, type = "Rotate" });
            var slot = Call("object_get").GetProperty("components").EnumerateArray()
                .Single(c => c.GetProperty("type").GetString() == "RotateComponent").GetProperty("index").GetInt32();
            Reject("component_set", new { id, index = slot, name = "DegreesPerSecond", value = "Infinity" });
            Reject("component_set", new { id, index = slot, name = "Hidden", value = 0 });
            Reject("component_remove", new { id, index = 999 });
            Call("component_set", new { id, index = slot, name = "DegreesPerSecond", value = 27 });
            Verify(Call("object_get").GetProperty("components")[slot].GetProperty("fields").EnumerateArray()
                .Any(f => f.GetProperty("name").GetString() == "DegreesPerSecond" && f.GetProperty("value").GetString() == "27"), "field");
            Call("component_remove", new { id, index = slot });
            int parent = Selected(Call("object_duplicate", new { id }));
            Call("object_rename", new { id = parent, name = "Parent" });
            Call("object_reparent", new { id, parent });
            Reject("object_reparent", new { id = parent, parent = id });
            Verify(Call("object_get", new { id }).GetProperty("parent").GetInt32() == parent, "cycle rollback");
            Verify(Selected(Call("object_select", new { id, focus = true })) == id, "select and focus");
            Verify(Call("scene_get", new { search = "PARENT", limit = 1 }).GetProperty("nodes")[0]
                .GetProperty("id").GetInt32() == parent, "filter preserves object identifiers");
            Verify(Call("object_delete", new { id = parent }).GetProperty("count").GetInt32() == 2, "delete subtree");
            int activeCamera = Selected(Call("object_create", new { shape = "camera" }));
            Verify(Selected(Call("object_delete", new { id = activeCamera })) == 0, "delete active camera");
            foreach (string action in new[] { "play", "pause", "pause", "step", "resume", "stop" })
            {
                var state = Call("play_control", new { action });
                Verify(state.GetProperty("playing").GetBoolean() == (action != "stop") &&
                    state.GetProperty("paused").GetBoolean() == (action is "pause" or "step"), "preview " + action);
                if (action == "play") Reject("object_create", new { shape = "cube" });
            }

            string project = ProjectStarter.Create(Path.Combine(scratch.FullName, "Test"), "3d");
            string root = Path.GetDirectoryName(project)!;
            string path = Path.Combine(root, "Assets", "Models", "triangle.obj");
            File.WriteAllText(path, "v 0 0 0\nv 0 1 0\nv 1 0 0\nf 1 2 3\n");
            File.WriteAllText(Path.Combine(root, "Assets", "Scripts", "Mover.cs"),
                "public sealed class Mover : CuiGuang.Behaviour { public float Speed = 1; }");
            Editor(new { op = "load", path = project });
            var model = Call("asset_list", new { search = ".obj" }).GetProperty("assets")[0].GetProperty("path").GetString();
            Verify(model == "Assets/Models/triangle.obj", "asset paths");
            Reject("asset_apply", new { path });
            Reject("asset_apply", new { path = "Assets/../Library/triangle.obj" });
            Reject("asset_apply", new { path = "Assets/Scenes/Main.cgs", id = 0 });
            Reject("scene_save", new { path });
            int triangle = Selected(Call("asset_apply", new { path = model }));
            Verify(Call("object_get").GetProperty("meshes").GetInt32() > 0, "model import");
            Call("asset_apply", new { path = "Assets/Scripts/Mover.cs", id = triangle });
            var mover = Call("object_get").GetProperty("components").EnumerateArray()
                .Single(c => c.GetProperty("type").GetString() == "Mover").GetProperty("index").GetInt32();
            Call("component_set", new { id = triangle, index = mover, name = "Speed", value = 3.5 });
            Reject("component_set", new { id = triangle, index = mover, name = "AssetPath", value = "other" });
            int audio = Selected(Call("object_create", new { shape = "audio" }));
            Reject("component_set", new { id = audio, index = 0, name = "File", value = model });
            const string sound = "Assets/sound.wav";
            File.WriteAllBytes(Path.Combine(root,sound),[1]);
            Reject("component_set", new { id = audio, index = 0, name = "File", value = Path.Combine(root,sound), importMedia = true });
            Call("component_set", new { id = audio, index = 0, name = "File", value = sound });
            Verify(Call("object_get").GetProperty("references").GetProperty("asset:AudioClip").Deserialize<string[]>()!.Contains(sound),
                "typed audio references");
            Call("component_set", new { id = audio, index = 0, name = "File", value = "无" });
            int image = Selected(Call("object_create", new { shape = "image" }));
            var picture = Call("object_get").GetProperty("components").EnumerateArray()
                .Single(c => c.GetProperty("type").GetString() == "ImageComponent").GetProperty("index").GetInt32();
            Reject("component_set", new { id = image, index = picture, name = "Picture", value = "../other.png" });

            const string puppet = "Assets/木偶.cgrig2d";
            foreach (string bad in new[] { "Assets/../木偶.cgrig2d", "Assets/missing/木偶.cgrig2d", "Assets/con.cgrig2d",
                "Assets/木偶.cs", "Assets/.hidden.cgrig2d", "Assets/a:b.cgrig2d", Path.Combine(root, puppet) })
                Reject("rig2d_create", new { path = bad });
            File.WriteAllText(Path.Combine(root, "Assets", "reserved.cgrig2d.meta"), "reserved");
            Reject("rig2d_create", new { path = "Assets/reserved.cgrig2d" });
            var rest = new { name = "静止", duration = 1, keys = Array.Empty<object>() };
            var rig = new
            {
                bones = new object[] { new { name = "root", length = 40 }, new { name = "arm", parent = "root", x = 40, length = 30 } },
                slots = new[] { new { name = "hand", bone = "arm", shape = "ellipse", x = 30, color = "#6DC3F1" } },
                clips = new[] { rest }
            };
            Reject("rig2d_create", new { path = puppet, rig, template = "demo" });
            var createdRig = Call("rig2d_create", new { path = puppet, rig });
            string ifVersion = createdRig.GetProperty("version").GetString()!;
            string sidecar = Path.Combine(root, puppet + ".meta");
            string guid = File.ReadAllText(sidecar);
            Reject("rig2d_create", new { path = puppet });
            Reject("rig2d_update", new { path = puppet, clip = rest });
            Reject("rig2d_update", new { path = puppet, ifVersion, clip = rest, clips = new[] { rest } });
            Reject("rig2d_update", new { path = puppet, ifVersion, bones = new[] { new { name = "root", parent = "root" } } });
            Reject("rig2d_update", new { path = puppet, ifVersion, slots = new[] { new { name = "head", bone = "root", shape = "image", texture = "Assets/../head.png" } } });
            Reject("rig2d_update", new { path = puppet, ifVersion, slots = new[] { new { name = "head", bone = "root", typo = true } } });
            Reject("rig2d_update", new { path = puppet, ifVersion, clip = new { name = "静止", duration = 1 } });
            Reject("rig2d_update", new { path = puppet, ifVersion, clip = new { name = "静止", duration = 1, keys = new[] { new { bone = "arm" } } } });
            Verify(Call("rig2d_get", new { path = puppet }).GetProperty("version").GetString() == ifVersion, "rig batch rollback");
            var salute = new { name = "招手", duration = 1, keys = new[]
            {
                new { bone = "root", time = 0, rotation = 0 }, new { bone = "root", time = 1, rotation = 180 }
            } };
            var animated = Call("rig2d_update", new { path = puppet, ifVersion, clip = salute });
            string next = animated.GetProperty("version").GetString()!;
            Verify(next != ifVersion && File.ReadAllText(sidecar) == guid, "new revision, stable asset id");
            Reject("rig2d_update", new { path = puppet, ifVersion, clip = rest });
            var reloaded = Call("rig2d_get", new { path = puppet }).GetProperty("rig");
            Verify(reloaded.GetProperty("clips").GetArrayLength() == 2 && reloaded.GetProperty("slots")[0].GetProperty("name").GetString() == "hand", "single clip preserves rig");
            var at = new { path = puppet, clip = "招手", time = .5 };
            var tip = Call("rig2d_pose", at).GetProperty("bones")[1].GetProperty("tail");
            Verify(Math.Abs(tip[0].GetSingle()) < .001f && Math.Abs(tip[1].GetSingle() - 70) < .001f, "parent animation sampled");
            Verify(Call("rig2d_pose", new { path = puppet, setup = true }).GetProperty("bones")[1].GetProperty("tail")[0].GetSingle() == 70, "bind pose");
            Reject("rig2d_pose", new { path = puppet, setup = true, time = .5 });
            Reject("rig2d_capture", new { path = puppet, clip = "未定义" });
            var png = Call("rig2d_capture", at).GetProperty("png").GetBytesFromBase64();
            Verify(png.AsSpan(1, 3).SequenceEqual("PNG"u8), "rig capture");
            const string cutout = "Assets/贴图角色.cgrig2d";
            var blank = Call("rig2d_create", new { path = cutout, template = "blank" });
            var bind = new
            {
                path = cutout, ifVersion = blank.GetProperty("version").GetString(),
                slots = new[] { new { name = "art", bone = "root", shape = "image", texture = "Assets/arm.png" } }
            };
            Reject("rig2d_update", bind);
            File.WriteAllBytes(Path.Combine(root, "Assets", "arm.png"), png);
            var cutoutState = Call("rig2d_update", bind);
            Verify(Call("rig2d_capture", new { path = cutout, setup = true }).GetProperty("png").GetBytesFromBase64().Length > 1000, "image attachment preview");
            CheckSkin(cutout, cutoutState.GetProperty("version").GetString()!);
            CheckPortrait();

            void CheckPortrait()
            {
                const string image = "Assets/立绘.png", path = "Assets/小人.cgrig2d";
                string source = Path.Combine(root, image);
                var bytes = McpPortraitFixture();
                File.WriteAllBytes(source, bytes);
                foreach (var bad in new[] { "Assets/../立绘.png", "Assets/con.png", "Assets/bad.jpg", "Assets/missing.png", source })
                    Reject("rig2d_recognize", new { image = bad });
                Reject("rig2d_recognize", new { image, background = "bad" });
                Reject("rig2d_recognize", new { image, path });
                Reject("rig2d_recognize", new { image, joints = new { wrist = new[] { 12, 90 } } });
                Reject("rig2d_recognize", new { image, joints = new { head = new[] { 44 } } });
                Reject("rig2d_recognize", new { image, joints = new { head = new[] { 193, 44 } } });
                var estimate = Call("rig2d_recognize", new { image });
                var report = estimate.GetProperty("report");
                string ifImageVersion = report.GetProperty("imageVersion").GetString()!;
                Verify(estimate.GetProperty("png").GetBytesFromBase64().AsSpan(1, 3).SequenceEqual("PNG"u8) &&
                    report.GetProperty("width").GetInt32() == 192 && report.GetProperty("height").GetInt32() == 320 &&
                    report.GetProperty("confidence").GetSingle() is >= 0 and <= 1 && report.GetProperty("method").GetString()!.Length > 0 &&
                    McpCatalog.PortraitJointNames.All(j => report.GetProperty("joints").GetProperty(j).GetArrayLength() == 2), "portrait estimate and overlay");
                var joints = new { head = new[] { 96, 45 } };
                var corrected = Call("rig2d_recognize", new { image, ifImageVersion, joints, background = "keep", preview = false });
                Verify(corrected.GetProperty("png").ValueKind == JsonValueKind.Null &&
                    corrected.GetProperty("report").GetProperty("correctedJoints")[0].GetString() == "head" &&
                    corrected.GetProperty("report").GetProperty("joints").GetProperty("head")[1].GetSingle() == 45, "correct one joint without preview");
                var create = new { path, image, ifImageVersion, joints, background = "keep" };
                File.WriteAllBytes(source, png);
                Reject("rig2d_from_image", create);
                File.WriteAllBytes(source, bytes);
                Reject("rig2d_from_image", new { image, path = "Assets/../bad.cgrig2d" });
                Reject("rig2d_from_image", new { image, path = "Assets/bad.exe" });
                Reject("rig2d_from_image", new { image, path, joints = new { neck = new[] { -1, 21 } } });
                File.WriteAllText(Path.Combine(root, "Assets/taken.parts.meta"), "reserved");
                Reject("rig2d_from_image", new { image, path = "Assets/taken.cgrig2d" });
                Verify(!File.Exists(Path.Combine(root, path)) && !Directory.Exists(Path.Combine(root, "Assets/小人.parts")) &&
                    !File.Exists(Path.Combine(root, "Assets/taken.cgrig2d")), "invalid portrait edits leave no output");
                var saved = Call("rig2d_from_image", create);
                var textures = saved.GetProperty("textures").Deserialize<string[]>()!;
                Verify(saved.GetProperty("joints").GetProperty("head")[1].GetSingle() == 45 &&
                    saved.GetProperty("directory").GetString() == "Assets/小人.parts" && saved.GetProperty("filledPixels").GetInt32() > 0 &&
                    new[] { "待机", "行走", "挥手", "攻击" }.All(n => saved.GetProperty("clips").EnumerateArray().Any(c => c.GetProperty("name").GetString() == n)) &&
                    saved.GetProperty("meshes").GetArrayLength() > 0 && saved.GetProperty("ik").GetArrayLength() == 4 && textures.Length > 1 &&
                    textures.All(t => t.StartsWith("Assets/小人.parts/") && File.Exists(Path.Combine(root, t)) && File.Exists(Path.Combine(root, t + ".meta"))),
                    "portrait committed native parts, rig, skin, IK and motion");
                var disk = Call("rig2d_get", new { path, summary = true });
                Verify(disk.GetProperty("version").GetString() == saved.GetProperty("version").GetString() &&
                    File.ReadAllBytes(source).SequenceEqual(bytes), "created rig version and unchanged source");
                Verify(Call("rig2d_capture", new { path, clip = "挥手", time = .8 }).GetProperty("png").GetBytesFromBase64().Length > 1000, "capture portrait");
                Reject("rig2d_from_image", create);
                var simple = Call("rig2d_from_image", new { image, path = "Assets/原始分片.cgrig2d", ifImageVersion, fill = false });
                Verify(simple.GetProperty("filledPixels").GetInt32() == 0, "optional seam fill");
            }

            void CheckSkin(string path, string version)
            {
                const string slot = "art";
                JsonElement Edit(string tool, object fields)
                {
                    var result = Call(tool, fields);
                    version = result.GetProperty("version").GetString()!;
                    return result;
                }
                Reject("rig2d_weights", new { path, slot });
                Reject("rig2d_bind", new { path, slot, ifVersion = version, prefix = "arm", count = 0 });
                Reject("rig2d_bind", new { path, slot, ifVersion = version, prefix = "arm", columns = 64 });
                Reject("rig2d_bind", new { path, slot, ifVersion = version, bones = new[] { "root", "root" } });
                var auto = Edit("rig2d_bind", new { path, slot, ifVersion = version, prefix = "arm", axis = "x", count = 2, columns = 4, rows = 2 });
                string[] chain = auto.GetProperty("generatedBones").Deserialize<string[]>()!;
                Verify(chain.Length == 2 && auto.GetProperty("meshes")[0].GetProperty("vertices").GetInt32() == 15, "generated mesh and chain");
                Reject("rig2d_bind", new { path, slot, ifVersion = version, columns = 8 });
                Edit("rig2d_bind", new { path, slot, ifVersion = version, bones = chain, falloff = 3 });
                var page = Call("rig2d_weights", new { path, slot, offset = 1, limit = 1 });
                var first = page.GetProperty("vertices")[0];
                var weights = first.GetProperty("weights");
                Verify(page.GetProperty("total").GetInt32() == 15 && first.GetProperty("index").GetInt32() == 1 &&
                    weights.GetArrayLength() == 2 && Math.Abs(weights.EnumerateArray().Sum(w => w.GetProperty("weight").GetSingle()) - 1) < .0001f, "normalized weights");
                var x = first.GetProperty("x").GetSingle();
                var y = first.GetProperty("y").GetSingle();
                var stroke = new { bone = chain[1], x, y, radius = 1, strength = 1 };
                Reject("rig2d_weight", new { path, slot, ifVersion = version, strokes = new object[] { stroke, new { bone = "missing", x, y, radius = 2, strength = .5 } } });
                Reject("rig2d_weight", new { path, slot, ifVersion = version, strokes = new[] { new { bone = chain[1], y, radius = 4, strength = .5 } } });
                var painted = Edit("rig2d_weight", new { path, slot, ifVersion = version, strokes = new[] { stroke } });
                Verify(painted.GetProperty("painted")[0].GetInt32() == 1, "paint one vertex");
                Reject("rig2d_weight", new { path, slot, ifVersion = page.GetProperty("version"), strokes = new[] { stroke } });
                weights = Call("rig2d_weights", new { path, slot }).GetProperty("vertices")[1].GetProperty("weights");
                Verify(weights.GetArrayLength() == 1 && weights[0].GetProperty("bone").GetString() == chain[1], "paint persists");

                var beforeAdjust = Call("rig2d_weights", new { path, slot }).GetProperty("vertices");
                var original = Call("rig2d_get", new { path }).GetProperty("rig");
                var bones = original.GetProperty("bones").Deserialize<RigBone2D[]>(Rig2D.Json)!;
                bones[1].Rotation += 15;
                bones[2].X += 2;
                var adjusted = JsonSerializer.SerializeToElement(bones, Rig2D.Json);
                Reject("rig2d_update", new { path, ifVersion = version, keepMeshPose = true, ik = Array.Empty<object>() });
                Reject("rig2d_update", new { path, ifVersion = version, keepMeshPose = true, bones = adjusted, slots = original.GetProperty("slots") });
                Edit("rig2d_update", new { path, ifVersion = version, keepMeshPose = true, bones = adjusted });
                var afterAdjust = Call("rig2d_weights", new { path, slot }).GetProperty("vertices");
                for (int i = 0; i < beforeAdjust.GetArrayLength(); i++)
                    foreach (var axis in new[] { "x", "y" })
                        Verify(Math.Abs(beforeAdjust[i].GetProperty(axis).GetSingle() - afterAdjust[i].GetProperty(axis).GetSingle()) < .001f,
                            "bone correction keeps mesh rest pose");
                Verify(Call("rig2d_get", new { path }).GetProperty("rig").GetProperty("bones")[1].GetProperty("rotation").GetSingle()
                    == bones[1].Rotation, "corrected bind transform saved");

                var moving = Edit("rig2d_animate", new { path, ifVersion = version, name = "挥动", preset = "wave", bones = chain });
                var count = moving.GetProperty("clips")[1].GetProperty("keys").GetInt32();
                var key = new { bone = "root", time = .5, x = 25 };
                Reject("rig2d_animate", new { path, ifVersion = version, name = "挥动", keys = new[] { key, key } });
                var merged = Edit("rig2d_animate", new { path, ifVersion = version, name = "挥动", keys = new[] { key } });
                Verify(count > 0 && merged.GetProperty("clips")[1].GetProperty("keys").GetInt32() == count + 1, "merge one key");
                var pose = new { path, slot, clip = "挥动", time = .5 };
                var bent = Call("rig2d_weights", pose).GetProperty("vertices")[1];
                Verify(Math.Abs(bent.GetProperty("posedX").GetSingle() - x) > .01f &&
                    Math.Abs(bent.GetProperty("x").GetSingle() - x) < .001f, "animated and rest vertices");
                var ik = Edit("rig2d_ik", new { path, ifVersion = version, action = "add", tip = chain[1] }).GetProperty("ik")[0];
                string name = ik.GetProperty("name").GetString()!, target = ik.GetProperty("target").GetString()!;
                Reject("rig2d_ik", new { path, ifVersion = version, name, action = "edit", target = chain[1] });
                Edit("rig2d_ik", new { path, ifVersion = version, name, action = "edit", bendPositive = false, mix = .7 });
                Edit("rig2d_animate", new { path, ifVersion = version, name = "抓取", keys = new[] { new { bone = target, time = 0, y = -5 } } });
                Verify(Call("rig2d_capture", new { path, clip = "抓取" }).GetProperty("png").GetBytesFromBase64().Length > 1000, "render IK with weighted PNG");

                const string spine = "Assets/arm.json", copy = "Assets/copy.cgrig2d";
                foreach (var bad in new[] { "Assets/../escape.json", "Assets/../escape.spine", "Assets/arm.exe", "Assets/con.json" })
                {
                    Reject("rig2d_spine_export", new { path, ifVersion = version, spine = bad });
                    Reject("rig2d_spine_import", new { path = copy, spine = bad });
                }
                Reject("rig2d_spine_export", new { path, ifVersion = "stale", spine });
                var export = Call("rig2d_spine_export", new { path, ifVersion = version, spine });
                Verify(export.GetProperty("version").GetString() == version && File.Exists(Path.Combine(root, spine)), "export JSON");
                Reject("rig2d_spine_export", new { path, ifVersion = version, spine });
                Reject("rig2d_spine_export", new { path, ifVersion = version, spine = "Assets/arm.spine" });
                Reject("rig2d_spine_import", new { path = copy, spine, images = "Assets/../" });
                var imported = Call("rig2d_spine_import", new { path = copy, spine });
                Verify(imported.GetProperty("meshes")[0].GetProperty("vertices").GetInt32() == 15 &&
                    imported.GetProperty("ik").GetArrayLength() == 1 && imported.GetProperty("clips").GetArrayLength() >= 2, "Spine round trip");
                Reject("rig2d_spine_import", new { path = copy, spine });
                var removed = Edit("rig2d_ik", new { path, ifVersion = version, action = "remove", name });
                Verify(removed.GetProperty("ik").GetArrayLength() == 0 && removed.GetProperty("bones").Deserialize<string[]>()!.Contains(target), "IK removal preserves target");
                Edit("rig2d_ik", new { path, ifVersion = version, action = "add", constraint = ik });
                var full = Call("rig2d_get", new { path }).GetProperty("rig");
                Call("rig2d_create", new { path = "Assets/clone.cgrig2d", rig = full });
                var humanoid = Edit("rig2d_bind", new { path, slot, ifVersion = version, prefix = "figure", axis = "humanoid", rebuild = true });
                Verify(humanoid.GetProperty("generatedBones").GetArrayLength() == 15, "humanoid auto rig");
            }

            int actor = Selected(Call("object_create", new { shape = "empty", name = "提线" }));
            Call("asset_apply", new { path = puppet, id = actor });
            Verify(Call("object_get", new { id = actor }).GetProperty("components").EnumerateArray()
                .Any(c => c.GetProperty("type").GetString() == nameof(Skeleton2DComponent)), "attach rig");
            Call("history_undo");
            Verify(Call("object_get", new { id = actor }).GetProperty("components").GetArrayLength() == 0 &&
                Call("rig2d_get", new { path = puppet, summary = true }).GetProperty("version").GetString() == next, "scene undo leaves rig file");
            Call("history_redo");
            var saved = Call("scene_save");
            string scene = saved.GetProperty("path").GetString()!;
            Verify(!saved.GetProperty("dirty").GetBoolean() && SceneFile.Load(scene).Objects.Any(o => o.Name == "triangle"), "scene save");
            File.AppendAllText(scene, "changed");
            Reject("scene_save");
            File.WriteAllText(Path.Combine(root, "Assets", "Scripts", "Broken.cs"), "class Broken {");
            Verify(Call("script_diagnose").GetProperty("issues").GetArrayLength() > 0, "compiler errors");
            Reject("play_control", new { action = "play" });
            Verify(!Call("session_info").GetProperty("playing").GetBoolean(), "failed preview remains stopped");
            string log = events.ToString();
            foreach (var kind in new[] { "changed", "selected", "nodeUpdated", "mode", "saved", "diagnostics" })
                Verify(log.Contains($"\"kind\":\"{kind}\""), "Studio event " + kind);
        }
        finally
        {
            Console.SetOut(output);
            scratch.Delete(true);
        }
        Console.WriteLine("PASS Studio MCP tools");
        return 0;
    }
}

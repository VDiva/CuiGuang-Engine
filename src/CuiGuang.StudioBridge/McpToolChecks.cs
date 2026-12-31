using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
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
            int image = Selected(Call("object_create", new { shape = "image" }));
            var picture = Call("object_get").GetProperty("components").EnumerateArray()
                .Single(c => c.GetProperty("type").GetString() == "ImageComponent").GetProperty("index").GetInt32();
            Reject("component_set", new { id = image, index = picture, name = "Picture", value = "../other.png" });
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

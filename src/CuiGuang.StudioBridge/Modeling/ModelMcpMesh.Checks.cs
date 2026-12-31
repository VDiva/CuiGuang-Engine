using System.Numerics;
using System.Text.Json;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    // Called on the test window before the first project asset is opened.
    void CheckMcpMesh()
    {
        var initial = model;
        var title = stem;
        var settings = (brush, radius, mirrorX);
        static void Require(bool valid, string label)
        {
            if (!valid) throw new InvalidDataException("模型 MCP 检查失败 " + label);
        }
        void Run(string tool, object args) => McpMesh(tool, new(JsonSerializer.SerializeToElement(args)));
        void Reject(string tool, object args)
        {
            var previous = (version, undo.Count, redo.Count);
            try { Run(tool, args); }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException)
            {
                Require(previous == (version, undo.Count, redo.Count), "invalid edit changed history");
                return;
            }
            throw new Exception("错误接受参数 " + tool + " " + JsonSerializer.Serialize(args));
        }
        try
        {
            var cube = new ModelDocument();
            cube.AddPrimitive("cube", default);
            Replace(cube, "MCP 网格检查");
            var original = model.Vertices.ToArray();
            Run("model_primitive", new { shape = "cube", center = new[] { 4, 0, 0 }, size = 2 });
            Require(view.Face == 12 && view.PartMode && model.FaceCount == 24 && undo.Count == 1, "new part selected");
            Reject("model_extrude", new { distance = 1 });
            Run("model_transform", new { scale = new[] { 2, 1, 1 }, rotation = new[] { 0, 0, 90 }, position = new[] { 1, 2, 0 } });
            Require(Vector3.Distance(model.Vertices[8], new(6, 0, -1)) < 1e-5f &&
                model.Vertices.Take(8).SequenceEqual(original) && undo.Count == 2, "combined transform on selected part");
            Run("model_select", new { mode = "part", index = 15 });
            Run("model_delete", new { });
            Require(model.Vertices.SequenceEqual(original) && undo.Count == 3, "delete part without selection history");
            Reject("model_select", new { mode = "face", index = 12 });
            Reject("model_select", new { mode = "all", index = 0 });
            Run("model_select", new { mode = "face", index = 0 });
            Reject("model_extrude", new { distance = 0 });
            Run("model_extrude", new { distance = .5 });
            Require(model.FaceCount == 20 && undo.Count == 4, "extrude coplanar face");
            History(false);
            Run("model_select", new { mode = "vertex", index = 1 });
            Reject("model_transform", new { rotation = new[] { 0, 1, 0 } });
            Run("model_transform", new { position = new[] { 0, 1, 0 } });
            Require(model.Vertices[1] == original[1] + Vector3.UnitY && model.Vertices[0] == original[0], "single vertex");
            History(false);
            Run("model_select", new { mode = "all" });
            Reject("model_transform", new { scale = new[] { 1, 0, 1 } });
            Reject("model_subdivide", new { extra = true });
            Run("model_subdivide", new { });
            Require(model.FaceCount == 48 && undo.Count == 4 && view.Vertex == -1, "whole mesh subdivision");
            var beforeStroke = model.Vertices.ToArray();
            var p = new[] { 1, 1, 1 };
            var points = new[] { p, new[] { 1, -1, 1 } };
            Reject("model_sculpt", new { brush = "draw", center = p, points, radius = .4, strength = .2 });
            Reject("model_sculpt", new { brush = "draw", points = Enumerable.Repeat(p, 129), radius = .4, strength = .2 });
            Reject("model_sculpt", new { brush = "draw", points = new[] { p, new[] { 1, 2 } }, radius = .4, strength = .2 });
            Reject("model_sculpt", new { brush = "smooth", center = p, radius = .4, strength = 2 });
            Reject("model_sculpt", new { brush = "inflate", center = new[] { 9, 9, 9 }, radius = .4, strength = .2 });
            Run("model_sculpt", new { brush = "inflate", points, radius = .4, strength = -.1, mirrorX = true });
            Require(stage == Stage.Sculpt && undo.Count == 5 &&
                model.Vertices.Where((v, i) => v != beforeStroke[i]).Count() == 4, "one mirrored stroke and one undo");
            History(false);
            Require(model.Vertices.SequenceEqual(beforeStroke), "undo entire stroke");
            Console.WriteLine("PASS MCP mesh selection, transformations, topology, sculpt and shared undo");
        }
        finally
        {
            (brush, radius, mirrorX) = settings;
            Replace(initial, title);
        }
    }
}

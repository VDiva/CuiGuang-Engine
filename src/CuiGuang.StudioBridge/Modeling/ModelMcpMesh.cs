using System.Numerics;
using System.Text.Json;

namespace CuiGuang.StudioBridge.Modeling
{
    internal sealed partial class ModelStudio
    {
        void McpMesh(string tool, Program.McpInput a)
        {
            float Required(string key, float min, float max)
            {
                if (!a.Has(key)) throw new InvalidDataException($"缺少参数 {key}。");
                return a.Float(key, 0, min, max);
            }

            switch (tool)
            {
                case "model_primitive":
                    McpPrimitive(a);
                    return;
                case "model_copy_part":
                    McpCopyPart(a);
                    return;
                case "model_round_box":
                {
                    a.Only("face", "radius", "segments");
                    int face = McpFace(a);
                    float radius = Required("radius", 1e-5f, 1e6f);
                    int segments = McpInteger(a, "segments", 1, 64, 4);
                    McpPartEdit(() => model.RoundBoxPart(face, radius, segments), "已为长方体添加圆角。");
                    return;
                }
                case "model_select":
                {
                    a.Only("mode", "index");
                    string mode = a.Text("mode");
                    if (mode is not ("face" or "part" or "vertex" or "all"))
                        throw new InvalidDataException("mode 应为 face、part、vertex 或 all。");
                    if (mode == "all" && a.Has("index")) throw new InvalidDataException("选择全部网格时请省略 index。");
                    int index = mode == "all" ? -1 : a.Number("index");
                    int count = mode == "vertex" ? model.Vertices.Count : model.FaceCount;
                    if (mode != "all" && (uint)index >= count) throw new InvalidDataException("选中的面或顶点编号超出范围。");
                    pointMode = mode == "vertex";
                    view.PartMode = mode == "part";
                    view.Vertex = pointMode ? index : -1;
                    view.SelectFace(pointMode ? -1 : index);
                    if (stage != Stage.Mesh) SetStage(Stage.Mesh);
                    else RefreshPanel();
                    return;
                }
                case "model_transform":
                {
                    a.Only("position", "rotation", "scale");
                    if (!a.Has("position") && !a.Has("rotation") && !a.Has("scale"))
                        throw new InvalidDataException("请指定 position、rotation 或 scale。");
                    if (view.Vertex >= 0 && (a.Has("rotation") || a.Has("scale")))
                        throw new InvalidOperationException("单个顶点仅支持 position 位移。");
                    var move = a.Has("position") ? a.Vec("position") : Vector3.Zero;
                    var degrees = a.Has("rotation") ? a.Vec("rotation") : Vector3.Zero;
                    var scale = a.Has("scale") ? a.Vec("scale") : Vector3.One;
                    if (scale.X <= 0 || scale.Y <= 0 || scale.Z <= 0)
                        throw new InvalidDataException("scale 的各分量必须为正数。");
                    Edit(() => McpTransformSelection(move, degrees, scale), "已变换选中网格。");
                    if (stage != Stage.Mesh) SetStage(Stage.Mesh);
                    return;
                }
                case "model_extrude":
                {
                    a.Only("distance", "inset");
                    float distance = Required("distance", -1e6f, 1e6f);
                    if (pointMode || view.PartMode || (uint)view.Face >= model.FaceCount)
                        throw new InvalidOperationException("请先通过 model_select 选择一个面（mode=face）。");
                    if (a.Has("inset"))
                    {
                        float inset = a.Float("inset", 0, 0, 1);
                        Edit(() => model.Inset(view.Face, inset, distance), "已内插并挤出选中面。");
                    }
                    else Edit(() => model.Extrude(view.Face, distance), "已沿法线挤出选中面。");
                    return;
                }
                case "model_delete":
                    a.Only();
                    DeleteFace();
                    return;
                case "model_subdivide":
                    if (a.Flag("smooth", false))
                    {
                        a.Only("smooth", "face");
                        int face = a.Has("face") ? McpFace(a) : -1;
                        Edit(() =>
                        {
                            model.SmoothSubdivide(face);
                            view.Vertex = -1;
                            view.PartMode = face >= 0;
                            pointMode = false;
                            view.SelectFace(face);
                        }, "已平滑细分网格。");
                    }
                    else
                    {
                        a.Only("smooth");
                        Subdivide();
                    }
                    if (stage is not (Stage.Mesh or Stage.Sculpt)) SetStage(Stage.Mesh);
                    return;
                case "model_sculpt":
                {
                    a.Only("brush", "center", "points", "radius", "strength", "mirrorX");
                    string mode = a.Text("brush");
                    if (mode is not ("draw" or "inflate" or "smooth")) throw new InvalidDataException("不支持此雕刻笔刷。");
                    float r = Required("radius", 1e-5f, 1e6f);
                    float amount = mode == "smooth" ? Required("strength", 0, 1) : Required("strength", -1e6f, 1e6f);
                    if (amount == 0) throw new InvalidDataException("笔刷强度不能为零。");
                    bool mirror = a.Flag("mirrorX", false);
                    var points = McpStrokePoints(a);
                    Edit(() =>
                    {
                        var original = model.Vertices.ToArray();
                        foreach (var p in points) model.Sculpt(p, r, amount, mode, mirror);
                        if (model.Vertices.SequenceEqual(original))
                            throw new InvalidOperationException("笔迹没有改变顶点。请检查位置、扩大半径或先细分网格。");
                    }, "已应用雕刻笔迹。");
                    brush = mode;
                    radius = r;
                    mirrorX = mirror;
                    SetStage(Stage.Sculpt);
                    return;
                }
                default: throw new InvalidDataException("未知网格工具。");
            }
        }

        static Vector3[] McpStrokePoints(Program.McpInput a)
        {
            if (a.Has("center") == a.Has("points")) throw new InvalidDataException("请在 center 和 points 中选填一个。");
            if (a.Has("center")) return [a.Vec("center")];
            var points = a.Data.GetProperty("points");
            if (points.ValueKind != JsonValueKind.Array || points.GetArrayLength() is < 1 or > 128)
                throw new InvalidDataException("points 必须包含 1 至 128 个 [x,y,z]。");
            return points.EnumerateArray().Select((p, i) => Program.McpInput.Vec(p, $"points[{i}]")).ToArray();
        }

        void McpTransformSelection(Vector3 move, Vector3 degrees, Vector3 scale)
        {
            // Freeze the selected polygon before any step can change coplanarity.
            int[] ids = view.Vertex >= 0 ? [view.Vertex] : SelectedVertices();
            if (ids.Length == 0) throw new InvalidOperationException("请先添加网格。");
            bool linear = scale != Vector3.One || degrees != Vector3.Zero;
            var pivot = linear ? ids.Aggregate(Vector3.Zero, (sum, i) => sum + model.Vertices[i]) / ids.Length : Vector3.Zero;
            var rotation = Quaternion.CreateFromYawPitchRoll(degrees.Y * Rad, degrees.X * Rad, degrees.Z * Rad);
            bool changed = false;
            foreach (int id in ids)
            {
                var p = model.Vertices[id];
                var next = (linear ? pivot + Vector3.Transform((p - pivot) * scale, rotation) : p) + move;
                changed |= next != p;
                model.Vertices[id] = next;
            }
            if (!changed) throw new InvalidOperationException("变换没有改变任何顶点。");
        }
    }
}

namespace CuiGuang.StudioBridge
{
    internal static partial class McpCatalog
    {
        internal static IEnumerable<ModelTool> MeshTools()
        {
            var number = new { type = "number", minimum = -1e6, maximum = 1e6 };
            var vector = new { type = "array", items = number, minItems = 3, maxItems = 3 };
            var unit = new { type = "number", minimum = 0, maximum = 1 };
            var length = new { type = "number", minimum = 1e-5, maximum = 1e6 };
            var axis = new { type = "string", @enum = new[] { "x", "y", "z" } };
            var slot = new { type = "integer", minimum = 0, maximum = Modeling.ModelDocument.MaxMaterials - 1 };
            var face = new { type = "integer", minimum = 0, maximum = Modeling.ModelDocument.MaxFaces - 1 };
            yield return new("model_material",
                "Add a material (omit slot) or edit, select, assign or remove an existing slot. For add/edit, use assetPath to copy a project .cgmat or .cgmi, optionally specifying a zero-based sourceSlot and local overrides. New and edited materials become active. Assign requires mode: whole omits face, part or face uses a triangle index or current selection. Colors are #RRGGBB or #AARRGGBB. Opacity overrides color alpha. Removal reassigns faces to slot 0.",
                new
                {
                    action = new { type = "string", @enum = new[] { "add", "edit", "select", "assign", "remove" } },
                    slot, face, mode = new { type = "string", @enum = new[] { "face", "part", "whole" } },
                    assetPath = new { type = "string", maxLength = 1024, description = "Project-relative Assets/... material path." },
                    sourceSlot = new { type = "integer", minimum = 0 },
                    preset = new
                    {
                        type = "string", @enum = Modeling.ModelSurfaceLibrary.All.SelectMany(p => new[] { p.Id.ToString(), p.Name }).ToArray(),
                        description = "Built-in finish for add/edit. Use its ID or Chinese name. Excludes assetPath and sourceSlot. Explicit properties override the preset."
                    },
                    keepColor = new { type = "boolean", description = "Only for edit with preset. Keep the current RGB tint before applying any color override." },
                    name = new { type = "string", minLength = 1, maxLength = 96 },
                    color = new { type = "string", pattern = "^#([0-9A-Fa-f]{6}|[0-9A-Fa-f]{8})$" },
                    metallic = unit, roughness = unit, opacity = unit, emission = new { type = "number", minimum = 0, maximum = 16 },
                    doubleSided = new { type = "boolean" }, alphaCutoff = unit,
                    weathered = new { type = "boolean", description = "Generate worn paint textures on add/edit, replacing the corresponding maps." },
                    alphaMode = new { type = "string", @enum = new[] { "opaque", "mask", "blend" } }
                }, ["action"], Destructive: true);
            yield return new("model_primitive",
                "Append and select a part using the active slot unless slot is given. Center defaults to the right or to the origin on an empty mesh. Basic shapes use full size. roundedBox takes full XYZ dimensions and corner radius. Y-axis roundCylinder takes radius, height, bevel. Y-axis torus takes major radius and smaller tube radius. tube uses model-space points OR a quadratic curve [start,control,end], radius and optional ribs. No center for tube.",
                new
                {
                    shape = new { type = "string", @enum = new[] { "cube", "sphere", "cylinder", "plane", "roundedBox", "roundCylinder", "torus", "tube" } },
                    center = vector, size = length, dimensions = new { type = "array", items = length, minItems = 3, maxItems = 3 },
                    radius = new { type = "number", minimum = 0, maximum = 1e6 }, height = length,
                    bevel = new { type = "number", minimum = 0, maximum = 1e6 }, tube = length,
                    sides = new { type = "integer", minimum = 3, maximum = 256 },
                    segments = new { type = "integer", minimum = 1, maximum = 256, description = "Bevel 1–64, torus cross section 3–256, quadratic curve 2–256." },
                    points = new { type = "array", items = vector, minItems = 2, maxItems = 1024 },
                    curve = new { type = "array", items = vector, minItems = 3, maxItems = 3 },
                    ribs = new { type = "integer", minimum = 0, maximum = 128 }, slot
                }, ["shape"]);
            yield return new("model_copy_part",
                "Duplicate a connected part identified by face or selection. count is extra copies. Supply a per-copy XYZ offset, mirrorAxis or rotationAxis. Mirror about pivot, rotate by stepDegrees per copy (defaults to a full evenly spaced array), then translate. Pivot defaults to origin. Selects first copy.",
                new { face, offset = vector, count = new { type = "integer", minimum = 1, maximum = 256, @default = 1 },
                    mirrorAxis = axis, rotationAxis = axis, stepDegrees = new { type = "number", minimum = -360, maximum = 360 }, pivot = vector }, []);
            yield return new("model_round_box",
                "Round edges of an unmodified rectangular box part identified by face or selection. Requires uniform skin weights and one material per side. Radius must fit within half the shortest side.",
                new { face, radius = length, segments = new { type = "integer", minimum = 1, maximum = 64, @default = 4 } }, ["radius"]);
            yield return new("model_select", "Select a coplanar face group or connected part by triangle index, a vertex by vertex index, or all geometry. Indices are zero based. Omit index only for all.",
                new
                {
                    mode = new { type = "string", @enum = new[] { "face", "vertex", "part", "all" } },
                    index = new { type = "integer", minimum = 0 }
                }, ["mode"]);
            yield return new("model_transform", "Apply one or more XYZ vectors to the selection (whole mesh if none). Scale around the vertex centroid, rotate in degrees, then translate by the position delta. A single vertex only accepts position.",
                new
                {
                    position = vector, rotation = vector,
                    scale = new { type = "array", items = new { type = "number", exclusiveMinimum = 0, maximum = 1e6 }, minItems = 3, maxItems = 3 }
                }, []);
            yield return new("model_extrude", "Extrude the selected coplanar face along its normal. Use mode=face first. Optional inset shrinks the cap toward its center (0.2 means shrink by 20%). Use negative distance for a recess.",
                new { distance = number, inset = new { type = "number", exclusiveMinimum = 0, exclusiveMaximum = 1 } }, ["distance"]);
            yield return new("model_delete", "Delete the selected face group or connected part. Refresh indices after deletion.",
                new { }, [], Destructive: true);
            yield return new("model_subdivide", "Split triangles into four. smooth=true applies Loop subdivision, optionally limited to a connected part by face index. Omit face for the whole mesh. Refresh face indices after subdivision.",
                new { smooth = new { type = "boolean", @default = false }, face }, []);
            yield return new("model_sculpt", "Sculpt one center or an ordered list of points in model space, in one undo step. Supply exactly one of center or points. Draw and inflate take a nonzero signed displacement per point. Smooth takes a strength above 0 and up to 1.",
                new
                {
                    brush = new { type = "string", @enum = new[] { "draw", "inflate", "smooth" } },
                    center = vector, points = new { type = "array", items = vector, minItems = 1, maxItems = 128 },
                    radius = new { type = "number", minimum = 1e-5, maximum = 1e6 }, strength = number,
                    mirrorX = new { type = "boolean", @default = false }
                }, ["brush", "radius", "strength"]);
        }
    }
}

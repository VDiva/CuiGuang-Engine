using System.Numerics;
using System.Text.Json;
using CuiGuang.Core;

namespace CuiGuang.StudioBridge;

static partial class Program
{
    sealed partial class Viewport
    {
        WorldBrush? brush;

        void WorldState(string? message = null)
        {
            var b = brush;
            var roots = b?.Roots.ToHashSet();
            Reply(new
            {
                kind = "worldState", mode = b?.Mode ?? "select", id = b?.Id ?? -1, name = b?.Name ?? "",
                roots = roots == null ? [] : doc.Scene.Objects.Select((o,i) => (o,i)).Where(t => roots.Contains(t.o))
                    .Select(t => new { id=t.i, name=t.o.Name }).ToArray(),
                points = b?.Points.Count ?? 0, plants = b?.Plan.Plants.Count ?? 0,
                lines = b?.Plan.Lines.Count ?? 0, blocks = b?.Plan.Blocks.Count ?? 0,
                lineItems = b?.Plan.Lines.Select((line,id) => new
                {
                    id,tool = line.Kind.ToString().ToLowerInvariant(),width = line.Width,speed = line.Speed
                }).ToArray() ?? [],
                editingLine = b?.EditingLine ?? -1,
                message = message ?? b?.Message ?? ""
            });
        }

        void ExitBrush()
        {
            if (brush == null) return;
            brush = null;
            pivot = null;
            handlesDirty = framePending = true;
            WorldState();
        }

        void RebindBrush()
        {
            if (brush == null) return;
            brush.Rebind();
            pivot = brush.Center;
            WorldState();
        }

        void FocusBrush(WorldBrush b)
        {
            flight.Reset();
            if (before2D != null) { camera = before2D; before2D = null; }
            if (camera.Orthographic) Reply(new { kind="projectionChanged", ortho=false });
            pivot = b.Center;
            var world = b.Transform;
            float size = Math.Max(Vector3.TransformNormal(Vector3.UnitX,world).Length(),
                Vector3.TransformNormal(Vector3.UnitZ,world).Length());
            camera.Orthographic = false;
            camera.FieldOfView = FlyCamera.Fov;
            camera.NearPlane = .045f;
            camera.FarPlane = Math.Max(350,size*100);
            camera.Look(0,-.73f);
            camera.Position = b.Center - camera.Forward*Math.Max(1,42*size);
            handlesDirty = framePending = true;
        }

        void WorldTool(JsonElement data)
        {
            var phase = data.GetProperty("phase").GetString();
            if (phase == "exit") { ExitBrush(); return; }
            if (scene == null || session != null || game)
            {
                ExitBrush();
                return;
            }
            try
            {
                if (phase is "activate" or "new")
                {
                    string mode = data.GetProperty("mode").GetString()!;
                    int? id = data.TryGetProperty("id",out var target) ? target.GetInt32() : null;
                    var next = brush ?? new WorldBrush(doc);
                    bool focus = next.Activate(mode == "blockout" ? "blocks" : mode,id,phase == "new");
                    brush = next;
                    CancelPlacement();
                    marquee = null;
                    if (focus) FocusBrush(next);
                    WorldState(next.Root != null && hidden.Contains(next.Root) ? "请先在大纲中显示所选世界草图。" : null);
                    return;
                }
                if (brush == null) return; // stale pointer sample after closing or loading
                switch (phase)
                {
                    case "cancel": brush.Cancel(!brush.Pressed); WorldState(); return;
                    case "back": brush.Back(); WorldState(); return;
                    case "focus": FocusBrush(brush); return;
                    case "leave": brush.Pointer("leave",null,default); return;
                }
                if (brush.Root != null && hidden.Contains(brush.Root))
                {
                    if (phase != "hover") WorldState("请先在大纲中显示所选世界草图。");
                    return;
                }
                var options = BrushOptions.Read(data,brush.Mode);
                bool commit;
                if (phase is "editLine" or "deleteLine")
                {
                    if (!data.TryGetProperty("id",out var id) || !id.TryGetInt32(out int index))
                        throw new InvalidDataException("请选择要编辑的路径。");
                    commit = brush.EditLine(index,phase == "deleteLine");
                    if (!commit) { WorldState(); return; }
                }
                else if (phase == "finish") commit = brush.Finish(options);
                else
                {
                    if (phase is not ("hover" or "begin" or "drag" or "end")) throw new InvalidDataException("未知的世界编辑操作。");
                    if (width <= 0 || height <= 0) { brush.Cancel(false); return; }
                    var hit = brush.Pick(camera,data.GetProperty("x").GetSingle(),data.GetProperty("y").GetSingle(),
                        (float)width/height,options.Snap,brush.Mode == "blocks" &&
                            (brush.Pressed ? brush.Options.Tool : options.Tool) == "erase");
                    float tolerance = .35f;
                    if (hit.HasValue && brush.Mode == "spline")
                    {
                        var p = Vector3.Transform(brush.Plan.Point(hit.Value),brush.Transform);
                        float span = camera.Orthographic ? camera.OrthoHeight :
                            Vector3.Dot(p-camera.Position,camera.Forward) * 2*MathF.Tan(camera.FieldOfView*.5f);
                        float scale = Math.Max(.001f,Vector3.TransformNormal(Vector3.UnitX,brush.Transform).Length());
                        tolerance = Math.Clamp(7*viewportDpi*span/height/scale,.03f,.9f);
                    }
                    commit = brush.Pointer(phase,hit,options,tolerance);
                }
                if (commit)
                {
                    Bind(doc.Scene);
                    Reply(doc.Message("changed",Device));
                }
                else if (phase is "end" or "finish" || phase == "begin" && brush.Mode == "spline") WorldState();
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or InvalidDataException)
            {
                brush?.Cancel(false);
                if (scene != doc.Scene) Bind(doc.Scene);
                WorldState(e.Message);
            }
        }
    }
}

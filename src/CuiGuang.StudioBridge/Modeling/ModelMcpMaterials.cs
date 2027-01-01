using SharpGLTF.Schema2;

namespace CuiGuang.StudioBridge.Modeling;

internal sealed partial class ModelStudio
{
    static int McpInteger(Program.McpInput a, string key, int min, int max, int? fallback = null)
    {
        int value = fallback.HasValue && !a.Has(key) ? fallback.Value : a.Number(key);
        if (value < min || value > max) throw new InvalidDataException($"参数 {key} 应为 {min} 至 {max} 的整数。");
        return value;
    }

    int McpFace(Program.McpInput a)
    {
        if (a.Has("face")) return McpInteger(a, "face", 0, model.FaceCount - 1);
        if ((uint)view.Face >= model.FaceCount) throw new InvalidOperationException("请指定 face 或先选择一个面或部件。");
        return view.Face;
    }

    void McpMaterial(Program.McpInput a)
    {
        string action = a.Text("action");
        bool add = action == "add";
        int slot = add ? model.Materials.Count : McpInteger(a, "slot", 0, model.Materials.Count - 1);
        switch (action)
        {
            case "select":
                a.Only("action", "slot");
                activeSlot = slot;
                RefreshPanel();
                return;
            case "assign":
            {
                a.Only("action", "slot", "mode", "face");
                string mode = a.Text("mode");
                if (mode is not ("face" or "part" or "whole")) throw new InvalidDataException("mode 应为 face、part 或 whole。");
                if (mode == "whole" && a.Has("face")) throw new InvalidDataException("整模赋材质时应省略 face。");
                if (model.FaceCount == 0) throw new InvalidOperationException("请先添加网格。");
                int face = mode == "whole" ? -1 : McpFace(a);
                Edit(() =>
                {
                    model.AssignMaterial(slot, face, mode == "part");
                    activeSlot = slot;
                }, "已分配材质。");
                return;
            }
            case "remove":
                a.Only("action", "slot");
                Edit(() =>
                {
                    model.RemoveMaterial(slot);
                    activeSlot = activeSlot == slot ? 0 : activeSlot > slot ? activeSlot - 1 : activeSlot;
                }, "已移除材质槽。");
                return;
            case "add":
            case "edit":
            {
                a.Only("action", "slot", "assetPath", "sourceSlot", "name", "color", "metallic", "roughness", "emission",
                    "opacity", "alphaMode", "alphaCutoff", "doubleSided", "weathered", "preset", "keepColor");
                if (add && a.Has("slot")) throw new InvalidDataException("添加材质时应省略 slot。");
                if (a.Has("preset") && a.Has("assetPath")) throw new InvalidDataException("preset 与 assetPath 只能指定一个。");
                if (a.Has("keepColor") && (add || !a.Has("preset")))
                    throw new InvalidDataException("keepColor 仅适用于使用 preset 编辑已有槽。");
                var old = add ? ModelMaterial.Default with { Name = $"材质 {slot + 1}" } : model.Materials[slot];
                if (a.Has("assetPath"))
                {
                    string file = Program.McpProjectPath(projectRoot, a.Text("assetPath", 1024));
                    old = ModelMaterial.FromAsset(file, projectRoot,
                        a.Has("sourceSlot") ? McpInteger(a, "sourceSlot", 0, int.MaxValue) : null);
                }
                else if (a.Has("sourceSlot")) throw new InvalidDataException("指定 sourceSlot 时需要提供 assetPath。");
                else if (a.Has("preset"))
                {
                    string key = a.Text("preset", 96).Trim();
                    var preset = ModelSurfaceLibrary.All.FirstOrDefault(p => p.Name == key ||
                        p.Id.ToString().Equals(key, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException($"未知内置材质预设「{key}」。");
                    old = ModelSurfaceLibrary.Apply(preset, add ? null : old, a.Flag("keepColor", false));
                }
                var tint = old.BaseColor;
                if (a.Has("color"))
                {
                    var hex = a.Text("color", 9);
                    if (hex.Length is not (7 or 9) || hex[0] != '#') throw new InvalidDataException("颜色须为 #RRGGBB 或 #AARRGGBB。");
                    tint = ModelMaterial.ParseColor(hex);
                    if (hex.Length == 7) tint.W = old.BaseColor.W;
                }
                tint.W = a.Float("opacity", tint.W, 0, 1);
                var alpha = a.Has("alphaMode") ? a.Text("alphaMode") switch
                {
                    "opaque" => AlphaMode.OPAQUE,
                    "mask" => AlphaMode.MASK,
                    "blend" => AlphaMode.BLEND,
                    _ => throw new InvalidDataException("alphaMode 应为 opaque、mask 或 blend。")
                } : old.Alpha == AlphaMode.OPAQUE && tint.W < 1 && tint.W != old.BaseColor.W ? AlphaMode.BLEND : old.Alpha;
                var updated = old with
                {
                    Name = a.Has("name") ? a.Text("name", 96).Trim() : old.Name,
                    BaseColor = tint, Alpha = alpha,
                    Metallic = a.Float("metallic", old.Metallic, 0, 1),
                    Roughness = a.Float("roughness", old.Roughness, 0, 1),
                    Emission = a.Float("emission", old.Emission, 0, 16),
                    AlphaCutoff = a.Float("alphaCutoff", old.AlphaCutoff, 0, 1),
                    DoubleSided = a.Flag("doubleSided", old.DoubleSided)
                };
                if (a.Flag("weathered", false)) updated = ModelPatina.Weather(updated);
                updated = old.ApplyEdits(updated);
                if (!add && updated == model.Materials[slot]) throw new InvalidOperationException("请至少修改一个材质属性。");
                updated = updated.AsEngine();
                Edit(() =>
                {
                    if (add) model.AddMaterial(updated);
                    else model.Materials[slot] = updated;
                    activeSlot = slot;
                }, add ? "已添加材质槽。" : "已更新材质。", materialOnly: true);
                return;
            }
            default: throw new InvalidDataException("未知的材质操作。");
        }
    }
}

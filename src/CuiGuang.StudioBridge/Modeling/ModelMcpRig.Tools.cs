using CuiGuang.StudioBridge.Modeling;

namespace CuiGuang.StudioBridge;

internal static partial class McpCatalog
{
    internal static IEnumerable<ModelTool> RigTools()
    {
        var vector = new
        {
            type = "array", minItems = 3, maxItems = 3,
            items = new { type = "number", minimum = -1e6, maximum = 1e6 }
        };
        var bone = new { type = "integer", minimum = 0, maximum = ModelDocument.MaxBones - 1, description = "Zero-based bone index." };
        var name = new { type = "string", minLength = 1, maxLength = 96, description = "Unique bone name." };
        var frame = new { type = "integer", minimum = 0, maximum = ModelDocument.MaxFrame };
        yield return new("model_bone_add",
            "Add a bone with distinct head and tail XYZ positions in model space. Parent is a bone index or -1 for a root. The first bone binds the whole mesh.",
            new { parent = new { type = "integer", minimum = -1, maximum = ModelDocument.MaxBones - 1 }, head = vector, tail = vector, name },
            ["parent", "head", "tail"]);
        yield return new("model_bone_edit",
            "Edit the bone's rest pose or rename it. Provide at least one of name, head or tail. Coordinates are absolute model-space XYZ positions.",
            new { bone, name, head = vector, tail = vector }, ["bone"]);
        yield return new("model_bind",
            "Replace weights. quick creates a two-bone rig on an unrigged mesh. auto uses the nearest bones. rigid requires bone for the whole mesh. part requires bone and a zero-based face on a connected part.",
            new
            {
                mode = new { type = "string", @enum = new[] { "quick", "auto", "rigid", "part" } },
                influences = new { type = "integer", @enum = new[] { 4, 8 }, description = "Max influences per vertex in auto mode. Defaults to 4." },
                bone, face = new { type = "integer", minimum = 0, maximum = ModelDocument.MaxFaces - 1 }
            }, ["mode"], Destructive: true);
        yield return new("model_weight",
            "Paint one weight stroke in model space. Supply exactly one of center or an ordered list of points. Positive strength adds weight and negative strength removes it. Requires at least two bones. Each vertex keeps at most eight influences.",
            new
            {
                bone, center = vector, points = new { type = "array", items = vector, minItems = 1, maxItems = 128 },
                radius = new { type = "number", minimum = 1e-5, maximum = 1e6 },
                strength = new { type = "number", minimum = -1, maximum = 1, not = new { @const = 0 } }
            }, ["bone", "radius", "strength"]);
        yield return new("model_keyframe",
            "Set or delete a full pose key. Supply bone with any of XYZ translation offset, local XYZ rotation in degrees, or scale factor relative to the rest pose. Omitting all transforms copies the current playhead pose. Delete accepts only action and frame.",
            new { action = new { type = "string", @enum = new[] { "set", "delete" } }, frame, bone, rotation = vector, translation = vector, scale = vector },
            ["action", "frame"], Destructive: true);
        yield return new("model_animation",
            "Control workbench preview. select takes the zero-based clip index from model_get. seek requires frame. play takes an optional start frame. pause takes no other fields. settings requires fps or endFrame and accepts frame. The range must include all keys.",
            new
            {
                action = new { type = "string", @enum = new[] { "select", "seek", "play", "pause", "settings" } }, frame,
                clip = new { type = "integer", minimum = 0 },
                fps = new { type = "integer", minimum = 1, maximum = 240 },
                endFrame = new { type = "integer", minimum = 1, maximum = ModelDocument.MaxFrame }
            }, ["action"]);
    }
}

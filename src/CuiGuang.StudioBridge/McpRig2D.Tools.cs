namespace CuiGuang.StudioBridge;

internal static partial class McpCatalog
{
    internal static string[] PortraitJointNames =>
    [
        "head", "neck", "pelvis",
        "shoulder.L", "elbow.L", "wrist.L", "hand.L", "hip.L", "knee.L", "ankle.L", "foot.L",
        "shoulder.R", "elbow.R", "wrist.R", "hand.R", "hip.R", "knee.R", "ankle.R", "foot.R"
    ];

    static IEnumerable<ModelTool> Rig2DTools()
    {
        static object Object(object properties, params string[] required) =>
            new { type = "object", properties, required, additionalProperties = false };
        static object ArrayOf(object items, int minItems, int maxItems, string description) =>
            new { type = "array", items, minItems, maxItems, description };
        static object Number(double minimum, double maximum) => new { type = "number", minimum, maximum };
        static object Integer(int minimum, int maximum) => new { type = "integer", minimum, maximum };
        var path = new { type = "string", minLength = 1, maxLength = 1024,
            description = "Project-relative Assets/...cgrig2d path inside an existing directory." };
        var name = new { type = "string", minLength = 1, maxLength = 64 };
        var flag = new { type = "boolean" };
        var offset = Number(-32768, 32768);
        var rotation = Number(-36000, 36000);
        var size = Number(1, 8192);
        var scale = Number(-100, 100);
        var time = Number(0, 300);
        var duration = Number(.05, 300);
        var unit = Number(0, 1);
        var coordinate = Number(-1e7, 1e7);
        var names = ArrayOf(name, 1, 128, "Distinct existing bone names.");
        var bones = ArrayOf(Object(new
        {
            name, parent = new { type = "string", maxLength = 64, description = "Earlier bone name or empty for a root." },
            x = offset, y = offset, rotation, length = size, scaleX = scale, scaleY = scale
        }, "name"), 1, 128, "Parent before child. Local XY starts at the parent's origin. +X right along bone, +Y up. Counterclockwise degrees, pixels (100 per scene unit).");
        var weights = ArrayOf(Object(new { bone = name, x = coordinate, y = coordinate, weight = unit },
            "bone", "x", "y", "weight"), 1, 8, "Bone-local rest XY and positive weight. Distinct bones, sum 1.");
        var mesh = Object(new
        {
            vertices = ArrayOf(Object(new { u = unit, v = unit, weights }, "u", "v", "weights"), 3, 4096, "Texture UV from top left."),
            triangles = ArrayOf(Integer(0, 4095), 3, 24576, "Triples of zero-based vertex indices.")
        }, "vertices", "triangles");
        var slots = ArrayOf(Object(new
        {
            name, bone = name, x = offset, y = offset, rotation, width = size, height = size, mesh,
            color = new { type = "string", pattern = "^#[0-9a-fA-F]{6}$" },
            shape = new { type = "string", @enum = new[] { "rect", "ellipse", "triangle", "image" } },
            texture = new { type = "string", description = "For image only: existing project PNG path from asset_list, e.g. Assets/head.png." }
        }, "name", "bone"), 0, 512, "Attachments in back-to-front order. Center XY relative to bone origin. Omit mesh for rigid slots and call rig2d_bind to skin.");
        var constraint = Object(new
        {
            name, bones = ArrayOf(name, 1, 2, "One bone or a parent and its child."), target = name, mix = unit, bendPositive = flag
        }, "name", "bones", "target");
        var ik = ArrayOf(constraint, 0, 64, "IK constraints in solve order. Target must be outside the controlled chain and its descendants.");
        var keys = ArrayOf(Object(new
        {
            bone = name, time, x = offset, y = offset, rotation, scaleX = scale, scaleY = scale,
            curve = new { type = "string", @enum = new[] { "linear", "smooth", "step" } }
        }, "bone", "time"), 0, 4096, "One key per bone/time. Time in seconds through duration inclusive. XY and rotation are offsets from rest, scales default to 1. Curve to next key.");
        var clip = Object(new { name, duration, loop = flag, keys }, "name", "duration", "keys");
        var clips = ArrayOf(clip, 1, 64, "Named animations. The first is the default.");
        var rig = Object(new { version = new { type = "integer", @const = 1 }, bones, slots, ik, clips }, "bones", "slots", "clips");
        var ifVersion = new { type = "string", description = "Latest version from rig2d_get or the last successful rig edit. Re-read on conflict." };
        var image = new { type = "string", minLength = 1, maxLength = 1024,
            description = "Existing Assets/...png. One front-facing full-body character, 32–4096 pixels per side. Separate the limbs for best results." };
        var background = new { type = "string", @enum = new[] { "auto", "keep", "remove" },
            description = "Background handling. Defaults to auto." };
        var point = ArrayOf(Number(0, 4096), 2, 2, "[x,y] in original image pixels.");
        var joints = new
        {
            type = "object", properties = PortraitJointNames.ToDictionary(j => j, _ => point), additionalProperties = false,
            description = "Override only joints needing correction. Origin top left, +Y down. .L is character left (viewer right). head is center, hand is fingertip, foot is toe."
        };
        var ifImageVersion = new { type = "string", description = "Optional imageVersion from rig2d_recognize. Reject edits if the source PNG changed." };
        yield return new("rig2d_recognize",
            "Estimate 19 joints in a project PNG without writing files. Returns original dimensions, joint coordinates, method, confidence, warnings and a marked preview. Scale preview XY by width/previewWidth and height/previewHeight before correcting joints.",
            new { image, background, joints, ifImageVersion, preview = new { type = "boolean", @default = true } },
            ["image"], ReadOnly: true);
        yield return new("rig2d_from_image",
            "Create a new native .cgrig2d and sibling .parts textures from one PNG. Segment, fill hidden areas, skin, add IK and generate clips. No overwrite. Pass corrected joints, background and ifImageVersion after reviewing rig2d_recognize. Verify with rig2d_capture.",
            new { path, image, background, joints, ifImageVersion, fill = new { type = "boolean", @default = true } },
            ["path", "image"]);
        yield return new("rig2d_create",
            "Write a new 2D skeletal character file without overwriting. Choose template (default demo) or supply a complete rig. Use asset_apply with path and object id to place it.",
            new { path, template = new { type = "string", @enum = new[] { "demo", "blank" } }, rig }, ["path"]);
        yield return new("rig2d_get",
            "Read the saved 2D rig, attachments and animations plus file version. Does not include unsaved edits. Use summary=true to omit the full rig.",
            new { path, summary = flag }, ["path"], ReadOnly: true);
        yield return new("rig2d_update",
            "Write a saved .cgrig2d file immediately, outside scene undo. Replace only supplied arrays. Instead of clips, pass clip to add or replace ONE complete animation by name. Re-read on version conflict.",
            new
            {
                path, ifVersion, bones, slots, ik, clips, clip,
                keepMeshPose = new { type = "boolean", description = "Recompute local anchors to keep skinned vertices at their rest positions while adjusting bones. Requires bones and forbids slots. Defaults to false." }
            }, ["path", "ifVersion"], Destructive: true);
        yield return new("rig2d_bind",
            "Auto-skin one slot. Supply bones, omit for all non-IK-target bones, or use prefix to create and bind a chain (count default 3) or a 15-bone frontal humanoid. Returns generatedBones. Preserves an existing mesh unless rebuild=true. Replaces weights.",
            new
            {
                path, ifVersion, slot = name, bones = names, prefix = new { type = "string", minLength = 1, maxLength = 40 },
                axis = new { type = "string", @enum = new[] { "auto", "x", "y", "humanoid" } }, count = Integer(1, 32),
                columns = Integer(1, 63), rows = Integer(1, 63), influences = Integer(1, 8), falloff = Number(.1, 8), rebuild = flag
            }, ["path", "ifVersion", "slot"], Destructive: true);
        yield return new("rig2d_weights",
            "Page a skinned slot's vertices. XY are rest pixels for the brush. Optional clip/time adds deformed positions posedX/posedY. Default setup pose and page size 50.",
            new { path, slot = name, offset = Integer(0, int.MaxValue), limit = Integer(1, 200), clip = name, time, setup = flag },
            ["path", "slot"], ReadOnly: true);
        yield return new("rig2d_weight",
            "Apply a batch of radial brush strokes to one skinned slot in order. Use XY from rig2d_weights. Weights are normalized automatically. Returns painted vertex counts per stroke.",
            new
            {
                path, ifVersion, slot = name, strokes = ArrayOf(Object(new
                {
                    bone = name, x = coordinate, y = coordinate, radius = Number(.01, 32768), strength = Number(-1, 1)
                }, "bone", "x", "y", "radius", "strength"), 1, 64, "Bind-pose pixels. Positive strength adds influence and negative subtracts it.")
            }, ["path", "ifVersion", "slot", "strokes"], Destructive: true);
        yield return new("rig2d_ik",
            "Add IK by tip bone and length (1 or 2, default 2) to create a target, or pass a complete constraint using an existing target. Edit by name with target, mix or bendPositive. Remove by name keeps the target bone. Animate the target with rig2d_animate.",
            new
            {
                path, ifVersion, action = new { type = "string", @enum = new[] { "add", "edit", "remove" } },
                tip = name, length = Integer(1, 2), constraint, name, target = name, mix = unit, bendPositive = flag
            }, ["path", "ifVersion", "action"], Destructive: true);
        yield return new("rig2d_animate",
            "Create or replace a looping clip from preset + bones (default 1 s, amplitude 20 degrees or pixels for bounce). Alternatively merge nonempty keys into a named clip, replacing only matching bone/time pairs. Optional duration/loop with keys.",
            new
            {
                path, ifVersion, name, duration, loop = flag, keys, bones = names,
                preset = new { type = "string", @enum = new[] { "wave", "sway", "bounce" } }, amplitude = Number(-3600, 3600)
            }, ["path", "ifVersion", "name"], Destructive: true);
        var spine = new { type = "string", minLength = 1, maxLength = 1024,
            description = "Project Assets/ path to Spine .json or .spine. Native projects require a local Spine installation." };
        yield return new("rig2d_spine_import",
            "Import a Spine file into a new .cgrig2d. Optional images specifies the PNG directory in Assets. Check warnings after conversion.",
            new { path, spine, images = new { type = "string", minLength = 1, maxLength = 1024 } }, ["path", "spine"]);
        yield return new("rig2d_spine_export",
            "Export a saved .cgrig2d to a new Spine project or JSON with images. JSON defaults to 4.2, use spine43=true for 4.3 JSON. Check warnings after conversion.",
            new { path, ifVersion, spine, spine43 = flag }, ["path", "ifVersion", "spine"]);
        yield return new("rig2d_pose",
            "Sample 2D bone head and tail positions in rig pixels. Defaults to the first clip at time 0 seconds, or use setup=true without clip/time for the rest pose.",
            new { path, clip = name, time, setup = flag }, ["path"], ReadOnly: true);
        yield return new("rig2d_capture",
            "Render the saved character as PNG, optionally with bone overlay. Defaults to the first clip at time 0 seconds, or use setup=true without clip/time for the rest pose.",
            new { path, clip = name, time, setup = flag, showBones = flag }, ["path"], ReadOnly: true);
    }
}

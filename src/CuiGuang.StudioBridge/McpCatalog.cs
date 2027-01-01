using ModelContextProtocol.Protocol;
using System.Text.Json;

namespace CuiGuang.StudioBridge;

internal sealed record ModelTool(string Name,string Description,object Fields,string[] Required,bool Destructive=false,bool ReadOnly=false);

internal static partial class McpCatalog
{
    // Keep the public list explicit. Internal op codes are never MCP tools.
    internal static readonly Tool[] Tools = Create();

    static Tool[] Create()
    {
        var session = new { type = "integer", minimum = 1, description = "Studio sessionId from session_list. Required if several editors are open." };
        var id = new { type = "integer", minimum = 0, description = "Object index in the current scene. Refresh after hierarchy changes." };
        var parent = new { type = "integer", minimum = -1, description = "Parent object index, or -1 for the scene root." };
        var name = new { type = "string", minLength = 1, maxLength = 256 };
        var index = new { type = "integer", minimum = 0, description = "Component index from object_get." };
        var vector = new { type = "array", items = new { type = "number" }, minItems = 3, maxItems = 3 };
        var boolean = new { type = "boolean" };
        var page = new
        {
            offset = new { type = "integer", minimum = 0, @default = 0 },
            limit = new { type = "integer", minimum = 1, maximum = 200, @default = 100 },
            search = new { type = "string", maxLength = 256 }
        };

        Tool Define(string tool, string description, object? fields = null, string[]? required = null,
            bool readOnly = false, bool destructive = false)
        {
            var properties = new Dictionary<string, JsonElement>();
            if (IsWorkbench(tool))
            {
                properties["modelId"] = JsonSerializer.SerializeToElement(new { type = "integer", minimum = 1,
                    description = "Workbench ID from model_list, model_open or model_create. Required when several models are open." });
                if (!readOnly) properties["ifVersion"] = JsonSerializer.SerializeToElement(new { type="integer", minimum=0,
                    description="Optional document version from model_get. Refuse a stale edit after a manual change." });
            }
            else if (tool is not ("session_list" or "model_list")) properties["sessionId"] = JsonSerializer.SerializeToElement(session);
            if (fields != null)
                foreach (var p in JsonSerializer.SerializeToElement(fields).EnumerateObject())
                    properties.Add(p.Name, p.Value);
            return new Tool
            {
                Name = tool,
                Description = description,
                InputSchema = JsonSerializer.SerializeToElement(new
                {
                    type = "object", properties, required = required ?? [], additionalProperties = false
                }),
                Annotations = new() { ReadOnlyHint = readOnly, DestructiveHint = destructive,
                    OpenWorldHint = tool == "play_control" }
            };
        }

        return
        [
            Define("session_list", "Find open CuiGuang Studio scenes for this Windows user, including unsaved documents. Use sessionId to target a window.", readOnly: true),
            Define("session_info", "Get project and scene paths, selection, play and undo state, valid shapes and componentTypes.", readOnly: true),
            Define("scene_get", "List editor objects, parents and component types, optionally filtering by name. IDs are zero based.", page, readOnly: true),
            Define("object_get", "Read local transforms, component field names and values for an object. Defaults to the selection.", new { id }, readOnly: true),
            Define("viewport_capture", "Capture the Studio scene or game viewport as an image. Does not capture the desktop or write a file.", readOnly: true),
            Define("object_select", "Select an editor object and optionally focus the scene camera.", new { id, focus = boolean }, ["id"]),
            Define("object_create", "Create a scene object, e.g. cube, sphere, empty, camera, light or button. See session_info.shapes.", new { shape = name, parent, name }, ["shape"]),
            Define("object_rename", "Rename an object.", new { id, name }, ["id", "name"]),
            Define("object_transform", "Set one or more local XYZ vectors (rotation in degrees) or enabled state in one undo step.",
                new { id, position = vector, rotation = vector, scale = vector, enabled = boolean }, ["id"]),
            Define("object_duplicate", "Duplicate the object and its children.", new { id }, ["id"]),
            Define("object_reparent", "Move the object under a new parent or to the root.", new { id, parent }, ["id", "parent"]),
            Define("object_delete", "Delete an object and its children.", new { id }, ["id"], destructive: true),
            Define("component_add", "Add a built-in component. See session_info.componentTypes for supported names.", new { id, type = name }, ["id", "type"]),
            Define("component_remove", "Remove a component by index.", new { id, index }, ["id", "index"], destructive: true),
            Define("component_set", "Set an editable field using the exact name and format shown by object_get.",
                new { id, index, name, value = new { type = new[] { "string", "number", "boolean" }, maxLength = 16384 } }, ["id", "index", "name", "value"]),
            Define("asset_list", "List current project assets. Use search to match a path.", page, readOnly: true),
            Define("asset_apply", "Instantiate a prefab or model under an optional parent, or apply an existing asset to object id. Use a path from asset_list.",
                new { path = new { type = "string", minLength = 1, maxLength = 1024, description = "Project-relative Assets/... path" }, id, parent }, ["path"]),
            Define("scene_save", "Save the current scene at its original location, including all unsaved manual edits.", destructive: true),
            Define("history_undo", "Undo the last Studio edit, including manual edits.", destructive: true),
            Define("history_redo", "Redo the last undone Studio edit.", destructive: true),
            Define("play_control", "Control game preview. Play executes scripts in the open project. Use only with trusted projects.",
                new { action = new { type = "string", @enum = new[] { "play", "pause", "resume", "step", "stop" } } }, ["action"]),
            Define("script_diagnose", "Run Studio's F6 script compilation check and return diagnostics without starting the game."),
            .. Rig2DTools().Concat(ModelTools()).Select(t=>Define(t.Name,t.Description,t.Fields,t.Required,t.ReadOnly,t.Destructive))
        ];
    }

    internal static bool IsWorkbench(string name) => name.StartsWith("model_",StringComparison.Ordinal)
        && name is not ("model_list" or "model_create" or "model_open");

    static IEnumerable<ModelTool> ModelTools()
    {
        var path=new {type="string",minLength=1,maxLength=1024,description="Project-relative path inside Assets/. Folder must already exist."};
        var flag=new {type="boolean"};
        var offset=new {type="integer",minimum=0};
        var limit=new {type="integer",minimum=1,maximum=200};
        yield return new("model_list","List open model workbenches for this Windows user, including manually opened models. IDs are separate from scenes.",new {},[],ReadOnly:true);
        yield return new("model_create","Open a workbench. Default is an unsaved cube. Use empty=true for a blank mesh, path for a new Assets/...fbx cube, or template for an unsaved editable plush fox, repair robot or animated arm. Choose at most one.",
            new {path,empty=flag,template=new {type="string",@enum=new[]{"robot","arm","fox"}}},[]);
        yield return new("model_open","Open an existing project .cgmodel, FBX, OBJ, GLB or glTF in a new workbench. Use staticOnly for unsupported rigs. Imported originals are protected.",
            new {path,staticOnly=flag},["path"]);
        yield return new("model_get","Inspect the live document, selection, counts, bounds, frame, paths and undo status.",new {},[],ReadOnly:true);
        yield return new("model_recipe","Preview a local batch in Chinese. Examples: 生成道路 长16 宽4 弯3 or 修复，四边面，展开 or 人形绑定. Generation replaces the static mesh. Pass apply=true and ifVersion to commit as one undo step.",
            new {command=new {type="string",maxLength=1024},apply=flag},["command"],true);
        yield return new("model_geometry","Read vertices, faces with slot indices, connected parts with bounds (use face for selection), materials with texture names, bones or rotation keys. Indices are zero based. For keys specify bone (defaults to 0).",
            new {kind=new {type="string",@enum=new[]{"vertices","faces","parts","materials","bones","keys"}},offset,limit,bone=offset},["kind"],ReadOnly:true);
        yield return new("model_view","Set workbench mode, camera angles in degrees, sky, wireframe and shading. Lit uses the project engine pipeline, simple uses WPF. Exposure is compensation in stops. Weight painting temporarily shows weight colors. Capture with model_capture.",
            new {mode=new {type="string",@enum=new[]{"mesh","shape","material","sculpt","rig","weight","pose","wardrobe","physics"}},fit=flag,wire=flag,sky=flag,smooth=flag,
                shading=new {type="string",@enum=new[]{"lit","unlit","normal","simple"}},shadows=flag,highQuality=flag,exposure=new {type="number",minimum=-3,maximum=3},
                yaw=new {type="number",minimum=-360,maximum=360},pitch=new {type="number",minimum=-90,maximum=90},bone=offset},[]);
        yield return new("model_capture","Capture the model viewport with selection and rig overlays as PNG. Does not capture desktop windows.",new {},[],ReadOnly:true);
        yield return new("model_undo","Undo one edit in the workbench, including manual edits.",new {},[],true);
        yield return new("model_redo","Redo one undone workbench edit.",new {},[],true);
        yield return new("model_save","Save the active project model. Supply a new Assets/...cgmodel, .glb or .fbx path to save as, required for imported copies. Omitting path writes back the attached file.",
            new {path},[],true);
        yield return new("model_export","Export a new Assets/...glb, .obj (static) or .fbx without changing the current document or replacing files.",
            new {path},["path"]);
        foreach(var tool in MeshTools()) yield return tool;
        foreach(var tool in RigTools()) yield return tool;
    }
}
